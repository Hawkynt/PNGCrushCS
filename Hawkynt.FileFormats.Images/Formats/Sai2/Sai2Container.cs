using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace FileFormat.Sai2;

/// <summary>The outside of a document: a header of 64 bytes, a list of chunks, and the chunks.</summary>
internal sealed class Sai2Container {

  public const int HeaderSize = 64;
  public const int EntrySize = 16;
  public const long MaximumPixels = 1L << 27;

  /// <summary>The numbers of the tiles of the finished picture have one byte, and the largest means the end of a row.</summary>
  public const int MaximumEdge = 255 * Sai2Integrated.Edge;

  public static ReadOnlySpan<byte> Signature => "SAI-CANVAS-TYPE0"u8;

  /// <summary>What packed pixels begin with.</summary>
  public static ReadOnlySpan<byte> PackedTag => "dpcm"u8;

  private const double _CentimetresPerInch = 2.54;

  private readonly byte[] _data;
  private readonly List<(string Tag, uint Id, int Start, int End)> _chunks = [];

  public Sai2Container(byte[] data) {
    this._data = data;
    if (!TryReadHeader(data, out var width, out var height, out var dpi))
      throw new InvalidDataException("This is no document of PaintTool SAI 2, or its canvas has a size that cannot be read.");

    (this.Width, this.Height, this.Dpi) = (width, height, dpi);
    this.HasOpacity = (data[17] & 7) == 0;
    var count = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(32));
    if (count > (data.Length - HeaderSize) / EntrySize)
      throw new InvalidDataException("The list of chunks is damaged.");

    // A chunk ends where the next one begins, so the last one is looked at first.
    var end = data.Length;
    for (var i = (int)count - 1; i >= 0; --i) {
      var entry = data.AsSpan(HeaderSize + i * EntrySize, EntrySize);
      var start = BinaryPrimitives.ReadUInt64LittleEndian(entry[8..]);
      if (start > (ulong)end || start < (ulong)(HeaderSize + (int)count * EntrySize))
        throw new InvalidDataException("The chunks of the document are not in order.");

      this._chunks.Add((Encoding.Latin1.GetString(entry[..4]), BinaryPrimitives.ReadUInt32LittleEndian(entry[4..]), (int)start, end));
      end = (int)start;
    }

    this._chunks.Reverse();
  }

  public int Width { get; }
  public int Height { get; }
  public double? Dpi { get; }

  /// <summary>Whether the finished picture has a channel of opacity. Otherwise the canvas is white.</summary>
  public bool HasOpacity { get; }

  /// <summary>The chunks of one kind, in their order.</summary>
  public IEnumerable<(uint Id, ReadOnlyMemory<byte> Data)> Read(string tag) {
    foreach (var chunk in this._chunks)
      if (chunk.Tag == tag)
        yield return (chunk.Id, this._data.AsMemory(chunk.Start..chunk.End));
  }

  /// <summary>Reads the size of the canvas from the beginning of a file.</summary>
  public static bool TryReadHeader(ReadOnlySpan<byte> data, out int width, out int height, out double? dpi) {
    (width, height, dpi) = (0, 0, null);
    if (data.Length < HeaderSize || !data.StartsWith(Signature))
      return false;

    var (columns, rows) = (BinaryPrimitives.ReadUInt32LittleEndian(data[20..]), BinaryPrimitives.ReadUInt32LittleEndian(data[24..]));
    if (columns == 0 || rows == 0 || (ulong)columns * rows > MaximumPixels)
      return false;

    (width, height) = ((int)columns, (int)rows);
    var resolution = BinaryPrimitives.ReadUInt32LittleEndian(data[28..]);
    dpi = resolution == 0 ? null : resolution / 65536.0 * _CentimetresPerInch;
    return true;
  }

  /// <summary>Puts a document together.</summary>
  public static byte[] Write(int width, int height, double dpi, bool hasOpacity, uint selected, IReadOnlyList<(string Tag, uint Id, byte[] Data)> chunks) {
    using var target = new MemoryStream();
    using var writer = new BinaryWriter(target);
    writer.Write(Signature);
    writer.Write(hasOpacity ? 0x2000 : 0x100);
    writer.Write(width);
    writer.Write(height);
    writer.Write((uint)Math.Round(dpi / _CentimetresPerInch * 65536));
    writer.Write(chunks.Count);
    writer.Write(selected);
    writer.Write(0L);
    writer.Write(0L);
    writer.Write(0xFF808080);
    writer.Write("norm"u8);
    var at = (long)HeaderSize + chunks.Count * EntrySize;
    foreach (var (tag, id, data) in chunks) {
      writer.Write(Encoding.Latin1.GetBytes(tag));
      writer.Write(id);
      writer.Write(at);
      at += data.Length;
    }

    foreach (var chunk in chunks)
      writer.Write(chunk.Data);
    return target.ToArray();
  }

  /// <summary>Adds zeros up to a multiple of four bytes.</summary>
  public static void Align(Stream target) {
    while (target.Length % 4 != 0)
      target.WriteByte(0);
  }
}
