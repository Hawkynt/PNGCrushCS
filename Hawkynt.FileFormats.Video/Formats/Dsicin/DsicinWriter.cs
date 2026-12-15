using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Dsicin;

/// <summary>Remuxes already coded Delphine CIN video and DPCM audio packets.</summary>
public sealed class DsicinWriter : IVideoContainerWriter<DsicinWriter> {

  private readonly MemoryStream _output = new();
  private CodedPacket? _pending;
  private uint _maxVideo;
  private ushort _maxAudio;
  private readonly uint? _declaredVideo;
  private readonly ushort? _declaredAudio;
  private long _videoPts, _audioPts;
  private bool _firstAudio = true;
  private bool _finished;

  private DsicinWriter(IReadOnlyList<MediaStreamInfo> streams) {
    ArgumentNullException.ThrowIfNull(streams);
    if (streams.Count != 2)
      throw new NotSupportedException("Delphine CIN needs video and mono DPCM stream descriptions.");
    var video = streams[0];
    var audio = streams[1];
    if (video.Index != 0 || video.Kind != MediaStreamKind.Video || video.Codec != DsicinContainer.VideoCodec
        || video.Width is <= 0 or > ushort.MaxValue || video.Height is <= 0 or > ushort.MaxValue
        || video.TimeBase != new Rational(1, 12))
      throw new NotSupportedException("Delphine CIN needs DSIV video at 12 frames/s with 16-bit dimensions.");
    if (audio.Index != 1 || audio.Kind != MediaStreamKind.Audio || audio.Codec != DsicinContainer.AudioCodec
        || audio.SampleRate != 22050 || audio.Channels != 1 || audio.BitsPerSample != 16
        || audio.TimeBase != new Rational(1, 22050))
      throw new NotSupportedException("Delphine CIN needs DSIA 22050 Hz, 16-bit mono DPCM.");
    if (video.ContainerPrivateData.Length is not (0 or 4) || audio.ContainerPrivateData.Length is not (0 or 2))
      throw new NotSupportedException("Invalid Delphine CIN advisory size fields.");
    if (!video.ContainerPrivateData.IsEmpty)
      this._declaredVideo = BinaryPrimitives.ReadUInt32LittleEndian(video.ContainerPrivateData.Span);
    if (!audio.ContainerPrivateData.IsEmpty)
      this._declaredAudio = BinaryPrimitives.ReadUInt16LittleEndian(audio.ContainerPrivateData.Span);
    Span<byte> header = stackalloc byte[DsicinContainer.HeaderSize];
    header.Clear();
    BinaryPrimitives.WriteUInt32LittleEndian(header, DsicinContainer.Magic);
    BinaryPrimitives.WriteUInt16LittleEndian(header[8..], (ushort)video.Width);
    BinaryPrimitives.WriteUInt16LittleEndian(header[10..], (ushort)video.Height);
    BinaryPrimitives.WriteUInt32LittleEndian(header[12..], 22050);
    header[16] = 16;
    this._output.Write(header);
  }

  public static string PrimaryExtension => ".cin";
  public static string[] FileExtensions => [".cin"];

  public static DsicinWriter Create(IReadOnlyList<MediaStreamInfo> streams, VideoMetadata metadata) {
    ArgumentNullException.ThrowIfNull(metadata);
    return new(streams);
  }

  public void WritePacket(CodedPacket packet) {
    if (this._finished)
      throw new InvalidOperationException("The Delphine CIN writer has already finished.");
    switch (packet.StreamIndex) {
      case 0:
        _CheckTiming(packet, this._videoPts, 1);
        if (this._pending is { } previous)
          this._WriteRecord(previous, default);
        ++this._videoPts;
        this._pending = packet;
        break;
      case 1:
        if (this._pending is not { } video)
          throw new InvalidDataException("Delphine CIN audio must follow its video record.");
        if ((packet.Data.Length > ushort.MaxValue && this._declaredAudio is null) || packet.Data.Length < (this._firstAudio ? 2 : 1))
          throw new InvalidDataException("Delphine CIN audio packet size cannot be represented.");
        var duration = packet.Data.Length - (this._firstAudio ? 1 : 0);
        _CheckTiming(packet, this._audioPts, duration);
        this._WriteRecord(video, packet.Data);
        this._pending = null;
        this._audioPts += duration;
        this._firstAudio = false;
        break;
      default:
        throw new NotSupportedException($"Delphine CIN cannot store stream {packet.StreamIndex}.");
    }
  }

  private static void _CheckTiming(CodedPacket packet, long timestamp, long duration) {
    if ((packet.PresentationTimestamp is { } pts && pts != timestamp)
        || (packet.DecodeTimestamp is { } dts && dts != timestamp)
        || (packet.Duration is { } length && length != duration))
      throw new InvalidDataException("Delphine CIN has implicit timing; the supplied packet timing cannot be represented.");
  }

  private void _WriteRecord(CodedPacket packet, ReadOnlyMemory<byte> audio) {
    var video = packet.Data.Span;
    if (video.Length < 4 || video[0] > 1 || packet.ContainerPrivateData.Length > 1)
      throw new InvalidDataException("Invalid Delphine CIN video packet prefix.");
    var count = BinaryPrimitives.ReadUInt16LittleEndian(video[1..]);
    if ((video[0] == 0 && count > 256) || (video[0] == 1 && count is 0 or > 32768))
      throw new InvalidDataException("Invalid Delphine CIN palette count.");
    var paletteBytes = count * (3 + video[0]);
    if (video.Length - 4 < paletteBytes)
      throw new InvalidDataException("Truncated Delphine CIN palette.");
    var bitmapSize = (uint)(video.Length - 4 - paletteBytes);
    Span<byte> header = stackalloc byte[DsicinContainer.FrameHeaderSize];
    header[0] = video[3];
    header[1] = packet.ContainerPrivateData.IsEmpty ? (byte)1 : packet.ContainerPrivateData.Span[0];
    BinaryPrimitives.WriteInt16LittleEndian(header[2..], (short)(video[0] == 0 ? count : -count));
    BinaryPrimitives.WriteUInt32LittleEndian(header[4..], bitmapSize);
    BinaryPrimitives.WriteUInt32LittleEndian(header[8..], (uint)audio.Length);
    BinaryPrimitives.WriteUInt32LittleEndian(header[12..], DsicinContainer.FrameMarker);
    this._output.Write(header);
    this._output.Write(video[4..]);
    this._output.Write(audio.Span);
    this._maxVideo = Math.Max(this._maxVideo, bitmapSize);
    if (this._declaredAudio is null)
      this._maxAudio = Math.Max(this._maxAudio, (ushort)audio.Length);
  }

  public byte[] Finish() {
    if (this._finished)
      throw new InvalidOperationException("The Delphine CIN writer has already finished.");
    if (this._pending is { } video)
      this._WriteRecord(video, default);
    this._finished = true;
    var header = this._output.GetBuffer().AsSpan(0, DsicinContainer.HeaderSize);
    BinaryPrimitives.WriteUInt32LittleEndian(header[4..], this._declaredVideo ?? this._maxVideo);
    BinaryPrimitives.WriteUInt16LittleEndian(header[18..], this._declaredAudio ?? this._maxAudio);
    return this._output.ToArray();
  }
}
