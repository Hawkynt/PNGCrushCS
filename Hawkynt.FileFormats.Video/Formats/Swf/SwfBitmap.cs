using System;
using System.Buffers.Binary;
using System.IO;
using Hawkynt.FileFormats.Video;

namespace FileFormat.Swf;

/// <summary>JPEG tag framing and the minimal bitmap-filled shape used for a JPEG movie.</summary>
internal static class SwfBitmap {

  internal static (ReadOnlyMemory<byte> Image, ReadOnlyMemory<byte> Alpha) Split(int code, ReadOnlyMemory<byte> data) {
    var start = code == 35 ? 6 : 2;
    if (data.Length < start)
      throw new InvalidDataException("Incomplete SWF JPEG tag.");
    var size = code == 35 ? BinaryPrimitives.ReadUInt32LittleEndian(data.Span[2..]) : (uint)(data.Length - start);
    if (size > data.Length - start)
      throw new InvalidDataException("SWF JPEG image length exceeds its tag.");
    var image = data.Slice(start, (int)size);
    if (image.Span.StartsWith(new byte[] { 0xFF, 0xD9, 0xFF, 0xD8 })
        || image.Span.StartsWith(new byte[] { 0xFF, 0xD8, 0xFF, 0xD9 }))
      image = image[4..];
    if (!image.Span.StartsWith(new byte[] { 0xFF, 0xD8 }))
      throw new NotSupportedException("SWF JPEG tag contains PNG, GIF or another non-JPEG bitmap.");
    return (image, data.Slice(start + (int)size));
  }

  internal static (int Width, int Height) Dimensions(ReadOnlySpan<byte> jpeg) {
    // SOF marker segment, before entropy-coded scan data.
    var at = 2;
    while (at < jpeg.Length && jpeg[at++] == 0xFF) {
      while (at < jpeg.Length && jpeg[at] == 0xFF)
        ++at;
      if (at >= jpeg.Length)
        break;
      var marker = jpeg[at++];
      if (marker is 0xD9 or 0xDA)
        break;
      if (marker is 1 or >= 0xD0 and <= 0xD8)
        continue;
      if (at > jpeg.Length - 2)
        break;
      var length = BinaryPrimitives.ReadUInt16BigEndian(jpeg[at..]);
      if (length < 2 || length > jpeg.Length - at)
        break;
      if (marker is >= 0xC0 and <= 0xCF and not (0xC4 or 0xC8 or 0xCC) && length >= 8)
        return (BinaryPrimitives.ReadUInt16BigEndian(jpeg[(at + 5)..]),
          BinaryPrimitives.ReadUInt16BigEndian(jpeg[(at + 3)..]));
      at += length;
    }
    return (0, 0);
  }

  internal static byte[] Shape(ushort id, ushort bitmap, int width, int height)
    => ContainerWriterTools.Build(stream => {
      ContainerWriterTools.WriteUInt16LittleEndian(stream, id);
      Rect(stream, width, height);
      stream.WriteByte(1); // FillStyleCount
      stream.WriteByte(0x41); // Clipped bitmap fill
      ContainerWriterTools.WriteUInt16LittleEndian(stream, bitmap);
      stream.WriteByte(0); // Identity matrix, placement scales pixels to twips.
      stream.WriteByte(0); // No line styles
      var bits = new Bits();
      bits.Write(1, 4);
      bits.Write(0, 4);
      bits.Write(0, 1); // Style change
      bits.Write(3, 5); // MoveTo and FillStyle0
      bits.Write(1, 5);
      bits.Write(0, 2);
      bits.Write(1, 1);
      _Edge(bits, width, false);
      _Edge(bits, height, true);
      _Edge(bits, -width, false);
      _Edge(bits, -height, true);
      bits.Write(0, 6); // EndShapeRecord
      stream.Write(bits.Finish());
    });

  internal static byte[] Placement(ushort depth, ushort shape)
    => ContainerWriterTools.Build(stream => {
      stream.WriteByte(0x06); // HasCharacter and HasMatrix
      ContainerWriterTools.WriteUInt16LittleEndian(stream, depth);
      ContainerWriterTools.WriteUInt16LittleEndian(stream, shape);
      var bits = new Bits();
      const int scale = 20 << 16;
      var width = _SignedBits(scale);
      bits.Write(1, 1);
      bits.Write(width, 5);
      bits.Write(scale, width);
      bits.Write(scale, width);
      bits.Write(0, 1); // No rotation
      bits.Write(0, 5); // Zero translation bits
      stream.Write(bits.Finish());
    });

  internal static void Rect(Stream stream, int width, int height) {
    var bits = new Bits();
    var count = _SignedBits(Math.Max(width, height));
    bits.Write(count, 5);
    bits.Write(0, count);
    bits.Write(width, count);
    bits.Write(0, count);
    bits.Write(height, count);
    stream.Write(bits.Finish());
  }

  private static void _Edge(Bits bits, int delta, bool vertical) {
    var count = Math.Max(2, _SignedBits(delta));
    bits.Write(3, 2); // Edge and straight
    bits.Write(count - 2, 4);
    bits.Write(0, 1); // Axis-aligned
    bits.Write(vertical ? 1 : 0, 1);
    bits.Write(delta, count);
  }

  private static int _SignedBits(int value) {
    var bits = 1;
    while (value < -(1L << (bits - 1)) || value >= (1L << (bits - 1)))
      ++bits;
    return bits;
  }

  private sealed class Bits {
    private readonly MemoryStream _bytes = new();
    private int _value;
    private int _count;

    internal void Write(int value, int count) {
      for (var bit = count - 1; bit >= 0; --bit) {
        this._value = this._value << 1 | (value >> bit & 1);
        if (++this._count != 8)
          continue;
        this._bytes.WriteByte((byte)this._value);
        this._count = 0;
        this._value = 0;
      }
    }

    internal byte[] Finish() {
      if (this._count != 0)
        this._bytes.WriteByte((byte)(this._value << (8 - this._count)));
      return this._bytes.ToArray();
    }
  }
}
