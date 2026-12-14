using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using FileFormat.Codecs.H264;
using FileFormat.Core;

namespace FileFormat.Sdr2;

/// <summary>Writes H.264 video and optional mono 8 kHz signed 16-bit PCM as an SDR2 recording.</summary>
/// <remarks>
/// The layout is the one FFmpeg's <c>libavformat/sdr2.c</c> reads: the 168-byte file header with the
/// video clock and picture size, then 52-byte record headers carrying the keyframe flag, the record size
/// and the stream discriminator. Every other header byte is written as zero, because nothing states what
/// the recorder keeps there. FFmpeg prefixes the first record with a fixed parameter set pair, so the
/// first record written is always a video one, and a first video packet that already starts with that
/// prefix — as <see cref="Sdr2Container"/> hands it out — is written without it, so a remux carries the
/// recording's payloads unchanged. The records hold Annex B; a stream described by an
/// <c>AVCDecoderConfigurationRecord</c> has its parameter sets written in-band ahead of the first picture
/// and its length-prefixed NAL units given start codes, as <c>H264VideoWriter</c> does.
/// </remarks>
[VerifiedBy(ConformanceOracle.FFmpeg)]
public sealed class Sdr2Writer : IVideoContainerWriter<Sdr2Writer> {

  private const int _FILE_HEADER_SIZE = 0xA8;
  private const int _RECORD_HEADER_SIZE = 52;
  private const uint _KEY_FRAME_FLAG = 1u << 12;

  private static readonly CodecTag[] _VideoTags = [
    CodecTag.FromCharacters("avc1"),
    CodecTag.FromCharacters("avc3"),
    CodecTag.FromCharacters("H264"),
    CodecTag.FromCharacters("h264"),
    CodecTag.FromCharacters("X264"),
    CodecTag.FromCharacters("DAVC"),
  ];

  private static ReadOnlySpan<byte> _InitialParameters => [
    0, 0, 0, 1, 0x67, 0x42, 0, 0x1E, 0xA6, 0x80, 0xB0, 0x7E,
    0x40, 0, 0, 0, 1, 0x68, 0xCE, 0x38, 0x80, 0, 0, 0,
  ];

  private readonly MemoryStream _output = new();
  private readonly List<CodedPacket> _audioBeforeVideo = [];
  private readonly int _videoIndex;
  private readonly int _audioIndex = -1;
  private readonly H264DecoderConfiguration? _configuration;
  private bool _wroteVideo;
  private bool _finished;

  private Sdr2Writer(IReadOnlyList<MediaStreamInfo> streams, VideoMetadata metadata) {
    ArgumentNullException.ThrowIfNull(streams);
    ArgumentNullException.ThrowIfNull(metadata);

    MediaStreamInfo? video = null;
    foreach (var stream in streams) {
      ArgumentNullException.ThrowIfNull(stream);
      if (stream.Kind == MediaStreamKind.Video) {
        if (video != null)
          throw new NotSupportedException("SDR2 carries one video stream.");
        if (!_IsH264(stream))
          throw new NotSupportedException($"SDR2 carries H.264 video, not '{stream.Codec}'.");
        this._configuration = H264DecoderConfiguration.TryParse(stream.CodecPrivateData);
        if (!stream.CodecPrivateData.IsEmpty && this._configuration == null)
          throw new NotSupportedException("SDR2 cannot interpret this stream's CodecPrivateData as an AVCDecoderConfigurationRecord.");
        if (stream.Width <= 0 || stream.Height <= 0)
          throw new NotSupportedException("SDR2 states the picture size in its header; the video stream has none.");

        video = stream;
        this._videoIndex = stream.Index;
      } else if (stream.Kind == MediaStreamKind.Audio) {
        if (this._audioIndex >= 0)
          throw new NotSupportedException("SDR2 carries one audio stream.");
        if (!_IsMonoPcm8k(stream))
          throw new NotSupportedException(
            $"SDR2 carries mono 8000 Hz signed 16-bit little-endian PCM, not '{stream.Codec}' at {stream.SampleRate} Hz, {stream.Channels} channel(s), {stream.BitsPerSample} bit(s).");

        this._audioIndex = stream.Index;
      } else
        throw new NotSupportedException($"SDR2 carries H.264 video and PCM audio, not a {stream.Kind} stream.");
    }

    if (video == null)
      throw new NotSupportedException("SDR2 requires an H.264 video stream.");

    Span<byte> header = stackalloc byte[_FILE_HEADER_SIZE];
    header.Clear();
    "SRA\u0001"u8.CopyTo(header);
    BinaryPrimitives.WriteUInt32LittleEndian(header[20..], _Clock(video));
    BinaryPrimitives.WriteUInt32LittleEndian(header[24..], (uint)video.Width);
    BinaryPrimitives.WriteUInt32LittleEndian(header[28..], (uint)video.Height);
    this._output.Write(header);
  }

  public static string PrimaryExtension => ".sdr2";

  public static string[] FileExtensions => [".sdr2"];

  public static Sdr2Writer Create(IReadOnlyList<MediaStreamInfo> streams, VideoMetadata metadata)
    => new(streams, metadata);

