using System;
using System.Buffers.Binary;

namespace FileFormat.Gnf;

/// <summary>Assembles GNF file bytes from a <see cref="GnfFile"/>.</summary>
/// <remarks>
/// The header is padded to 256 bytes as in the known files (16 fixed bytes, the descriptors, then
/// the kept user data and zeros). Each texture starts on a 256-byte boundary after it; the writer
/// stores that offset in the descriptor's base address and the size in its last word.
/// </remarks>
public static class GnfWriter {

  internal const int Alignment = 256;

  public static byte[] ToBytes(GnfFile file) {
    var textures = file.Textures ?? throw new ArgumentException("A GNF file needs at least one texture.", nameof(file));
    if (textures.Count is 0 or > 255)
      throw new ArgumentException($"A GNF file holds 1 to 255 textures, not {textures.Count}.", nameof(file));

    var user = file.UserData ?? [];
    var header = _Align(GnfReader.FixedHeaderSize + textures.Count * GnfReader.DescriptorSize + user.Length);
    var offsets = new long[textures.Count];
    long at = 0;
    for (var i = 0; i < textures.Count; ++i) {
      offsets[i] = at;
      at = _Align(at + textures[i].Data.Length);
    }

    var result = new byte[checked((int)(header + at))];
    var span = result.AsSpan();
    "GNF "u8.CopyTo(span);
    BinaryPrimitives.WriteUInt32LittleEndian(span[4..], (uint)(header - 8));
    span[8] = file.Version == 0 ? (byte)2 : file.Version;
    span[9] = (byte)textures.Count;
    span[10] = file.Alignment == 0 ? (byte)8 : file.Alignment;
    BinaryPrimitives.WriteUInt32LittleEndian(span[12..], (uint)result.Length);

    for (var i = 0; i < textures.Count; ++i) {
      var words = (uint[])textures[i].Descriptor.Clone();
      if (words.Length != 8)
        throw new ArgumentException($"GNF texture {i} has a descriptor of {words.Length} words, not 8.", nameof(file));

      words[0] = (uint)(offsets[i] >> 8);
      words[7] = (uint)textures[i].Data.Length;
      for (var w = 0; w < 8; ++w)
        BinaryPrimitives.WriteUInt32LittleEndian(span[(GnfReader.FixedHeaderSize + i * GnfReader.DescriptorSize + 4 * w)..], words[w]);

      textures[i].Data.CopyTo(span[(int)(header + offsets[i])..]);
    }

    user.CopyTo(span[(GnfReader.FixedHeaderSize + textures.Count * GnfReader.DescriptorSize)..]);
    return result;
  }

  private static int _Align(int value) => (value + Alignment - 1) / Alignment * Alignment;
  private static long _Align(long value) => (value + Alignment - 1) / Alignment * Alignment;
}
