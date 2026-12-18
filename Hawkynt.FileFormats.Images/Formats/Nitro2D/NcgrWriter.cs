using System;
using System.Buffers.Binary;

namespace FileFormat.Nitro2D;

/// <summary>Writes NCGR character graphics: one CHAR section, tile by tile or as a bitmap.</summary>
public static class NcgrWriter {

  public static byte[] ToBytes(NcgrFile file) {
    ArgumentNullException.ThrowIfNull(file);
    if (file.BitDepth is not (4 or 8))
      throw new ArgumentException($"Characters are 4- or 8-bit, not {file.BitDepth}-bit.", nameof(file));

    var tiles = file.Tiles ?? [];
    if (tiles.Length == 0 || tiles.Length % 64 != 0)
      throw new ArgumentException("The characters must be whole 8×8 tiles.", nameof(file));

    if (file.Bitmap && (long)file.TilesX * file.TilesY != tiles.Length / 64)
      throw new ArgumentException("A bitmap sheet must be exactly TilesX by TilesY tiles.", nameof(file));

    var limit = (1 << file.BitDepth) - 1;
    var size = tiles.Length * file.BitDepth / 8;
    var body = new byte[0x18 + size];
    BinaryPrimitives.WriteUInt16LittleEndian(body, file.StoredTilesY);
    BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(2), file.StoredTilesX);
    BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(4), file.BitDepth == 4 ? 3u : 4u);
    BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(8), file.MappingMode);
    BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(12), (file.Bitmap ? 1u : 0u) | (file.VramTransfer ? 0x100u : 0u));
    BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(16), (uint)size);
    BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(20), 0x18);

    var data = body.AsSpan(0x18);
    var width = file.TilesX * 8;
    for (var i = 0; i < tiles.Length; ++i) {
      if (tiles[i] > limit)
        throw new ArgumentException($"Index {tiles[i]} does not fit {file.BitDepth} bits.", nameof(file));

      var at = i;
      if (file.Bitmap) {
        var tile = i >> 6;
        var x = tile % file.TilesX * 8 + (i & 7);
        var y = tile / file.TilesX * 8 + (i >> 3 & 7);
        at = y * width + x;
      }

      if (file.BitDepth == 8)
        data[at] = tiles[i];
      else
        data[at >> 1] |= (byte)(tiles[i] << ((at & 1) << 2));
    }

    return NitroG2d.Build(NcgrFile.Magic, file.Version, [("CHAR", body)]);
  }
}
