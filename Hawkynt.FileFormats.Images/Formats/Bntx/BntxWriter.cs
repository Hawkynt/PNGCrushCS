using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Text;

namespace FileFormat.Bntx;

/// <summary>
/// Assembles a BNTX file in the layout Switch Toolbox writes: headers, memory pool, texture
/// pointers, string pool with the name dictionary, one BRTI block per texture with its mipmap
/// table, the BRTD data block aligned to the file alignment, and the relocation table.
/// </summary>
public static class BntxWriter {

  private const int _NX_HEADER = 0x20;
  private const int _MEMORY_POOL = 0x58;
  private const int _MEMORY_POOL_SIZE = 0x140;
  private const int _POINTER_TABLE = _MEMORY_POOL + _MEMORY_POOL_SIZE;

  private static int _Align(int value, int alignment) => (value + alignment - 1) / alignment * alignment;

  public static byte[] ToBytes(BntxFile file) {
    ArgumentNullException.ThrowIfNull(file);
    var textures = file.Textures ?? [];
    if (textures.Count == 0)
      throw new ArgumentException("A BNTX file holds at least one texture.", nameof(file));

    if (file.AlignmentShift > 20)
      throw new ArgumentException($"An alignment of 2^{file.AlignmentShift} bytes is not written.", nameof(file));

    var names = new HashSet<string>(StringComparer.Ordinal);
    foreach (var texture in textures) {
      if (texture == null || texture.Width <= 0 || texture.Height <= 0 || texture.MipOffsets is not { Length: > 0 and <= 0xFFFF } || texture.Data == null)
        throw new ArgumentException("Every texture needs a size, image data and at least one level.", nameof(file));

      if (!names.Add(texture.Name ?? string.Empty))
        throw new ArgumentException($"Two textures are named '{texture.Name}'; the dictionary needs distinct names.", nameof(file));

      foreach (var offset in texture.MipOffsets)
        if (offset < 0 || offset > texture.Data.Length)
          throw new ArgumentException($"A level of texture '{texture.Name}' starts outside its image data.", nameof(file));
    }

    // String pool: the empty string, the texture names, the file name.
    var strings = new List<string> { string.Empty };
    foreach (var texture in textures)
      strings.Add(texture.Name ?? string.Empty);

    var fileName = file.Name ?? string.Empty;
    if (!strings.Contains(fileName))
      strings.Add(fileName);

    var stringPool = _Align(_POINTER_TABLE + textures.Count * 8, 4);
    var stringAt = new Dictionary<string, int>(StringComparer.Ordinal);
    var at = stringPool + 0x14;
    foreach (var s in strings) {
      stringAt[s] = at;
      at = _Align(at + 2 + Encoding.UTF8.GetByteCount(s) + 1, 2);
    }

    var dictionary = _Align(at, 8);
    var keys = new List<string>();
    foreach (var texture in textures)
      keys.Add(texture.Name ?? string.Empty);

    var nodes = BntxDictionary.Build(keys);
    var blocks = new List<int> { stringPool };
    var infoAt = new int[textures.Count];
    at = dictionary + 8 + nodes.Length * 16;
    for (var i = 0; i < textures.Count; ++i) {
      at = _Align(at, 8);
      infoAt[i] = at;
      blocks.Add(at);
      at += BntxReader.TextureInfoSize + textures[i].MipOffsets.Length * 8;
    }

    var section1End = _Align(at, 8);
    var alignment = 1 << file.AlignmentShift;
    var dataStart = _Align(section1End + 0x10, alignment);
    var brtd = dataStart - 0x10;
    blocks.Add(brtd);
    var dataAt = new int[textures.Count];
    at = dataStart;
    for (var i = 0; i < textures.Count; ++i) {
      at = _Align(at, (int)Math.Clamp(textures[i].Alignment, 1u, (uint)alignment));
      dataAt[i] = at;
      at = checked(at + textures[i].Data.Length);
    }

    var relocationTable = _Align(at, alignment);

    // Pointers: where each lives and what it points at, the second section holding the data pointers.
    var pointers = new List<(int At, int Target, int Section)> {
      (_NX_HEADER + 0x08, _POINTER_TABLE, 0),
      (_NX_HEADER + 0x10, brtd, 1),
      (_NX_HEADER + 0x18, dictionary, 0),
      (_NX_HEADER + 0x20, _MEMORY_POOL, 0),
    };
    for (var i = 0; i < textures.Count; ++i)
      pointers.Add((_POINTER_TABLE + i * 8, infoAt[i], 0));

    for (var i = 0; i < nodes.Length; ++i)
      pointers.Add((dictionary + 8 + i * 16 + 8, stringAt[nodes[i].Key], 0));

    for (var i = 0; i < textures.Count; ++i) {
      var info = infoAt[i];
      pointers.Add((info + 0x60, stringAt[textures[i].Name ?? string.Empty], 0));
      pointers.Add((info + 0x68, _NX_HEADER, 0));
      pointers.Add((info + 0x70, info + BntxReader.TextureInfoSize, 0));
      pointers.Add((info + 0x80, info + 0xA0, 0));
      pointers.Add((info + 0x88, info + 0x1A0, 0));
      for (var level = 0; level < textures[i].MipOffsets.Length; ++level)
        pointers.Add((info + BntxReader.TextureInfoSize + level * 8, dataAt[i] + (int)textures[i].MipOffsets[level], 1));
    }

    var entries = new List<(int At, int Count)>[2];
    for (var s = 0; s < 2; ++s) {
      entries[s] = [];
      var positions = new List<int>();
      foreach (var p in pointers)
        if (p.Section == s)
          positions.Add(p.At);

      positions.Sort();
      foreach (var position in positions)
        if (entries[s].Count > 0 && entries[s][^1] is var last && last.At + last.Count * 8 == position && last.Count < 0xFF)
          entries[s][^1] = (last.At, last.Count + 1);
        else
          entries[s].Add((position, 1));
    }

    var fileSize = relocationTable + 0x10 + 2 * 0x18 + (entries[0].Count + entries[1].Count) * 8;
    var result = new byte[fileSize];
    var span = result.AsSpan();

    // File header.
    "BNTX\0\0\0\0"u8.CopyTo(span);
    span[0x08] = file.VersionMicro;
    span[0x09] = file.VersionMinor;
    BinaryPrimitives.WriteUInt16LittleEndian(span[0x0A..], file.VersionMajor);
    span[0x0C] = 0xFF;
    span[0x0D] = 0xFE;
    span[0x0E] = file.AlignmentShift;
    span[0x0F] = 0x40;
    BinaryPrimitives.WriteUInt32LittleEndian(span[0x10..], (uint)stringAt[fileName] + 2);
    BinaryPrimitives.WriteUInt16LittleEndian(span[0x16..], (ushort)stringPool);
    BinaryPrimitives.WriteUInt32LittleEndian(span[0x18..], (uint)relocationTable);
    BinaryPrimitives.WriteUInt32LittleEndian(span[0x1C..], (uint)fileSize);

    // Container header.
    Encoding.ASCII.GetBytes((file.Platform ?? "NX  ").PadRight(4).AsSpan(0, 4), span[_NX_HEADER..]);
    BinaryPrimitives.WriteUInt32LittleEndian(span[(_NX_HEADER + 4)..], (uint)textures.Count);
    foreach (var p in pointers)
      BinaryPrimitives.WriteUInt64LittleEndian(span[p.At..], (ulong)p.Target);

    // String pool and dictionary.
    "_STR"u8.CopyTo(span[stringPool..]);
    BinaryPrimitives.WriteUInt32LittleEndian(span[(stringPool + 0x10)..], (uint)(strings.Count - 1));
    foreach (var s in strings) {
      var length = Encoding.UTF8.GetBytes(s, span[(stringAt[s] + 2)..]);
      BinaryPrimitives.WriteUInt16LittleEndian(span[stringAt[s]..], (ushort)length);
    }

    "_DIC"u8.CopyTo(span[dictionary..]);
    BinaryPrimitives.WriteUInt32LittleEndian(span[(dictionary + 4)..], (uint)(nodes.Length - 1));
    for (var i = 0; i < nodes.Length; ++i) {
      var node = span[(dictionary + 8 + i * 16)..];
      BinaryPrimitives.WriteInt32LittleEndian(node, nodes[i].Bit);
      BinaryPrimitives.WriteUInt16LittleEndian(node[4..], nodes[i].Left);
      BinaryPrimitives.WriteUInt16LittleEndian(node[6..], nodes[i].Right);
    }

    // Texture blocks and data.
    for (var i = 0; i < textures.Count; ++i) {
      var t = textures[i];
      var info = span[infoAt[i]..];
      "BRTI"u8.CopyTo(info);
      info[0x10] = t.Flags;
      info[0x11] = t.StorageDimension;
      BinaryPrimitives.WriteUInt16LittleEndian(info[0x12..], t.TileMode);
      BinaryPrimitives.WriteUInt16LittleEndian(info[0x14..], t.Swizzle);
      BinaryPrimitives.WriteUInt16LittleEndian(info[0x16..], (ushort)t.MipOffsets.Length);
      BinaryPrimitives.WriteUInt16LittleEndian(info[0x18..], t.SampleCount);
      BinaryPrimitives.WriteUInt32LittleEndian(info[0x1C..], t.Format);
      BinaryPrimitives.WriteUInt32LittleEndian(info[0x20..], t.UsageFlags);
      BinaryPrimitives.WriteUInt32LittleEndian(info[0x24..], (uint)t.Width);
      BinaryPrimitives.WriteUInt32LittleEndian(info[0x28..], (uint)t.Height);
      BinaryPrimitives.WriteUInt32LittleEndian(info[0x2C..], (uint)Math.Max(1, t.Depth));
      BinaryPrimitives.WriteUInt32LittleEndian(info[0x30..], (uint)Math.Max(1, t.ArrayLength));
      BinaryPrimitives.WriteUInt64LittleEndian(info[0x34..], t.PackagedLayout);
      (t.Reserved ?? []).AsSpan(0, Math.Min(20, (t.Reserved ?? []).Length)).CopyTo(info[0x3C..]);
      BinaryPrimitives.WriteUInt32LittleEndian(info[0x50..], (uint)t.Data.Length);
      BinaryPrimitives.WriteUInt32LittleEndian(info[0x54..], t.Alignment);
      (t.ChannelMapping ?? [2, 3, 4, 5]).AsSpan(0, 4).CopyTo(info[0x58..]);
      info[0x5C] = t.ImageDimension;
      t.Data.CopyTo(span[dataAt[i]..]);
    }

    // Block headers: the offset of the next block and the size, the last block reaching the relocation table.
    "BRTD"u8.CopyTo(span[brtd..]);
    for (var b = 0; b < blocks.Count; ++b) {
      var next = b + 1 < blocks.Count ? blocks[b + 1] - blocks[b] : 0;
      var size = b + 1 < blocks.Count ? next : relocationTable - blocks[b];
      BinaryPrimitives.WriteUInt32LittleEndian(span[(blocks[b] + 4)..], (uint)next);
      BinaryPrimitives.WriteUInt32LittleEndian(span[(blocks[b] + 8)..], (uint)size);
    }

    // Relocation table.
    var rlt = span[relocationTable..];
    "_RLT"u8.CopyTo(rlt);
    BinaryPrimitives.WriteUInt32LittleEndian(rlt[4..], (uint)relocationTable);
    BinaryPrimitives.WriteUInt32LittleEndian(rlt[8..], 2);
    (int Start, int End)[] ranges = [(0, section1End), (brtd, relocationTable)];
    var entryAt = 0x10 + 2 * 0x18;
    var first = 0;
    for (var s = 0; s < 2; ++s) {
      var section = rlt[(0x10 + s * 0x18)..];
      BinaryPrimitives.WriteUInt32LittleEndian(section[8..], (uint)ranges[s].Start);
      BinaryPrimitives.WriteUInt32LittleEndian(section[12..], (uint)(ranges[s].End - ranges[s].Start));
      BinaryPrimitives.WriteUInt32LittleEndian(section[16..], (uint)first);
      BinaryPrimitives.WriteUInt32LittleEndian(section[20..], (uint)entries[s].Count);
      foreach (var (position, count) in entries[s]) {
        BinaryPrimitives.WriteUInt32LittleEndian(rlt[entryAt..], (uint)position);
        BinaryPrimitives.WriteUInt16LittleEndian(rlt[(entryAt + 4)..], 1);
        rlt[entryAt + 6] = (byte)count;
        entryAt += 8;
      }

      first += entries[s].Count;
    }

    return result;
  }
}
