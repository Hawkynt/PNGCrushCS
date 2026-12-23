using System;
using System.Buffers.Binary;

namespace FileFormat.Gtf;

/// <summary>Assembles GTF file bytes from a <see cref="GtfFile"/>.</summary>
/// <remarks>
/// Header, one 36-byte attribute record per texture, then each texture's bytes starting on a
/// 128-byte boundary, the alignment GtfDdsSharp keeps. The header's size word is the byte count
/// from the first texture to the end of the padded file, as GtfDdsSharp writes it.
/// </remarks>
public static class GtfWriter {

  internal const int Alignment = 128;

  public static byte[] ToBytes(GtfFile file) {
    var textures = file.Textures ?? throw new ArgumentException("A GTF file needs at least one texture.", nameof(file));
    if (textures.Count is 0 or > GtfReader.MaxTextures)
      throw new ArgumentException($"A GTF file holds 1 to {GtfReader.MaxTextures} textures, not {textures.Count}.", nameof(file));

    var offsets = new long[textures.Count];
    long at = _Align(GtfReader.HeaderSize + textures.Count * GtfReader.AttributeSize);
    var first = at;
    for (var i = 0; i < textures.Count; ++i) {
      offsets[i] = at;
      at = _Align(at + textures[i].Data.Length);
    }

    var result = new byte[checked((int)at)];
    var span = result.AsSpan();
    BinaryPrimitives.WriteUInt32BigEndian(span, file.Version == 0 ? GtfFile.DefaultVersion : file.Version);
    BinaryPrimitives.WriteUInt32BigEndian(span[4..], (uint)(at - first));
    BinaryPrimitives.WriteUInt32BigEndian(span[8..], (uint)textures.Count);

    for (var i = 0; i < textures.Count; ++i) {
      var texture = textures[i];
      if (texture.Width is <= 0 or > 4096 || texture.Height is <= 0 or > 4096)
        throw new ArgumentException($"GTF texture {i} is {texture.Width}×{texture.Height}; the RSX takes 1 to 4096 per side.", nameof(file));

      var record = span.Slice(GtfReader.HeaderSize + i * GtfReader.AttributeSize, GtfReader.AttributeSize);
      BinaryPrimitives.WriteUInt32BigEndian(record, texture.Id);
      BinaryPrimitives.WriteUInt32BigEndian(record[4..], (uint)offsets[i]);
      BinaryPrimitives.WriteUInt32BigEndian(record[8..], (uint)texture.Data.Length);
      record[12] = texture.Format;
      record[13] = (byte)Math.Clamp(texture.MipCount, 1, 13);
      record[14] = (byte)Math.Clamp(texture.Dimension, 1, 3);
      record[15] = (byte)(texture.Cubemap ? 1 : 0);
      BinaryPrimitives.WriteUInt32BigEndian(record[16..], texture.Remap);
      BinaryPrimitives.WriteUInt16BigEndian(record[20..], (ushort)texture.Width);
      BinaryPrimitives.WriteUInt16BigEndian(record[22..], (ushort)texture.Height);
      BinaryPrimitives.WriteUInt16BigEndian(record[24..], (ushort)Math.Max(1, texture.Depth));
      record[26] = texture.Location;
      BinaryPrimitives.WriteUInt32BigEndian(record[28..], texture.Pitch);
      BinaryPrimitives.WriteUInt32BigEndian(record[32..], texture.GcmOffset);

      texture.Data.CopyTo(span[(int)offsets[i]..]);
    }

    return result;
  }

  private static long _Align(long value) => (value + Alignment - 1) / Alignment * Alignment;
}
