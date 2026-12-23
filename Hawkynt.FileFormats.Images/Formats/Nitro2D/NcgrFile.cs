using System;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Nitro2D;

/// <summary>A Nintendo DS NITRO-System character graphics file (NCGR): 8×8 tiles of 4- or 8-bit colour indices.</summary>
/// <remarks>
/// The colours live in an NCLR palette; read by path, a <c>.nclr</c> of the same name is used, and
/// without one the indices are drawn as a grey ramp. Index 0 is transparent. See SPEC.md.
/// </remarks>
[FormatMagicBytes([0x52, 0x47, 0x43, 0x4E, 0xFF, 0xFE])]
[FormatMimeType("image/x-nintendo-ncgr")]
public sealed record NcgrFile
  : IImageFormatReader<NcgrFile>, IImageToRawImage<NcgrFile>, IImageFromRawImage<NcgrFile>, IImageFormatWriter<NcgrFile> {

  /// <summary>The file magic as read: "NCGR" (stored back to front).</summary>
  public const string Magic = "NCGR";

  /// <summary>The OBJ mapping value for 2D mapping, under which the stored sheet size is used as it is.</summary>
  public const uint Mapping2D = 0;

  /// <summary>The OBJ mapping value for 1D mapping with a 32-byte boundary.</summary>
  public const uint Mapping1D32K = 0x10;

  static string IImageFormatMetadata<NcgrFile>.PrimaryExtension => ".ncgr";
  static string[] IImageFormatMetadata<NcgrFile>.FileExtensions => [".ncgr"];
  static NcgrFile IImageFormatReader<NcgrFile>.FromSpan(ReadOnlySpan<byte> data) => NcgrReader.FromSpan(data);
  static NcgrFile IImageFormatReader<NcgrFile>.FromFile(FileInfo file) => NcgrReader.FromFile(file);
  static byte[] IImageFormatWriter<NcgrFile>.ToBytes(NcgrFile file) => NcgrWriter.ToBytes(file);

  static bool? IImageFormatMetadata<NcgrFile>.MatchesSignature(ReadOnlySpan<byte> header)
    => NitroG2d.HasMagic(header, Magic) ? true : null;

  static VideoMode[] IImageFormatMetadata<NcgrFile>.VideoModes => [
    new("Character sheet", [(new IntegerRange(8, 2048, 8), new IntegerRange(8, 2048, 8))], [new IntegerRange(2, 256)]),
  ];

  /// <summary>Writes the palette beside the file as <c>.nclr</c>, when there is one.</summary>
  static void IImageFormatWriter<NcgrFile>.WriteCompanions(NcgrFile file, FileInfo target) {
    ArgumentNullException.ThrowIfNull(file);
    ArgumentNullException.ThrowIfNull(target);
    if (file.Palette != null)
      File.WriteAllBytes(Path.ChangeExtension(target.FullName, ".nclr"), NclrWriter.ToBytes(file.Palette));
  }

  /// <summary>The header version; 0x0101 in the files of the NITRO tools.</summary>
  public ushort Version { get; init; } = 0x0101;

  /// <summary>4 or 8 bits per pixel.</summary>
  public int BitDepth { get; init; } = 4;

  /// <summary>Width of the sheet in tiles, as drawn.</summary>
  public int TilesX { get; init; }

  /// <summary>Height of the sheet in tiles, as drawn.</summary>
  public int TilesY { get; init; }

  /// <summary>The width in tiles as stored; 0xFFFF in files that leave it to the reader.</summary>
  public ushort StoredTilesX { get; init; }

  /// <summary>The height in tiles as stored; 0xFFFF in files that leave it to the reader.</summary>
  public ushort StoredTilesY { get; init; }

  /// <summary>The OBJ VRAM mapping: <see cref="Mapping2D"/> or a 1D mode (0x10, 0x100010, 0x200010, 0x300010).</summary>
  public uint MappingMode { get; init; }

  /// <summary>Whether the pixels are stored as one bitmap, row by row, instead of tile by tile.</summary>
  public bool Bitmap { get; init; }

  /// <summary>Whether the characters are loaded by VRAM transfer as cells need them.</summary>
  public bool VramTransfer { get; init; }

  /// <summary>One index per pixel, tile after tile, 64 per tile, row by row inside a tile.</summary>
  public byte[] Tiles { get; init; } = [];

  /// <summary>The number of tiles.</summary>
  public int TileCount => this.Tiles.Length / 64;

  /// <summary>The palette read from or written to the <c>.nclr</c> beside the file, or <c>null</c>.</summary>
  public NclrFile? Palette { get; init; }

  /// <summary>Which sixteen-colour palette of <see cref="Palette"/> a 4-bit sheet is drawn with.</summary>
  public int PaletteNumber { get; init; }

  /// <summary>Draws the sheet as an indexed picture, index 0 transparent.</summary>
  public static RawImage ToRawImage(NcgrFile file) {
    ArgumentNullException.ThrowIfNull(file);
    var width = file.TilesX * 8;
    var height = file.TilesY * 8;
    var pixels = new byte[checked(width * height)];
    for (var tile = 0; tile < file.TilesX * file.TilesY && tile < file.TileCount; ++tile) {
      var x0 = tile % file.TilesX * 8;
      var y0 = tile / file.TilesX * 8;
      for (var y = 0; y < 8; ++y)
        file.Tiles.AsSpan(tile * 64 + y * 8, 8).CopyTo(pixels.AsSpan((y0 + y) * width + x0));
    }

    var count = 1 << file.BitDepth;
    var alpha = new byte[count];
    alpha.AsSpan(1).Fill(255);
    return new() {
      Width = width,
      Height = height,
      Format = PixelFormat.Indexed8,
      PixelData = pixels,
      Palette = NitroPixels.Palette(file.Palette, file.BitDepth == 4 ? file.PaletteNumber * 16 : 0, count),
      PaletteCount = count,
      AlphaTable = alpha,
    };
  }

  /// <summary>
  /// Makes a 2D-mapped sheet of the picture, padded to whole tiles, with its palette: 4-bit when
  /// fifteen colours and transparency suffice, else 8-bit; pixels under half opacity become index 0.
  /// </summary>
  public static NcgrFile FromRawImage(RawImage image) {
    var indexed = NitroPixels.Index(image);
    return new() {
      BitDepth = indexed.BitDepth,
      TilesX = indexed.Width / 8,
      TilesY = indexed.Height / 8,
      StoredTilesX = (ushort)(indexed.Width / 8),
      StoredTilesY = (ushort)(indexed.Height / 8),
      MappingMode = Mapping2D,
      Tiles = NitroPixels.ToTiles(indexed.Indices, indexed.Width, indexed.Height),
      Palette = NclrFile.FromColors(indexed.Colors),
    };
  }
}
