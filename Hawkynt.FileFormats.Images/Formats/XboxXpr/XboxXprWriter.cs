using System;
using System.Buffers.Binary;
using System.IO;

namespace FileFormat.XboxXpr;

/// <summary>Writes XPR0 files: texture headers (each P8 followed by its palette), the end marker, padding of 0xAD to a 2048-byte boundary, then the data.</summary>
public static class XboxXprWriter {

  private const int _ALIGN = 2048;
  private const int _DATA_ALIGN = 128;

  public static byte[] ToBytes(XboxXprFile file) {
    var textures = file.Textures ?? throw new InvalidDataException("An XPR needs textures.");
    if (textures.Count == 0)
      throw new InvalidDataException("An XPR needs at least one texture.");

    var headers = 12 + 4;
    foreach (var t in textures)
      headers += 20 + (t.Palette != null ? 12 : 0);

    var headerSize = (headers + _ALIGN - 1) / _ALIGN * _ALIGN;
    var offsets = new int[textures.Count * 2];
    var cursor = 0;
    for (var i = 0; i < textures.Count; ++i) {
      offsets[2 * i] = cursor;
      cursor = _Align(cursor + textures[i].Data.Length);
      if (textures[i].Palette is { } palette) {
        offsets[2 * i + 1] = cursor;
        cursor = _Align(cursor + palette.Length);
      }
    }

    var result = new byte[headerSize + cursor];
    var span = result.AsSpan();
    span[..headerSize].Fill(0xAD);
    "XPR0"u8.CopyTo(span);
    BinaryPrimitives.WriteUInt32LittleEndian(span[4..], (uint)result.Length);
    BinaryPrimitives.WriteUInt32LittleEndian(span[8..], (uint)headerSize);
    var at = 12;
    for (var i = 0; i < textures.Count; ++i) {
      var texture = textures[i];
      BinaryPrimitives.WriteUInt32LittleEndian(span[at..], 0x00040001);
      BinaryPrimitives.WriteUInt32LittleEndian(span[(at + 4)..], (uint)offsets[2 * i]);
      BinaryPrimitives.WriteUInt32LittleEndian(span[(at + 8)..], 0);
      BinaryPrimitives.WriteUInt32LittleEndian(span[(at + 12)..], texture.Format);
      BinaryPrimitives.WriteUInt32LittleEndian(span[(at + 16)..], texture.Size);
      at += 20;
      texture.Data.CopyTo(span[(headerSize + offsets[2 * i])..]);
      if (texture.Palette is not { } palette)
        continue;

      var sizeCode = palette.Length switch { 1024 => 0u, 512 => 1u, 256 => 2u, 128 => 3u, _ => throw new InvalidDataException("An XPR palette holds 256, 128, 64 or 32 colours.") };
      BinaryPrimitives.WriteUInt32LittleEndian(span[at..], 0x00030001 | sizeCode << 30);
      BinaryPrimitives.WriteUInt32LittleEndian(span[(at + 4)..], (uint)offsets[2 * i + 1]);
      BinaryPrimitives.WriteUInt32LittleEndian(span[(at + 8)..], 0);
      at += 12;
      palette.CopyTo(span[(headerSize + offsets[2 * i + 1])..]);
    }

    BinaryPrimitives.WriteUInt32LittleEndian(span[at..], 0xFFFFFFFF);
    return result;
  }

  private static int _Align(int value) => (value + _DATA_ALIGN - 1) / _DATA_ALIGN * _DATA_ALIGN;
}
