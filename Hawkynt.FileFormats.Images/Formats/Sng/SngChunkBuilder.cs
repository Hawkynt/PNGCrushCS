using System;
using System.Buffers;
using System.Buffers.Binary;
using System.IO;
using System.IO.Compression;
using System.Text;

namespace FileFormat.Sng;

/// <summary>Puts the content of a chunk together, most significant byte first.</summary>
internal sealed class SngChunkBuilder {

  /// <summary>What one is in <c>gAMA</c> and <c>cHRM</c>.</summary>
  public const double One = 100000;

  private readonly ArrayBufferWriter<byte> _bytes = new();

  public byte[] ToArray() => this._bytes.WrittenSpan.ToArray();

  public SngChunkBuilder Bytes(ReadOnlySpan<byte> value) {
    this._bytes.Write(value);
    return this;
  }

  public SngChunkBuilder Byte(long value) => this.Bytes([(byte)value]);

  public SngChunkBuilder Short(long value) => this.Bytes([(byte)(value >> 8), (byte)value]);

  public SngChunkBuilder Long(long value) {
    Span<byte> bytes = stackalloc byte[4];
    BinaryPrimitives.WriteUInt32BigEndian(bytes, (uint)value);
    return this.Bytes(bytes);
  }

  public SngChunkBuilder Sample(long value, bool isWide) => isWide ? this.Short(value) : this.Byte(value);

  public SngChunkBuilder Fixed(double value) => this.Long((long)Math.Clamp(Math.Round(value * One), 0, uint.MaxValue));

  /// <summary>Adds characters whose codes are the bytes of the file.</summary>
  public SngChunkBuilder Text(string value) => this.Bytes(Encoding.Latin1.GetBytes(value));

  public SngChunkBuilder Deflated(ReadOnlySpan<byte> value) {
    using var result = new MemoryStream();
    using (var deflate = new ZLibStream(result, CompressionLevel.SmallestSize, leaveOpen: true))
      deflate.Write(value);

    return this.Bytes(result.ToArray());
  }
}
