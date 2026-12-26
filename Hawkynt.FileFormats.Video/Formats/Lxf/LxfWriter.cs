using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Lxf;

/// <summary>Writes a version-1 ("advanced") LXF clip: one SD video stream and optionally one 48 kHz PCM stream.</summary>
/// <remarks>
/// The file opens with a segment packet whose disk segment gives the duration, the video format, the GOP hints
/// and the number of audio tracks, followed by one video packet per frame and planar audio packets, interleaved
/// by start time with the video first at equal times, as the vendor's own sample is. Every header carries the
/// checksum that makes its words sum to zero. Times are in 720 kHz units: 28,800 per PAL frame, 24,024 per NTSC
/// frame and 15 per audio sample.
/// <para/>
/// Audio is re-cut into the packet length a VR server writes and FFmpeg's demuxer reads the video standard from:
/// 1,920 samples (one PAL frame) or 8,008 samples (five NTSC frames); only the last packet may be shorter.
/// Interleaved PCM is accepted and stored planar, one track after another, as LXF stores it.
/// </remarks>
[VerifiedBy(ConformanceOracle.FFmpeg)]
public sealed class LxfWriter : IVideoContainerWriter<LxfWriter> {

  private const int _HEADER_SIZE = 72;

  private readonly int _videoFormat;
  private readonly bool _ntsc;
  private readonly int _channels;
  private readonly int _bits;
  private readonly bool _planarInput;
  private readonly List<byte[]> _frames = [];
  private readonly List<int> _pictureTypes = [];
  private readonly MemoryStream[] _tracks;
  private bool _closedGop = true;
  private bool _finished;

  private LxfWriter(IReadOnlyList<MediaStreamInfo> streams, VideoMetadata metadata) {
    ArgumentNullException.ThrowIfNull(streams);
    ArgumentNullException.ThrowIfNull(metadata);
    if (streams.Count is 0 or > 2)
      throw new NotSupportedException($"LXF carries one video stream and at most one audio stream; {streams.Count} streams were supplied.");

    var video = streams[0];
    if (video.Index != 0 || video.Kind != MediaStreamKind.Video)
      throw new NotSupportedException("An LXF clip's first stream is its video, stream index zero.");

    this._videoFormat = _VideoFormat(video);
    var rate = video.FrameRate.IsKnown ? video.FrameRate
      : video.TimeBase.IsKnown ? new Rational(video.TimeBase.Denominator, video.TimeBase.Numerator)
      : Rational.Unknown;
    if (rate.Numerator * 1 == rate.Denominator * 25)
      this._ntsc = false;
    else if (rate.Numerator * 1001 == rate.Denominator * 30000)
      this._ntsc = true;
    else
      throw new NotSupportedException($"LXF material runs at 25 or 30000/1001 frames per second; {rate} is neither.");

    if (streams.Count == 2) {
      var audio = streams[1];
      if (audio.Index != 1 || audio.Kind != MediaStreamKind.Audio)
        throw new NotSupportedException("An LXF clip's second stream is its audio, stream index one.");
      if (audio.SampleRate != LxfContainer.SAMPLE_RATE)
        throw new NotSupportedException($"LXF audio is sampled at 48 kHz; the stream has {audio.SampleRate} Hz.");
      if (audio.Channels is < 1 or > 8)
        throw new NotSupportedException($"An LXF disk segment records 1 to 8 audio tracks; the stream has {audio.Channels} channels.");

      (this._bits, this._planarInput) = audio.CodecId?.ToLowerInvariant() switch {
        "pcm_s16le_planar" => (16, true),
        "pcm_s24le_planar" => (24, true),
        "pcm_s32le_planar" => (32, true),
        "pcm_s16le" => (16, false),
        "pcm_s24le" => (24, false),
        "pcm_s32le" => (32, false),
        "a_pcm/int/lit" when audio.BitsPerSample is 16 or 24 or 32 => (audio.BitsPerSample, false),
        _ when audio.Codec.Value == 1 && audio.BitsPerSample is 16 or 24 or 32 => (audio.BitsPerSample, false),
        _ => throw new NotSupportedException($"LXF audio is 16-, 24- or 32-bit little-endian PCM; the stream is {audio.Codec} ({audio.CodecId})."),
      };
      this._channels = audio.Channels;
    }

    this._tracks = new MemoryStream[this._channels];
    for (var i = 0; i < this._channels; ++i)
      this._tracks[i] = new();
  }

