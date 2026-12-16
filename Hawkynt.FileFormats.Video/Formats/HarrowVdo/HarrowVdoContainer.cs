using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;
using Hawkynt.FileFormats.Video;

namespace FileFormat.HarrowVdo;

/// <summary>Harrow Media Artform animation, with one palette and a sequence of RLE rectangle records.</summary>
public sealed class HarrowVdoContainer : IVideoContainerReader<HarrowVdoContainer> {

  internal const int HeaderSize = 784;
  internal const int FrameHeaderSize = 16;
  private readonly ReadOnlyMemory<byte> _data;

  private HarrowVdoContainer(ReadOnlyMemory<byte> data) => this._data = data;

  public static string PrimaryExtension => ".vdo";
  public static string[] FileExtensions => [".vdo", ".vd"];

  public static bool? MatchesSignature(ReadOnlySpan<byte> header)
    => header.Length >= 8 && header[..8].SequenceEqual("Artform\0"u8) ? true : null;

  public static HarrowVdoContainer FromSpan(ReadOnlySpan<byte> data) => FromBytes(data.ToArray());

  public static HarrowVdoContainer FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    if (MatchesSignature(data) != true)
      throw new NotSupportedException("The file has no Harrow Media Artform signature.");
    if (data.Length < HeaderSize)
      throw new InvalidDataException("The VDO header or palette is truncated.");
    if (BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(8)) > 1)
      throw new NotSupportedException("Only Harrow Media VDO versions 0 and 1 are documented.");
    if (BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(10)) == 0
        || BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(12)) == 0)
      throw new InvalidDataException("The VDO canvas has no pixels.");

    return new(data);
  }

  public static HarrowVdoContainer FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    return FromBytes(File.ReadAllBytes(file.FullName));
  }

  public static IReadOnlyList<MediaStreamInfo> Streams(HarrowVdoContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    var header = container._data.Span;
    return [new() {
      Index = 0,
      Kind = MediaStreamKind.Video,
      CodecId = "vdo",
      Width = BinaryPrimitives.ReadUInt16LittleEndian(header[10..]),
      Height = BinaryPrimitives.ReadUInt16LittleEndian(header[12..]),
      BitsPerPixel = 8,
      CodecPrivateData = container._data.Slice(16, 768),
      ContainerPrivateData = new byte[] { header[8], header[9], header[14], header[15] },
    }];
  }

  public static IEnumerable<CodedPacket> ReadPackets(HarrowVdoContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    var data = container._data;
    for (var offset = HeaderSize; offset < data.Length;) {
      var size = _RecordSize(data.Span[offset..]);
      yield return new(0, data.Slice(offset, size));
      offset += size;
    }
  }

  public static IEnumerable<CodedPacket> ReadPackets(HarrowVdoContainer container, int streamIndex)
    => streamIndex == 0 ? ReadPackets(container) : [];

  public static VideoMetadata Metadata(HarrowVdoContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    return VideoMetadata.Empty;
  }

  internal static int _RecordSize(ReadOnlySpan<byte> record) {
    if (record.Length < FrameHeaderSize)
      throw new InvalidDataException("The VDO frame header is truncated.");
    var payloadSize = BinaryPrimitives.ReadUInt32LittleEndian(record[12..]);
    if (payloadSize > (uint)(record.Length - FrameHeaderSize))
      throw new InvalidDataException("The VDO frame payload is truncated.");
    return FrameHeaderSize + (int)payloadSize;
  }
}

/// <summary>Preserves complete Artform frame records without re-encoding their RLE.</summary>
[VerifiedBy(ConformanceOracle.None)]
public sealed class HarrowVdoWriter : IVideoContainerWriter<HarrowVdoWriter> {

  private readonly MemoryStream _output = new();
  private bool _finished;

  private HarrowVdoWriter(MediaStreamInfo stream) {
    var header = new byte[HarrowVdoContainer.HeaderSize];
    "Artform\0"u8.CopyTo(header);
    stream.ContainerPrivateData.Span[..2].CopyTo(header.AsSpan(8));
    BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(10), (ushort)stream.Width);
    BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(12), (ushort)stream.Height);
    stream.ContainerPrivateData.Span[2..].CopyTo(header.AsSpan(14));
    stream.CodecPrivateData.Span.CopyTo(header.AsSpan(16));
    this._output.Write(header);
  }

  public static string PrimaryExtension => HarrowVdoContainer.PrimaryExtension;
  public static string[] FileExtensions => HarrowVdoContainer.FileExtensions;

  public static HarrowVdoWriter Create(IReadOnlyList<MediaStreamInfo> streams, VideoMetadata metadata) {
    ArgumentNullException.ThrowIfNull(streams);
    ArgumentNullException.ThrowIfNull(metadata);
    if (streams.Count != 1)
      throw new NotSupportedException("Harrow VDO holds exactly one video stream.");
    var stream = streams[0];
    if (stream.Index != 0 || stream.Kind != MediaStreamKind.Video
        || stream.Codec != CodecTag.None || stream.Handler != CodecTag.None
        || !string.Equals(stream.CodecId, "vdo", StringComparison.OrdinalIgnoreCase)
        || stream.Width is <= 0 or > ushort.MaxValue || stream.Height is <= 0 or > ushort.MaxValue
        || stream.BitsPerPixel != 8 || stream.CodecPrivateData.Length != 768
        || stream.ContainerPrivateData.Length != 4
        || BinaryPrimitives.ReadUInt16LittleEndian(stream.ContainerPrivateData.Span) > 1)
      throw new NotSupportedException("Harrow VDO requires a version 0 or 1 indexed VDO stream with its original palette and header words.");
    if (!metadata.IsEmpty || stream.FrameRate.IsKnown || stream.TimeBase.IsKnown
        || stream.DeclaredFrameCount != null || stream.Name != null || stream.Language != null
        || stream.SampleRate != 0 || stream.Channels != 0 || stream.BitsPerSample != 0)
      throw new NotSupportedException("Harrow VDO has no documented representation for timing or additional metadata.");
    return new(stream);
  }

  public void WritePacket(CodedPacket packet) {
    if (this._finished)
      throw new InvalidOperationException("The VDO writer has already been finished.");
    if (packet.StreamIndex != 0 || packet.PresentationTimestamp != null || packet.DecodeTimestamp != null
        || packet.Duration != null || packet.IsKeyFrame || !packet.ContainerPrivateData.IsEmpty || packet.FragmentOffsets != null)
      throw new InvalidDataException("Harrow VDO requires an unfragmented frame record without additional packet metadata.");
    if (HarrowVdoContainer._RecordSize(packet.Data.Span) != packet.Data.Length)
      throw new InvalidDataException("A VDO packet must contain exactly one complete frame record.");
    this._output.Write(packet.Data.Span);
  }

  public byte[] Finish() {
    if (this._finished)
      throw new InvalidOperationException("The VDO writer has already been finished.");
    this._finished = true;
    return this._output.ToArray();
  }
}
