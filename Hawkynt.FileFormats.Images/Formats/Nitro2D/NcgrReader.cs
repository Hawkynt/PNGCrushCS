using System;
using System.Buffers.Binary;
using System.IO;

namespace FileFormat.Nitro2D;

/// <summary>Reads NCGR character graphics, LZ-compressed ones included.</summary>
public static class NcgrReader {

  private const int _CHAR_HEADER = 0x18;
  private const int _MAX_SIDE = 0xFFFF;

  /// <summary>Reads the file and the <c>.nclr</c> palette of the same name beside it, when there is one.</summary>
  public static NcgrFile FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    var result = FromSpan(File.ReadAllBytes(file.FullName));
    return NitroG2d.ReadSibling(file, ".nclr") is { } palette ? result with { Palette = _TryPalette(palette) } : result;
  }

  internal static NclrFile? _TryPalette(byte[] data) {
    try {
      return NclrReader.FromSpan(data);
    } catch (InvalidDataException) {
      return null;
    }
  }

  public static NcgrFile FromSpan(ReadOnlySpan<byte> data) {
    var file = NitroG2d.Open(data, NcgrFile.Magic);
    var (start, length) = NitroG2d.RequireSection(file, "CHAR", _CHAR_HEADER);
    var body = file.AsSpan(start, length);

    var storedY = BinaryPrimitives.ReadUInt16LittleEndian(body);
    var storedX = BinaryPrimitives.ReadUInt16LittleEndian(body[2..]);
    var format = BinaryPrimitives.ReadUInt32LittleEndian(body[4..]);
    var depth = format switch {
      3 => 4,
      4 => 8,
      _ => throw new InvalidDataException($"Character format {format} is neither 3 (4-bit) nor 4 (8-bit)."),
    };

    var mapping = BinaryPrimitives.ReadUInt32LittleEndian(body[8..]);
    var characterFormat = BinaryPrimitives.ReadUInt32LittleEndian(body[12..]);
    long size = BinaryPrimitives.ReadUInt32LittleEndian(body[16..]);
    long offset = BinaryPrimitives.ReadUInt32LittleEndian(body[20..]);
    if (offset < _CHAR_HEADER || offset > length)
      throw new InvalidDataException($"The characters start at {offset}, outside the CHAR section.");

    if (size > length - offset)
      throw new InvalidDataException($"The CHAR section holds {length - offset} bytes of characters, not the {size} it claims.");

    var tileBytes = depth * 8;
    var present = (int)(size / tileBytes);
    if (present == 0)
      throw new InvalidDataException("The file holds no whole character.");

    // As NitroPaint: the stored sheet size counts only under 2D mapping and when it covers the characters exactly.
    int tilesX = storedX, tilesY = storedY;
    if (mapping != NcgrFile.Mapping2D || (long)storedX * storedY != present || storedX is 0 or _MAX_SIDE) {
      tilesX = NitroPixels.GuessTilesX(present);
      tilesY = present / tilesX;
    }

    var bitmap = (characterFormat & 0xFF) == 1;
    var source = body.Slice((int)offset, present * tileBytes);
    var tiles = new byte[present * 64];
    if (bitmap)
      _ReadBitmap(source, depth, tilesX, tilesY, tiles);
    else
      for (var i = 0; i < tiles.Length; ++i)
        tiles[i] = depth == 8 ? source[i] : (byte)(source[i >> 1] >> ((i & 1) << 2) & 0xF);

    return new() {
      Version = BinaryPrimitives.ReadUInt16LittleEndian(file.AsSpan(6)),
      BitDepth = depth,
      TilesX = tilesX,
      TilesY = tilesY,
      StoredTilesX = storedX,
      StoredTilesY = storedY,
      MappingMode = mapping,
      Bitmap = bitmap,
      VramTransfer = (characterFormat >> 8 & 1) != 0,
      Tiles = tiles,
    };
  }

  // A bitmap is one picture tilesX * 8 pixels wide, row by row; it is cut into tiles here so the rest sees tiles only.
  private static void _ReadBitmap(ReadOnlySpan<byte> source, int depth, int tilesX, int tilesY, byte[] tiles) {
    var width = tilesX * 8;
    for (var y = 0; y < tilesY * 8; ++y)
    for (var x = 0; x < width; ++x) {
      var pixel = y * width + x;
      var value = depth == 8 ? source[pixel] : (byte)(source[pixel >> 1] >> ((pixel & 1) << 2) & 0xF);
      tiles[((y / 8 * tilesX + x / 8) << 6) + (y & 7) * 8 + (x & 7)] = value;
    }
  }
}
