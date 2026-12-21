using System;
using System.Buffers.Binary;
using System.IO;
using System.Text;

namespace FileFormat.QuakeMip;

/// <summary>A Quake / Half-Life <c>miptex_t</c> lump: the one layout shared by loose .mip files, WAD2 and WAD3.</summary>
/// <remarks>
/// A 40-byte header (name of 16 bytes, width, height, four offsets from the start of the lump) and
/// four levels of one palette index a pixel, each half the size of the one before. Half-Life follows
/// the fourth level with a 16-bit colour count and that many RGB triplets. Every size is checked
/// against the lump before anything is allocated.
/// </remarks>
/// <param name="Name">The texture name, up to 15 characters.</param>
/// <param name="Width">Width of the first level.</param>
/// <param name="Height">Height of the first level.</param>
/// <param name="Levels">The four levels, largest first.</param>
/// <param name="Palette">Half-Life's RGB triplets, or <c>null</c> when the lump carries none.</param>
internal readonly record struct MipTexLump(string Name, int Width, int Height, byte[][] Levels, byte[]? Palette) {

  /// <summary>Size of the header.</summary>
  internal const int HeaderSize = 40;

  /// <summary>Levels every lump holds.</summary>
  internal const int LevelCount = 4;

  /// <summary>Length of the name field.</summary>
  internal const int NameLength = 16;

  /// <summary>The largest side accepted; the engines stop far below it.</summary>
  internal const int MaxSide = 0x4000;

  /// <summary>Pixels in level <paramref name="level"/> of a texture of the given size.</summary>
  internal static int LevelSize(int width, int height, int level) => (width >> level) * (height >> level);

  /// <summary>Where the levels end, when they are stored back to back after the header.</summary>
  internal static int LevelsEnd(int width, int height) {
    var end = HeaderSize;
    for (var level = 0; level < LevelCount; ++level)
      end += LevelSize(width, height, level);

    return end;
  }

  /// <summary>Bytes a lump of this size takes as written: header, four levels and, for Half-Life, a 256-colour palette.</summary>
  internal static int SizeOf(int width, int height, bool withPalette) => LevelsEnd(width, height) + (withPalette ? 2 + 256 * 3 : 0);

  /// <summary>Reads a lump, optionally with its trailing Half-Life palette.</summary>
  /// <param name="lump">The lump, from its first byte; anything after its end is ignored.</param>
  /// <param name="withPalette">Whether a colour count and palette follow the fourth level.</param>
  internal static MipTexLump Read(ReadOnlySpan<byte> lump, bool withPalette) {
    if (lump.Length < HeaderSize)
      throw new InvalidDataException($"A miptex lump needs its {HeaderSize}-byte header; this one is {lump.Length} bytes.");

    var width = BinaryPrimitives.ReadUInt32LittleEndian(lump[16..]);
    var height = BinaryPrimitives.ReadUInt32LittleEndian(lump[20..]);
    if (width is 0 or > MaxSide || height is 0 or > MaxSide)
      throw new InvalidDataException($"A miptex of {width}x{height} is no size.");

    Span<uint> offsets = stackalloc uint[LevelCount];
    for (var level = 0; level < LevelCount; ++level)
      offsets[level] = BinaryPrimitives.ReadUInt32LittleEndian(lump[(24 + level * 4)..]);

    // A BSP lump whose offsets are all nought names a texture kept in a WAD and holds no pixels.
    if (offsets[0] == 0 && offsets[1] == 0 && offsets[2] == 0 && offsets[3] == 0)
      throw new InvalidDataException("This miptex holds no pixels: its offsets are nought, so the texture lives in an external WAD.");

    var w = (int)width;
    var h = (int)height;
    for (var level = 0; level < LevelCount; ++level) {
      var size = LevelSize(w, h, level);
      if (offsets[level] < HeaderSize || offsets[level] > lump.Length || size > lump.Length - offsets[level])
        throw new InvalidDataException($"Miptex level {level} needs {size} bytes from {offsets[level]}; the lump is {lump.Length}.");
    }

    byte[]? palette = null;
    if (withPalette) {
      // The count follows the fourth level; it is never inferred from the lump size, which editors pad.
      var countAt = (long)offsets[3] + LevelSize(w, h, 3);
      if (countAt + 2 > lump.Length)
        throw new InvalidDataException("A Half-Life miptex ends before its palette.");

      var count = BinaryPrimitives.ReadUInt16LittleEndian(lump[(int)countAt..]);
      if (count > 256 || countAt + 2 + count * 3L > lump.Length)
        throw new InvalidDataException($"A Half-Life miptex states {count} colours, which its {lump.Length} bytes cannot hold.");

      palette = lump.Slice((int)countAt + 2, count * 3).ToArray();
    }

    var levels = new byte[LevelCount][];
    for (var level = 0; level < LevelCount; ++level)
      levels[level] = lump.Slice((int)offsets[level], LevelSize(w, h, level)).ToArray();

    var nameField = lump[..NameLength];
    var nul = nameField.IndexOf((byte)0);
    return new(Encoding.ASCII.GetString(nul < 0 ? nameField : nameField[..nul]), w, h, levels, palette);
  }

  /// <summary>Whether a valid count and palette follow the fourth level, as in a Half-Life lump.</summary>
  /// <remarks>Call only on a lump <see cref="Read"/> accepts without a palette.</remarks>
  internal static bool HasPalette(ReadOnlySpan<byte> lump) {
    var width = (int)BinaryPrimitives.ReadUInt32LittleEndian(lump[16..]);
    var height = (int)BinaryPrimitives.ReadUInt32LittleEndian(lump[20..]);
    var countAt = (long)BinaryPrimitives.ReadUInt32LittleEndian(lump[36..]) + LevelSize(width, height, 3);
    if (countAt + 2 > lump.Length)
      return false;

    var count = BinaryPrimitives.ReadUInt16LittleEndian(lump[(int)countAt..]);
    return count is > 0 and <= 256 && countAt + 2 + count * 3L <= lump.Length;
  }

  /// <summary>Writes a lump of <see cref="SizeOf"/> bytes: levels back to back after the header, then the palette if asked for.</summary>
  /// <param name="target">At least <see cref="SizeOf"/> bytes, zeroed.</param>
  /// <param name="name">The name; cut to 15 characters to keep its terminator.</param>
  /// <param name="width">Width of the first level.</param>
  /// <param name="height">Height of the first level.</param>
  /// <param name="level0">The first level.</param>
  /// <param name="mipMaps">Levels one to three, or <c>null</c> to leave them zeroed.</param>
  /// <param name="palette">RGB triplets, written as 256 colours, when <paramref name="withPalette"/>.</param>
  /// <param name="withPalette">Whether to write Half-Life's colour count and palette.</param>
  internal static void Write(Span<byte> target, string? name, int width, int height, ReadOnlySpan<byte> level0, byte[][]? mipMaps, ReadOnlySpan<byte> palette, bool withPalette) {
    var nameBytes = Encoding.ASCII.GetBytes(name ?? "");
    nameBytes.AsSpan(0, Math.Min(nameBytes.Length, NameLength - 1)).CopyTo(target);
    BinaryPrimitives.WriteUInt32LittleEndian(target[16..], (uint)width);
    BinaryPrimitives.WriteUInt32LittleEndian(target[20..], (uint)height);

    var at = HeaderSize;
    for (var level = 0; level < LevelCount; ++level) {
      BinaryPrimitives.WriteUInt32LittleEndian(target[(24 + level * 4)..], (uint)at);
      var size = LevelSize(width, height, level);
      ReadOnlySpan<byte> source = level == 0 ? level0 : mipMaps is { Length: >= LevelCount - 1 } ? mipMaps[level - 1] : [];
      source[..Math.Min(source.Length, size)].CopyTo(target[at..]);
      at += size;
    }

    if (!withPalette)
      return;

    BinaryPrimitives.WriteUInt16LittleEndian(target[at..], 256);
    palette[..Math.Min(palette.Length, 256 * 3)].CopyTo(target[(at + 2)..]);
  }
}
