using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Fst;

/// <summary>Rebuilds an FST frame table around already coded video and PCM packets.</summary>
// NihAV has not yet been run against the writer.
[VerifiedBy(ConformanceOracle.None)]
public sealed class FstWriter : IVideoContainerWriter<FstWriter> {

  private readonly byte[] _header;
  private readonly bool _hasAudio;
  private readonly List<(byte[] Video, byte[] Audio)> _frames = [];
  private long _samples;
  private bool _finished;
  private bool _originalHeader;

  private FstWriter(IReadOnlyList<MediaStreamInfo> streams, VideoMetadata metadata) {
    ArgumentNullException.ThrowIfNull(streams);
    ArgumentNullException.ThrowIfNull(metadata);
    if (streams.Count is < 1 or > 2 || streams[0].Index != 0 || streams[0].Kind != MediaStreamKind.Video
        || !streams[0].Codec.EqualsIgnoringCase(FstContainer.VideoCodec))
      throw new NotSupportedException("FST requires FSTV video at stream zero and optionally mono PCM at stream one.");
    var video = streams[0];
    if (video.Width <= 0 || video.Height <= 0 || video.BitsPerPixel is not (0 or 8)
        || video.TimeBase.Numerator != 1 || video.TimeBase.Denominator is <= 0 or > uint.MaxValue
        || !video.CodecPrivateData.IsEmpty)
      throw new NotSupportedException("FST requires positive 8-bit video geometry and an integer frame rate.");
    var rate = 0;
    this._hasAudio = streams.Count == 2;
    if (this._hasAudio) {
      var audio = streams[1];
      if (audio.Index != 1 || audio.Kind != MediaStreamKind.Audio
          || !audio.Codec.EqualsIgnoringCase(FstContainer.AudioCodec)
          || audio.Channels != 1 || audio.BitsPerSample != 16 || audio.SampleRate <= 0
          || audio.TimeBase != new Rational(1, audio.SampleRate)
          || !audio.CodecPrivateData.IsEmpty || !audio.ContainerPrivateData.IsEmpty)
        throw new NotSupportedException("FST carries only signed 16-bit little-endian mono PCM, not FCMP or other audio.");
      rate = audio.SampleRate;
    }

    this._originalHeader = !video.ContainerPrivateData.IsEmpty;
    if (this._originalHeader) {
      this._header = video.ContainerPrivateData.ToArray();
      if (this._header.Length != FstContainer.HeaderSize || FstContainer.MatchesSignature(this._header) != true
          || BinaryPrimitives.ReadUInt32LittleEndian(this._header.AsSpan(4)) != (uint)video.Width
          || BinaryPrimitives.ReadUInt32LittleEndian(this._header.AsSpan(8)) != (uint)video.Height
          || BinaryPrimitives.ReadUInt32LittleEndian(this._header.AsSpan(20)) != (uint)video.TimeBase.Denominator
          || BinaryPrimitives.ReadUInt32LittleEndian(this._header.AsSpan(24)) != (uint)rate
          || (this._hasAudio && BinaryPrimitives.ReadUInt16LittleEndian(this._header.AsSpan(28)) != 16))
        throw new NotSupportedException("FST packet-copy remux requires unchanged original stream geometry and timing.");
    } else {
      this._header = new byte[FstContainer.HeaderSize];
      "2TSF"u8.CopyTo(this._header);
      BinaryPrimitives.WriteUInt32LittleEndian(this._header.AsSpan(4), (uint)video.Width);
      BinaryPrimitives.WriteUInt32LittleEndian(this._header.AsSpan(8), (uint)video.Height);
      BinaryPrimitives.WriteUInt32LittleEndian(this._header.AsSpan(20), (uint)video.TimeBase.Denominator);
      BinaryPrimitives.WriteUInt32LittleEndian(this._header.AsSpan(24), (uint)rate);
      BinaryPrimitives.WriteUInt16LittleEndian(this._header.AsSpan(28), this._hasAudio ? (ushort)16 : (ushort)0);
    }
  }

  public static string PrimaryExtension => ".fst";
  public static string[] FileExtensions => [".fst"];
  public static FstWriter Create(IReadOnlyList<MediaStreamInfo> streams, VideoMetadata metadata) => new(streams, metadata);

  public void WritePacket(CodedPacket packet) {
    if (this._finished)
      throw new InvalidOperationException("The FST writer has already been finished.");
    if (!packet.ContainerPrivateData.IsEmpty)
      throw new NotSupportedException("FST has no representation for packet-private metadata.");

    if (packet.StreamIndex == 0) {
      var frame = this._frames.Count;
      if (packet.Data.Length < 3 || (packet.PresentationTimestamp is { } pts && pts != frame)
          || (packet.DecodeTimestamp is { } dts && dts != frame)
          || (packet.Duration is { } duration && duration != 1))
        throw new InvalidDataException("FST video packets must be complete and in consecutive frame order.");
      this._frames.Add((packet.Data.ToArray(), []));
      return;
    }

    if (packet.StreamIndex != 1 || !this._hasAudio || this._frames.Count == 0)
      throw new InvalidDataException("FST audio must follow its corresponding video frame.");
    var last = this._frames[^1];
    if (last.Audio.Length != 0 || packet.Data.Length is 0 or > ushort.MaxValue || (packet.Data.Length & 1) != 0
        || (packet.PresentationTimestamp is { } audioPts && audioPts != this._samples)
        || (packet.DecodeTimestamp is { } audioDts && audioDts != this._samples)
        || (packet.Duration is { } audioDuration && audioDuration != packet.Data.Length / 2))
      throw new InvalidDataException("FST accepts at most one sample-aligned PCM block per frame at the cumulative sample clock.");
    this._frames[^1] = (last.Video, packet.Data.ToArray());
    this._samples += packet.Data.Length / 2;
  }

  public byte[] Finish() {
    if (this._finished)
      throw new InvalidOperationException("The FST writer has already been finished.");
    this._finished = true;

    BinaryPrimitives.WriteUInt32LittleEndian(this._header.AsSpan(16), (uint)this._frames.Count);
    if (!this._originalHeader) {
      uint max = 0;
      foreach (var frame in this._frames)
        max = Math.Max(max, (uint)frame.Video.Length + (uint)frame.Audio.Length);
      BinaryPrimitives.WriteUInt32LittleEndian(this._header.AsSpan(12), max);
    }

    using var output = new MemoryStream();
    output.Write(this._header);
    Span<byte> entry = stackalloc byte[FstContainer.EntrySize];
    foreach (var frame in this._frames) {
      BinaryPrimitives.WriteUInt32LittleEndian(entry, (uint)frame.Video.Length);
      BinaryPrimitives.WriteUInt16LittleEndian(entry[4..], (ushort)frame.Audio.Length);
      output.Write(entry);
    }
    foreach (var frame in this._frames) {
      output.Write(frame.Video);
      output.Write(frame.Audio);
    }
    return output.ToArray();
  }
}
