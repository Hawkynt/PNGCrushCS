using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;
using Hawkynt.FileFormats.Video;
using static Hawkynt.FileFormats.Video.ContainerWriterTools;

namespace FileFormat.Amv;

/// <summary>Writes the fixed two-stream portable player AMV layout.</summary>
// No external run has verified this writer yet; see EncoderOracleTests.
[VerifiedBy(ConformanceOracle.FFmpeg)]
public sealed class AmvWriter : IVideoContainerWriter<AmvWriter> {
  private readonly MemoryStream _output = new();
  private readonly uint _rate;
  private readonly uint _scale;
  private readonly int _samples;
  private readonly byte[] _silence;
  private byte[]? _lastVideo;
  private long _videoCount;
  private long _audioCount;
  private int _next;
  private bool _finished;

  private AmvWriter(IReadOnlyList<MediaStreamInfo> streams) {
    ArgumentNullException.ThrowIfNull(streams);
    if (streams.Count != 2 || streams[0].Index != 0 || streams[1].Index != 1 ||
        streams[0].Kind != MediaStreamKind.Video || streams[1].Kind != MediaStreamKind.Audio)
      throw new NotSupportedException("AMV requires exactly video stream 0 and audio stream 1.");
    var video = streams[0];
    var audio = streams[1];
    if (video.Codec != AmvContainer.VideoTag || audio.Codec != AmvContainer.AudioTag)
      throw new NotSupportedException($"AMV requires AMV video and AMV IMA ADPCM, not {video.Codec} and {audio.Codec}.");
    if (video.Width <= 0 || video.Height <= 0 || audio.Channels != 1 || audio.BitsPerSample != 16 ||
        audio.SampleRate <= 0 || audio.SampleRate > int.MaxValue / 2)
      throw new NotSupportedException("AMV requires positive dimensions and mono 16-bit AMV IMA ADPCM.");
    var time = video.TimeBase.IsKnown ? video.TimeBase :
      new Rational(video.FrameRate.Denominator, video.FrameRate.Numerator);
    if (!time.IsKnown || time.Numerator <= 0 || time.Denominator <= 0 ||
        time.Numerator > uint.MaxValue || time.Denominator > uint.MaxValue)
      throw new NotSupportedException("AMV requires positive 32-bit frame timing.");
    if (video.FrameRate.IsKnown && (video.FrameRate.Numerator <= 0 || video.FrameRate.Denominator <= 0 ||
        (Int128)video.FrameRate.Numerator * time.Numerator != (Int128)video.FrameRate.Denominator * time.Denominator))
      throw new NotSupportedException("AMV requires the video frame rate and time base to be reciprocal.");
    if (audio.TimeBase.IsKnown && (audio.TimeBase.Numerator <= 0 || audio.TimeBase.Denominator <= 0 ||
        (Int128)audio.TimeBase.Numerator * audio.SampleRate != audio.TimeBase.Denominator))
      throw new NotSupportedException("AMV audio packet timestamps must use a time base of one sample.");
    this._rate = (uint)time.Denominator;
    this._scale = (uint)time.Numerator;
    var microseconds = (1000000L * this._scale + this._rate / 2) / this._rate;
    if (microseconds is < 15873 or > int.MaxValue)
      throw new NotSupportedException("AMV frame period is outside the reference muxer's range (at most 63 fps).");
    var samples = ((long)audio.SampleRate * microseconds + 500000) / 1000000;
    if (samples is <= 0 or > 1000000)
      throw new NotSupportedException("AMV audio block sample count is outside the supported range.");
    this._samples = (int)samples;
    this._silence = new byte[8 + (this._samples + 1) / 2];
    BinaryPrimitives.WriteUInt32LittleEndian(this._silence.AsSpan(4), (uint)this._samples);

    this._output.Write("RIFF\0\0\0\0AMV "u8);
    this._List("hdrl");
    var header = new byte[56];
    _Put(header, 0, (uint)microseconds);
    _Put(header, 32, (uint)video.Width);
    _Put(header, 36, (uint)video.Height);
    _Put(header, 40, this._rate);
    _Put(header, 44, this._scale);
    WriteRiffChunk(this._output, "amvh", header);
    this._List("strl");
    WriteRiffChunk(this._output, "strh", new byte[56]);
    WriteRiffChunk(this._output, "strf", new byte[36]);
    this._List("strl");
    WriteRiffChunk(this._output, "strh", new byte[48]);
    var format = new byte[20];
    BinaryPrimitives.WriteUInt16LittleEndian(format, 1);
    BinaryPrimitives.WriteUInt16LittleEndian(format.AsSpan(2), 1);
    _Put(format, 4, (uint)audio.SampleRate);
    _Put(format, 8, (uint)audio.SampleRate * 2);
    BinaryPrimitives.WriteUInt16LittleEndian(format.AsSpan(12), 2);
    BinaryPrimitives.WriteUInt16LittleEndian(format.AsSpan(14), 16);
    WriteRiffChunk(this._output, "strf", format);
    this._List("movi");
  }

