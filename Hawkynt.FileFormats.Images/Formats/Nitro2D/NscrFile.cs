using System;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Nitro2D;

/// <summary>A Nintendo DS NITRO-System screen (NCSR/NSCR): a map of tiles for a background layer.</summary>
/// <remarks>
/// The screen names tiles of an NCGR and palettes of an NCLR. Read by path, the <c>.ncgr</c> and
/// <c>.nclr</c> of the same name are used; without the characters each tile is drawn as a flat grey
/// of its tile number, so the map is still visible. See SPEC.md.
/// </remarks>
[FormatMagicBytes([0x52, 0x43, 0x53, 0x4E, 0xFF, 0xFE])]
[FormatMimeType("image/x-nintendo-nscr")]
public sealed record NscrFile
  : IImageFormatReader<NscrFile>, IImageToRawImage<NscrFile>, IImageFromRawImage<NscrFile>, IImageFormatWriter<NscrFile> {

  /// <summary>The file magic as read: "NSCR" (stored back to front).</summary>
  public const string Magic = "NSCR";

  /// <summary>Screen format: text background, 16-bit entries with flips and palette.</summary>
  public const int FormatText = 0;

  /// <summary>Screen format: affine background, 8-bit tile numbers only.</summary>
  public const int FormatAffine = 1;

  /// <summary>Screen format: extended affine background, 16-bit entries like text.</summary>
  public const int FormatAffineExtended = 2;

  /// <summary>Colour mode: sixteen palettes of sixteen colours.</summary>
  public const int ColorMode16x16 = 0;

  /// <summary>Colour mode: one palette of 256 colours.</summary>
  public const int ColorMode256x1 = 1;

  /// <summary>Colour mode: sixteen extended palettes of 256 colours.</summary>
  public const int ColorMode256x16 = 2;

  static string IImageFormatMetadata<NscrFile>.PrimaryExtension => ".nscr";
  static string[] IImageFormatMetadata<NscrFile>.FileExtensions => [".nscr"];
  static NscrFile IImageFormatReader<NscrFile>.FromSpan(ReadOnlySpan<byte> data) => NscrReader.FromSpan(data);
  static NscrFile IImageFormatReader<NscrFile>.FromFile(FileInfo file) => NscrReader.FromFile(file);
  static byte[] IImageFormatWriter<NscrFile>.ToBytes(NscrFile file) => NscrWriter.ToBytes(file);

  static bool? IImageFormatMetadata<NscrFile>.MatchesSignature(ReadOnlySpan<byte> header)
    => NitroG2d.HasMagic(header, Magic) ? true : null;

  static VideoMode[] IImageFormatMetadata<NscrFile>.VideoModes => [
    new("Background", [(new IntegerRange(8, 512, 8), new IntegerRange(8, 512, 8))], [new IntegerRange(2, 256)]),
  ];

  /// <summary>Writes the characters and the palette beside the file as <c>.ncgr</c> and <c>.nclr</c>.</summary>
  static void IImageFormatWriter<NscrFile>.WriteCompanions(NscrFile file, FileInfo target) {
    ArgumentNullException.ThrowIfNull(file);
    ArgumentNullException.ThrowIfNull(target);
    if (file.Character != null)
      File.WriteAllBytes(Path.ChangeExtension(target.FullName, ".ncgr"), NcgrWriter.ToBytes(file.Character));

    if (file.Palette != null)
      File.WriteAllBytes(Path.ChangeExtension(target.FullName, ".nclr"), NclrWriter.ToBytes(file.Palette));
  }

  /// <summary>The header version; 0x0100 in the files of the NITRO tools.</summary>
  public ushort Version { get; init; } = 0x0100;

  /// <summary>Width in pixels as stored.</summary>
  public int Width { get; init; }

  /// <summary>Height in pixels as stored.</summary>
  public int Height { get; init; }

  /// <summary>One of the <c>ColorMode</c> constants.</summary>
  public int ColorMode { get; init; }

  /// <summary>One of the <c>Format</c> constants.</summary>
  public int ScreenFormat { get; init; }

  /// <summary>The map, one entry per tile, row by row across the whole screen (panels already undone).</summary>
  /// <remarks>Bits 0–9 name the tile, bit 10 mirrors it, bit 11 flips it, bits 12–15 pick the palette; affine entries are the tile number alone.</remarks>
  public ushort[] Entries { get; init; } = [];

  /// <summary>The characters, from or for the <c>.ncgr</c> beside the file, or <c>null</c>.</summary>
  public NcgrFile? Character { get; init; }

  /// <summary>The palette, from or for the <c>.nclr</c> beside the file, or <c>null</c>.</summary>
  public NclrFile? Palette { get; init; }

  public int TilesX => this.Width / 8;
  public int TilesY => this.Height / 8;

  /// <summary>Draws the screen with its characters and palette; index 0 is transparent.</summary>
  public static RawImage ToRawImage(NscrFile file) {
    ArgumentNullException.ThrowIfNull(file);
    var width = file.TilesX * 8;
    var height = file.TilesY * 8;
    var rgba = new byte[checked(width * height * 4)];
    var character = file.Character;
    for (var ty = 0; ty < file.TilesY; ++ty)
    for (var tx = 0; tx < file.TilesX; ++tx) {
      var entry = file.Entries[ty * file.TilesX + tx];
      var affine = file.ScreenFormat == FormatAffine;
      var tile = affine ? entry & 0xFF : entry & 0x3FF;
      var mirror = !affine && (entry & 0x400) != 0;
      var flip = !affine && (entry & 0x800) != 0;
      var palette = affine ? 0 : entry >> 12;
      for (var y = 0; y < 8; ++y)
      for (var x = 0; x < 8; ++x) {
        var target = rgba.AsSpan(((ty * 8 + y) * width + tx * 8 + x) * 4, 4);
        if (character == null) {
          target[0] = target[1] = target[2] = (byte)tile;
          target[3] = 255;
          continue;
        }

        if (tile >= character.TileCount)
          continue;

        var index = character.Tiles[tile * 64 + (flip ? 7 - y : y) * 8 + (mirror ? 7 - x : x)];
        if (index == 0)
          continue;

        var color = character.BitDepth == 4 ? palette * 16 + index
          : file.ColorMode == ColorMode256x16 ? palette * 256 + index
          : index;
        NitroPixels.Put(target, file.Palette, color);
      }
    }

    return new() { Width = width, Height = height, Format = PixelFormat.Rgba32, PixelData = rgba };
  }

  /// <summary>
  /// Makes a text screen of the picture, padded to whole tiles, with its characters and palette:
  /// identical tiles, mirrored or flipped ones included, are stored once.
  /// </summary>
  /// <exception cref="ArgumentException">The picture needs more than the 1024 distinct tiles a screen can name.</exception>
  public static NscrFile FromRawImage(RawImage image) {
    var indexed = NitroPixels.Index(image);
    var tilesX = indexed.Width / 8;
    var tilesY = indexed.Height / 8;
    var all = NitroPixels.ToTiles(indexed.Indices, indexed.Width, indexed.Height);
    var unique = new System.Collections.Generic.List<byte[]>();
    var known = new System.Collections.Generic.Dictionary<string, ushort>();
    var entries = new ushort[tilesX * tilesY];
    for (var t = 0; t < entries.Length; ++t) {
      var tile = all.AsSpan(t * 64, 64).ToArray();
      if (!known.TryGetValue(Convert.ToBase64String(tile), out var entry)) {
        if (unique.Count == 1024)
          throw new ArgumentException("The picture needs more than the 1024 distinct tiles a screen can name.", nameof(image));

        var number = (ushort)unique.Count;
        unique.Add(tile);
        for (var variant = 3; variant >= 0; --variant)
          known[Convert.ToBase64String(_Transform(tile, (variant & 1) != 0, (variant & 2) != 0))] = (ushort)(number | variant << 10);

        entry = number;
      }

      entries[t] = entry;
    }

    var tiles = new byte[unique.Count * 64];
    for (var i = 0; i < unique.Count; ++i)
      unique[i].CopyTo(tiles, i * 64);

    var sheetX = NitroPixels.GuessTilesX(unique.Count);
    return new() {
      Width = indexed.Width,
      Height = indexed.Height,
      ColorMode = indexed.BitDepth == 4 ? ColorMode16x16 : ColorMode256x1,
      ScreenFormat = FormatText,
      Entries = entries,
      Character = new() {
        BitDepth = indexed.BitDepth,
        TilesX = sheetX,
        TilesY = unique.Count / sheetX,
        StoredTilesX = (ushort)sheetX,
        StoredTilesY = (ushort)(unique.Count / sheetX),
        MappingMode = NcgrFile.Mapping2D,
        Tiles = tiles,
      },
      Palette = NclrFile.FromColors(indexed.Colors),
    };
  }

  // The tile as drawn when its entry mirrors and/or flips it — the transform is its own inverse.
  private static byte[] _Transform(byte[] tile, bool mirror, bool flip) {
    var result = new byte[64];
    for (var y = 0; y < 8; ++y)
    for (var x = 0; x < 8; ++x)
      result[y * 8 + x] = tile[(flip ? 7 - y : y) * 8 + (mirror ? 7 - x : x)];

    return result;
  }
}