  public void WritePacket(CodedPacket packet) {
    if (this._finished)
      throw new InvalidOperationException("The SDR2 writer has already been finished.");

    if (packet.StreamIndex == this._videoIndex) {
      var data = this._configuration == null ? packet.Data : this._ToAnnexB(packet.Data.Span, !this._wroteVideo);
      if (!this._wroteVideo) {
        if (data.Span.StartsWith(_InitialParameters))
          data = data[_InitialParameters.Length..];
        this._WriteRecord(data.Span, packet.IsKeyFrame, isVideo: true);
        this._wroteVideo = true;
        foreach (var audio in this._audioBeforeVideo)
          this._WriteRecord(audio.Data.Span, audio.IsKeyFrame, isVideo: false);
        this._audioBeforeVideo.Clear();
        return;
      }

      this._WriteRecord(data.Span, packet.IsKeyFrame, isVideo: true);
      return;
    }

    if (packet.StreamIndex != this._audioIndex || this._audioIndex < 0)
      throw new ArgumentOutOfRangeException(nameof(packet), packet.StreamIndex, "SDR2 has no stream with this index.");
    if ((packet.Data.Length & 1) != 0)
      throw new InvalidDataException("SDR2 audio is 16-bit PCM; an audio packet has an odd byte count.");

    // FFmpeg puts its parameter-set prefix in front of the first record, whichever stream it is.
    if (this._wroteVideo)
      this._WriteRecord(packet.Data.Span, packet.IsKeyFrame, isVideo: false);
    else
      this._audioBeforeVideo.Add(packet with { Data = packet.Data.ToArray() });
  }

  public byte[] Finish() {
    if (this._finished)
      throw new InvalidOperationException("The SDR2 writer has already been finished.");
    // FFmpeg would put its parameter-set prefix in front of a first audio record.
    if (this._audioBeforeVideo.Count != 0)
      throw new InvalidDataException("An SDR2 recording opens with a video record; only audio packets were written.");

    this._finished = true;
    return this._output.ToArray();
  }

  private byte[] _ToAnnexB(ReadOnlySpan<byte> data, bool withParameterSets) {
    var configuration = this._configuration!;
    using var output = new MemoryStream(data.Length + 64);
    if (withParameterSets) {
      foreach (var parameterSet in configuration.SequenceParameterSets)
        _WriteNal(output, parameterSet);
      foreach (var parameterSet in configuration.PictureParameterSets)
        _WriteNal(output, parameterSet);
    }

    var lengthSize = configuration.LengthSize;
    var at = 0;
    while (at < data.Length) {
      if (data.Length - at < lengthSize)
        throw new InvalidDataException($"An H.264 length-prefixed packet ends inside its {lengthSize}-byte NAL length field.");

      uint length = 0;
      for (var i = 0; i < lengthSize; ++i)
        length = (length << 8) | data[at + i];
      at += lengthSize;
      if (length > (uint)(data.Length - at))
        throw new InvalidDataException($"An H.264 packet states a NAL unit of {length} bytes, but only {data.Length - at} remain.");

      if (length != 0)
        _WriteNal(output, data.Slice(at, (int)length));
      at += (int)length;
    }

    return output.ToArray();
  }

  private static void _WriteNal(Stream output, ReadOnlySpan<byte> nal) {
    output.Write([0, 0, 0, 1]);
    output.Write(nal);
  }

  private void _WriteRecord(ReadOnlySpan<byte> payload, bool isKeyFrame, bool isVideo) {
    if (payload.IsEmpty)
      throw new InvalidDataException("SDR2 cannot write an empty record.");
    if (payload.Length > int.MaxValue - _RECORD_HEADER_SIZE)
      throw new InvalidDataException("The packet is too large for an SDR2 record.");

    Span<byte> header = stackalloc byte[_RECORD_HEADER_SIZE];
    header.Clear();
    BinaryPrimitives.WriteUInt32LittleEndian(header, isKeyFrame ? _KEY_FRAME_FLAG : 0);
    BinaryPrimitives.WriteUInt32LittleEndian(header[8..], (uint)(payload.Length + _RECORD_HEADER_SIZE));
    BinaryPrimitives.WriteUInt32LittleEndian(header[18..], isVideo ? 1u : 0u);
    this._output.Write(header);
    this._output.Write(payload);
  }

  private static uint _Clock(MediaStreamInfo video) {
    if (video.TimeBase.Numerator == 1 && video.TimeBase.Denominator is > 0 and <= uint.MaxValue)
      return (uint)video.TimeBase.Denominator;
    if (video.FrameRate.Denominator == 1 && video.FrameRate.Numerator is > 0 and <= uint.MaxValue)
      return (uint)video.FrameRate.Numerator;
    return 0;
  }

  private static bool _IsH264(MediaStreamInfo stream) {
    if (string.Equals(stream.CodecId, "V_MPEG4/ISO/AVC", StringComparison.Ordinal))
      return true;
    foreach (var tag in _VideoTags)
      if (stream.Codec.EqualsIgnoringCase(tag))
        return true;
    return false;
  }

  private static bool _IsMonoPcm8k(MediaStreamInfo stream)
    => (stream.Codec == CodecTag.FromCharacters("sowt") || stream.Codec.Value == 1)
       && stream.SampleRate == 8000 && stream.Channels == 1 && stream.BitsPerSample == 16;
}
