using System;
using System.Buffers.Binary;
using System.Text;
using FileFormat.Core.BlockDecoders;

namespace FileFormat.Tex0;

/// <summary>Reads and writes the PLT0 subfile that holds the palette of an indexed TEX0 texture.</summary>
/// <remarks>
/// <c>PLT0</c>, the subfile length, version 1 or 3, the BRRES offset, the data offset, the name
/// offset, the palette format (word 0x18), the entry count (half-word 0x1C); the entries follow at
/// the data offset, two big-endian bytes each.
/// </remarks>
public static class Plt0 {

  /// <summary>Size of the header as written; the entries follow.</summary>
  public const int HeaderSize = 0x40;

  /// <summary>Reads a PLT0 subfile.</summary>
  public static bool TryRead(ReadOnlySpan<byte> data, out GxPaletteFormat format, out byte[] palette, out string? name) {
    format = default;
    palette = [];
    name = null;
    if (data.Length < 0x20 || !data.StartsWith("PLT0"u8) || BinaryPrimitives.ReadUInt32BigEndian(data[8..]) is not (1 or 3))
      return false;

    var dataOffset = BinaryPrimitives.ReadUInt32BigEndian(data[0x10..]);
    var raw = BinaryPrimitives.ReadUInt32BigEndian(data[0x18..]);
    var count = BinaryPrimitives.ReadUInt16BigEndian(data[0x1C..]);
    if (raw > 0xFF || !GxTextureCodec.IsKnown((GxPaletteFormat)raw) || dataOffset < 0x20 || dataOffset > data.Length || count * 2L > data.Length - dataOffset)
      return false;

    format = (GxPaletteFormat)raw;
    palette = data.Slice((int)dataOffset, count * 2).ToArray();
    name = Tex0Reader.ReadName(data, BinaryPrimitives.ReadUInt32BigEndian(data[0x14..]));
    return true;
  }

  /// <summary>Writes a version 3 PLT0 subfile with its name after the entries.</summary>
  public static byte[] ToBytes(GxPaletteFormat format, ReadOnlySpan<byte> palette, string name) {
    ArgumentNullException.ThrowIfNull(name);
    if (!GxTextureCodec.IsKnown(format))
      throw new ArgumentException($"GX palette format 0x{(byte)format:X2} is not known.", nameof(format));

    if (palette.Length % 2 != 0 || palette.Length / 2 > 0xFFFF)
      throw new ArgumentException($"A palette of {palette.Length} bytes is not a whole number of at most 65535 two-byte entries.", nameof(palette));

    var size = HeaderSize + palette.Length;
    var result = new byte[size + Tex0Writer.NameRecordSize(name)];
    var span = result.AsSpan();
    "PLT0"u8.CopyTo(span);
    BinaryPrimitives.WriteUInt32BigEndian(span[4..], (uint)size);
    BinaryPrimitives.WriteUInt32BigEndian(span[8..], 3);
    BinaryPrimitives.WriteUInt32BigEndian(span[0x10..], HeaderSize);
    BinaryPrimitives.WriteUInt32BigEndian(span[0x14..], (uint)size + 4);
    BinaryPrimitives.WriteUInt32BigEndian(span[0x18..], (uint)format);
    BinaryPrimitives.WriteUInt16BigEndian(span[0x1C..], (ushort)(palette.Length / 2));
    palette.CopyTo(span[HeaderSize..]);
    Tex0Writer.WriteNameRecord(span[size..], name);
    return result;
  }
}
