using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using FileFormat.Core;

namespace FileFormat.DwarfCmv;

/// <summary>Muxes complete text grids into CMV chunks; CCMV adds an outer zlib stream.</summary>
// No independent player has been run against the muxer's output yet.
[VerifiedBy(ConformanceOracle.None)]
public sealed class DwarfCmvWriter : IVideoContainerWriter<DwarfCmvWriter> {
  private readonly MemoryStream _output = new();
  private readonly MemoryStream _chunk = new();
  private readonly int _packetSize;
  private readonly bool _wrapped;
  private int _count;
  private long _frames;
  private bool _finished;

  private DwarfCmvWriter(MediaStreamInfo stream) {
    if (stream.Index != 0 || stream.Kind != MediaStreamKind.Video || stream.Codec != DwarfCmvContainer.VideoCodec)
      throw new NotSupportedException("CMV requires one CMV text-grid video stream at index zero.");
    if (stream.Width <= 0 || stream.Height <= 0 || stream.Width % 8 != 0 || stream.Height % 12 != 0
        || (long)(stream.Width / 8) * (stream.Height / 12) > DwarfCmvContainer.MaxCells)
      throw new NotSupportedException("CMV requires bounded dimensions divisible by 8 × 12.");
    var cols = stream.Width / 8;
    var rows = stream.Height / 12;
    this._packetSize = cols * rows * 2;
    var clock = stream.TimeBase.IsKnown ? stream.TimeBase :
      new Rational(stream.FrameRate.Denominator, stream.FrameRate.Numerator);
    var numerator = (Int128)clock.Numerator * 100;
    if (clock.Denominator <= 0 || numerator <= 0 || numerator % clock.Denominator != 0
        || numerator / clock.Denominator > uint.MaxValue)
      throw new NotSupportedException("CMV requires a positive integral centisecond frame duration.");
    var ticks = (uint)(numerator / clock.Denominator);
    if (stream.ContainerPrivateData.IsEmpty) {
      Span<byte> header = stackalloc byte[16];
      BinaryPrimitives.WriteUInt32LittleEndian(header, 10000);
      BinaryPrimitives.WriteInt32LittleEndian(header[4..], cols);
      BinaryPrimitives.WriteInt32LittleEndian(header[8..], rows);
      BinaryPrimitives.WriteUInt32LittleEndian(header[12..], ticks);
      this._output.Write(header);
    } else {
      var privateData = stream.ContainerPrivateData.Span;
      if (privateData[0] > 1)
        throw new InvalidDataException("Unknown CMV wrapper flag.");
      var header = privateData[1..];
      if (DwarfCmvContainer.HeaderLength(header) != header.Length
          || BinaryPrimitives.ReadUInt32LittleEndian(header[4..]) != cols
          || BinaryPrimitives.ReadUInt32LittleEndian(header[8..]) != rows)
        throw new InvalidDataException("CMV private header does not match the grid.");
      var storedTicks = BinaryPrimitives.ReadUInt32LittleEndian(header[12..]);
      if ((storedTicks == 0 ? 2 : storedTicks) != ticks)
        throw new InvalidDataException("CMV private header does not match the clock.");
      this._wrapped = privateData[0] == 1;
      this._output.Write(header);
    }
  }

  public static string PrimaryExtension => DwarfCmvContainer.PrimaryExtension;
  public static string[] FileExtensions => DwarfCmvContainer.FileExtensions;

  public static DwarfCmvWriter Create(IReadOnlyList<MediaStreamInfo> streams, VideoMetadata metadata) {
    ArgumentNullException.ThrowIfNull(streams);
    if (streams.Count != 1)
      throw new NotSupportedException("CMV cannot carry additional audio, subtitle, or data streams.");
    return new(streams[0]);
  }

  public void WritePacket(CodedPacket packet) {
    if (this._finished)
      throw new InvalidOperationException("CMV writer is finished.");
    if (packet.StreamIndex != 0 || packet.Data.Length != this._packetSize)
      throw new InvalidDataException("CMV packet must contain one complete text grid on stream zero.");
    if ((packet.PresentationTimestamp is { } pts && pts != this._frames)
        || (packet.DecodeTimestamp is { } dts && dts != this._frames)
        || (packet.Duration is { } duration && duration != 1)
        || !packet.ContainerPrivateData.IsEmpty)
      throw new InvalidDataException("CMV cannot store arbitrary timestamps or packet metadata.");
    this._chunk.Write(packet.Data.Span);
    ++this._frames;
    if (++this._count == 200 || this._chunk.Length >= 4 * 1024 * 1024)
      this._FlushChunk();
  }

  private void _FlushChunk() {
    if (this._count == 0)
      return;
    using var compressed = new MemoryStream();
    using (var zlib = new ZLibStream(compressed, CompressionLevel.Optimal, true))
      zlib.Write(this._chunk.GetBuffer().AsSpan(0, (int)this._chunk.Length));
    Span<byte> size = stackalloc byte[4];
    BinaryPrimitives.WriteInt32LittleEndian(size, (int)compressed.Length);
    this._output.Write(size);
    compressed.WriteTo(this._output);
    this._chunk.SetLength(0);
    this._count = 0;
  }

  public byte[] Finish() => this._Finish(this._wrapped);

  public IReadOnlyList<ContainerFile> FinishFiles(string fileName)
    => [new(fileName, this._Finish(string.Equals(Path.GetExtension(fileName), ".ccmv", StringComparison.OrdinalIgnoreCase)))];

  private byte[] _Finish(bool wrapped) {
    if (this._finished)
      throw new InvalidOperationException("CMV writer is finished.");
    this._finished = true;
    this._FlushChunk();
    if (!wrapped)
      return this._output.ToArray();
    if (this._output.Length > DwarfCmvContainer.MaxOuterBytes)
      throw new InvalidDataException("CCMV exceeds the outer expansion limit.");
    using var output = new MemoryStream();
    using (var zlib = new ZLibStream(output, CompressionLevel.Optimal, true))
      this._output.WriteTo(zlib);
    return output.ToArray();
  }
}
