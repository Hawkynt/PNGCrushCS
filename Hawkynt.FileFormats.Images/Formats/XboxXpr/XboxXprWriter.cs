using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace FileFormat.XboxXpr;

/// <summary>Writes XPR0 files (texture headers, each P8 followed by its palette, the end marker, padding of 0xAD to a 2048-byte boundary, then the data) and XPR2 files.</summary>
public static class XboxXprWriter {

  private const int _ALIGN = 2048;
  private const int _DATA_ALIGN = 128;

  public static byte[] ToBytes(XboxXprFile file) {
    if (file.Xbox360Textures is { Count: > 0 } xenos) {
      if (file.Textures is { Count: > 0 })
        throw new InvalidDataException("An XPR holds either XPR0 or XPR2 textures, not both.");

      return _ToXpr2(xenos);
    }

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

  private const int _PAGE = 4096;
  private const int _XENOS_HEADER = 52;

  /// <summary>
  /// XPR2: the magic, big-endian header size (from offset 12), data size and resource count, 16-byte
  /// entries (type, offset and size from offset 12, name offset), a 52-byte D3D texture header per
  /// texture (D3D type 3, reference count 1, then the fetch constant at +28), the names, zero padding
  /// so the data starts on a 4 KiB boundary, then each texture's data on its own 4 KiB page, whose
  /// number replaces the base address in the fetch constant.
  /// </summary>
  private static byte[] _ToXpr2(IReadOnlyList<XenosTexture> textures) {
    var names = new byte[textures.Count][];
    var used = 4 + textures.Count * (16 + _XENOS_HEADER);
    for (var i = 0; i < textures.Count; ++i) {
      names[i] = [.. Encoding.ASCII.GetBytes(textures[i].Name ?? ""), 0];
      used += names[i].Length;
    }

    var headerSize = (12 + used + _PAGE - 1) / _PAGE * _PAGE - 12;
    var pages = new int[textures.Count];
    long dataSize = 0;
    for (var i = 0; i < textures.Count; ++i) {
      if (textures[i].FetchConstant is not { Length: 6 })
        throw new InvalidDataException("An XPR2 texture needs a six-word fetch constant.");

      pages[i] = (int)(dataSize / _PAGE);
      dataSize = (dataSize + textures[i].Data.Length + _PAGE - 1) / _PAGE * _PAGE;
    }

    if (12L + headerSize + dataSize > int.MaxValue || pages[^1] >= 1 << 20)
      throw new InvalidDataException("XPR2 data exceeds the format's addressable size.");

    var result = new byte[12 + headerSize + dataSize];
    var span = result.AsSpan();
    "XPR2"u8.CopyTo(span);
    BinaryPrimitives.WriteUInt32BigEndian(span[4..], (uint)headerSize);
    BinaryPrimitives.WriteUInt32BigEndian(span[8..], (uint)dataSize);
    BinaryPrimitives.WriteUInt32BigEndian(span[12..], (uint)textures.Count);
    var header = span[12..];
    var d3d = 4 + textures.Count * 16;
    var name = d3d + textures.Count * _XENOS_HEADER;
    for (var i = 0; i < textures.Count; ++i) {
      var texture = textures[i];
      var entry = header[(4 + i * 16)..];
      "TX2D"u8.CopyTo(entry);
      BinaryPrimitives.WriteUInt32BigEndian(entry[4..], (uint)(d3d + i * _XENOS_HEADER));
      BinaryPrimitives.WriteUInt32BigEndian(entry[8..], _XENOS_HEADER);
      BinaryPrimitives.WriteUInt32BigEndian(entry[12..], (uint)name);
      names[i].CopyTo(header[name..]);
      name += names[i].Length;

      var head = header[(d3d + i * _XENOS_HEADER)..];
      BinaryPrimitives.WriteUInt32BigEndian(head, 3);
      BinaryPrimitives.WriteUInt32BigEndian(head[4..], 1);
      for (var w = 0; w < 6; ++w) {
        var word = texture.FetchConstant[w];
        if (w == 1)
          word = word & 0xFFF | (uint)pages[i] << 12;

        BinaryPrimitives.WriteUInt32BigEndian(head[(28 + 4 * w)..], word);
      }

      texture.Data.CopyTo(span[(12 + headerSize + pages[i] * _PAGE)..]);
    }

    return result;
  }

  private static int _Align(int value) => (value + _DATA_ALIGN - 1) / _DATA_ALIGN * _DATA_ALIGN;
}