  public static string PrimaryExtension => ".amv";
  public static string[] FileExtensions => [".amv"];

  public static AmvWriter Create(IReadOnlyList<MediaStreamInfo> streams, VideoMetadata metadata) {
    ArgumentNullException.ThrowIfNull(metadata);
    if (metadata.Title != null || metadata.Artist != null || metadata.Album != null ||
        metadata.CreationTime != null || metadata.EncodedBy != null || metadata.CoverArt.Count != 0 ||
        metadata.TextEntries.Count != 0)
      throw new NotSupportedException("AMV has no fields for title, artist, album, creation time, encoder, cover art or text annotations.");
    return new(streams);
  }

  public void WritePacket(CodedPacket packet) {
    if (this._finished)
      throw new InvalidOperationException("The AMV writer has already been finished.");
    if (packet.StreamIndex is not (0 or 1))
      throw new NotSupportedException($"AMV cannot carry packet stream {packet.StreamIndex}.");
    if (packet.Data.IsEmpty)
      throw new InvalidDataException("AMV cannot write an empty packet.");
    // Real players' files vary the block by a sample or a few to follow a non-integral frame period
    // (1837/1838 at 12 fps in the FFmpeg corpus); any block is carried at its own length and count.
    var samples = packet.StreamIndex == 1 ? (int)AmvContainer.AudioSamples(packet.Data.Span) : 0;
    if (packet.StreamIndex == 1 && packet.Data.Length != 8 + (samples + 1) / 2)
      throw new NotSupportedException("AMV audio blocks must hold exactly their announced samples.");

    var expected = packet.StreamIndex == 0 ? this._videoCount : this._audioCount;
    var duration = packet.StreamIndex == 0 ? 1 : samples;
    if ((packet.PresentationTimestamp is { } pts && pts != expected) ||
        (packet.DecodeTimestamp is { } dts && dts != expected) ||
        (packet.Duration is { } length && length != duration))
      throw new NotSupportedException("AMV cannot represent explicit timestamp gaps, reordered packets or conflicting durations.");
    if (!packet.ContainerPrivateData.IsEmpty || packet.FragmentOffsets is { Count: > 1 })
      throw new NotSupportedException("AMV cannot represent packet-private data or fragmented packets.");

    if (this._next != packet.StreamIndex) {
      if (this._next == 1)
        this._Write(1, this._silence);
      else if (this._lastVideo != null)
        this._Write(0, this._lastVideo);
      else
        throw new NotSupportedException("AMV cannot start with audio before the first video frame.");
    }
    this._Write(packet.StreamIndex, packet.Data.Span);
    if (packet.StreamIndex == 0)
      this._lastVideo = packet.Data.ToArray();
  }

  public byte[] Finish() {
    if (this._finished)
      throw new InvalidOperationException("The AMV writer has already been finished.");
    if (this._videoCount == 0)
      throw new InvalidDataException("AMV requires at least one video frame.");
    if (this._next == 1)
      this._Write(1, this._silence);
    this._finished = true;
    if ((this._output.Length & 1) != 0)
      this._output.WriteByte(0);
    this._output.Write("AMV_END_"u8);
    var seconds = (long)((Int128)this._videoCount * this._scale / this._rate);
    var header = this._output.GetBuffer().AsSpan(84, 4);
    header[0] = (byte)(seconds % 60);
    header[1] = (byte)(seconds / 60 % 60);
    BinaryPrimitives.WriteUInt16LittleEndian(header[2..], checked((ushort)(seconds / 3600)));
    return this._output.ToArray();
  }

  private void _List(string type) {
    this._output.Write("LIST\0\0\0\0"u8);
    WriteAscii(this._output, type);
  }

  private void _Write(int stream, ReadOnlySpan<byte> payload) {
    var samples = stream == 1 ? (int)AmvContainer.AudioSamples(payload) : 0;
    this._output.Write(stream == 0 ? "00dc"u8 : "01wb"u8);
    WriteUInt32LittleEndian(this._output, (uint)payload.Length);
    this._output.Write(payload);
    this._next = 1 - stream;
    if (stream == 0)
      ++this._videoCount;
    else
      this._audioCount += samples;
  }

  private static void _Put(Span<byte> target, int offset, uint value)
    => BinaryPrimitives.WriteUInt32LittleEndian(target[offset..], value);
}