  public static string PrimaryExtension => ".lxf";
  public static string[] FileExtensions => [".lxf"];

  public static LxfWriter Create(IReadOnlyList<MediaStreamInfo> streams, VideoMetadata metadata) => new(streams, metadata);

  public void WritePacket(CodedPacket packet) {
    if (this._finished)
      throw new InvalidOperationException("The LXF writer has already been finished.");

    switch (packet.StreamIndex) {
      case 0:
        this._frames.Add(packet.Data.ToArray());
        this._pictureTypes.Add(this._PictureType(packet));
        break;
      case 1 when this._channels != 0:
        this._AppendAudio(packet.Data.Span);
        break;
      default:
        throw new InvalidDataException($"LXF has no stream {packet.StreamIndex}.");
    }
  }

  public byte[] Finish() {
    if (this._finished)
      throw new InvalidOperationException("The LXF writer has already been finished.");

    this._finished = true;
    var frameTicks = this._ntsc ? LxfContainer.NTSC_FRAME_TICKS : LxfContainer.PAL_FRAME_TICKS;
    var chunk = this._ntsc ? 8008 : 1920;
    var bytesPerSample = this._bits / 8;
    var samples = this._channels == 0 ? 0 : (int)(this._tracks[0].Length / bytesPerSample);
    var bitRate = this._frames.Count == 0 ? 0
      : (int)Math.Min(255, Math.Round(this._TotalVideoBytes() * 8d * frameTicks / 720000d / this._frames.Count / 1_000_000d));

    var output = new MemoryStream();
    this._WriteSegment(output, bitRate);

    var frame = 0;
    var sample = 0;
    var planes = new byte[this._channels][];
    for (var c = 0; c < this._channels; ++c)
      planes[c] = this._tracks[c].ToArray();

    while (frame < this._frames.Count || sample < samples) {
      var videoAt = frame < this._frames.Count ? frame * frameTicks : long.MaxValue;
      var audioAt = sample < samples ? sample * 15L : long.MaxValue;
      if (videoAt <= audioAt) {
        this._WriteVideo(output, frame, frameTicks, bitRate);
        ++frame;
        continue;
      }

      var count = Math.Min(chunk, samples - sample);
      var trackSize = count * bytesPerSample;
      var header = _Header(1, sample * 15L, count * 15L);
      BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(40), (uint)(this._bits << 6 | this._bits));
      BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(44), (uint)((1L << this._channels) - 1));
      BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(48), (uint)trackSize);
      _Seal(header);
      output.Write(header);
      foreach (var plane in planes)
        output.Write(plane, sample * bytesPerSample, trackSize);

      sample += count;
    }

    return output.ToArray();
  }

  private long _TotalVideoBytes() {
    var total = 0L;
    foreach (var frame in this._frames)
      total += frame.Length;
    return total;
  }

  private void _WriteSegment(MemoryStream output, int bitRate) {
    var frameTicks = this._ntsc ? LxfContainer.NTSC_FRAME_TICKS : LxfContainer.PAL_FRAME_TICKS;
    var header = _Header(2, 0, this._frames.Count * frameTicks);
    BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(40), 1);
    BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(44), LxfContainer.DISK_SEGMENT_SIZE);
    BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(48), 0);
    _Seal(header);
    output.Write(header);

    // The disk segment: links, cluster counts and the VR ID are zero; what a reader needs is the duration,
    // the video parameters, the time code type and the number of audio tracks.
    var segment = new byte[LxfContainer.DISK_SEGMENT_SIZE];
    BinaryPrimitives.WriteUInt32LittleEndian(segment.AsSpan(32), (uint)this._frames.Count);
    BinaryPrimitives.WriteUInt32LittleEndian(segment.AsSpan(40), this._VideoParameters(bitRate, 0));
    segment[60] = (byte)(this._ntsc ? 0 : 2);
    BinaryPrimitives.WriteUInt32LittleEndian(segment.AsSpan(116), (uint)(this._channels << 2));
    output.Write(segment);
  }

  private void _WriteVideo(MemoryStream output, int index, long frameTicks, int bitRate) {
    var frame = this._frames[index];
    var header = _Header(0, index * frameTicks, frameTicks);
    BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(40), this._VideoParameters(bitRate, this._pictureTypes[index]));
    BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(44), (uint)frame.Length);
    _Seal(header);
    output.Write(header);
    output.Write(frame);
  }

  /// <summary>The packed VIDEO_PARAMS word: format:4, N:7, M:3, bit rate:8, picture type:2.</summary>
  private uint _VideoParameters(int bitRate, int pictureType) {
    // The vendor's note calls N and M hints and recommends 15 and 3 for long-GOP MPEG; intra formats use 1, 1.
    var mpeg = this._videoFormat is 1 or 2 or 3 or 9;
    var n = mpeg ? 15u : 1u;
    var m = mpeg ? 3u : 1u;
    return (uint)this._videoFormat | n << 4 | m << 11 | (uint)bitRate << 14 | (uint)pictureType << 22;
  }

  private static byte[] _Header(int type, long start, long duration) {
    var header = new byte[_HEADER_SIZE];
    "LEITCH\0\0"u8.CopyTo(header);
    BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(8), 1);
    BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(12), _HEADER_SIZE);
    BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(16), (uint)type);
    BinaryPrimitives.WriteInt64LittleEndian(header.AsSpan(24), start);
    BinaryPrimitives.WriteInt64LittleEndian(header.AsSpan(32), duration);
    return header;
  }

  /// <summary>Stores the checksum that makes the header's 32-bit little-endian words sum to zero.</summary>
  private static void _Seal(byte[] header) {
    var sum = 0u;
    for (var i = 0; i < header.Length; i += 4)
      if (i != 64)
        sum += BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(i));

    BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(64), 0u - sum);
  }

  private static int _VideoFormat(MediaStreamInfo stream) {
    var id = stream.CodecId?.ToLowerInvariant();
    var tag = stream.Codec;
    bool Is(params string[] tags) {
      foreach (var candidate in tags)
        if (tag == CodecTag.FromCharacters(candidate))
          return true;
      return false;
    }

    if (id == "mpeg2video" || Is("MPG2", "mp2v", "MPEG", "m2v1"))
      return 2;
    if (id == "mpeg1video" || Is("MPG1", "mp1v"))
      return 1;
    if (id == "mjpeg" || Is("MJPG", "jpeg"))
      return 0;
    if (Is("dv50", "dv5n", "dv5p"))
      return 6;
    if (Is("dv25", "dvcp", "dvpp"))
      return 5;
    if (id == "dvvideo" || Is("dvsd"))
      return 4;

    throw new NotSupportedException($"LXF carries Motion JPEG, MPEG-1, MPEG-2 and DV video; {stream.Codec} ({stream.CodecId}) is none of them.");
  }

  /// <summary>
  /// The LXF picture type of a frame: 0 an I picture of a closed GOP, 1 of an open one, 2 P and 3 B. Intra
  /// formats are always 0. For MPEG, the closed_gop flag of the GOP header before the picture decides between
  /// 0 and 1, and the picture coding type of the picture header between I, P and B.
  /// </summary>
  private int _PictureType(CodedPacket packet) {
    if (this._videoFormat is not (1 or 2 or 3 or 9))
      return 0;

    var data = packet.Data.Span;
    var code = uint.MaxValue;
    for (var i = 0; i + 2 < data.Length; ++i) {
      code = code << 8 | data[i];
      if (code == 0x1B8 && i + 4 < data.Length)
        this._closedGop = (data[i + 4] >> 6 & 1) == 1;
      if (code == 0x100)
        return (data[i + 2] >> 3 & 7) switch {
          1 => this._closedGop ? 0 : 1,
          2 => 2,
          _ => 3,
        };
    }

    return packet.IsKeyFrame ? 0 : 2;
  }

  private void _AppendAudio(ReadOnlySpan<byte> data) {
    var bytesPerSample = this._bits / 8;
    var frame = bytesPerSample * this._channels;
    if (data.Length % frame != 0)
      throw new InvalidDataException($"A {this._channels}-channel {this._bits}-bit PCM packet must hold whole sample frames; this one has {data.Length} bytes.");

    var count = data.Length / frame;
    if (this._planarInput) {
      for (var c = 0; c < this._channels; ++c)
        this._tracks[c].Write(data.Slice(c * count * bytesPerSample, count * bytesPerSample));
      return;
    }

    for (var s = 0; s < count; ++s)
      for (var c = 0; c < this._channels; ++c)
        this._tracks[c].Write(data.Slice((s * this._channels + c) * bytesPerSample, bytesPerSample));
  }
}
