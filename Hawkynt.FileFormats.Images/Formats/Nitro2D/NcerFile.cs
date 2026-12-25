using System;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Nitro2D;

/// <summary>One hardware sprite (OBJ) of a cell: the three OAM attribute words.</summary>
public readonly record struct NcerObj(ushort Attribute0, ushort Attribute1, ushort Attribute2) {

  private static readonly (int Width, int Height)[,] _SIZES = {
    { (8, 8), (16, 16), (32, 32), (64, 64) },
    { (16, 8), (32, 8), (32, 16), (64, 32) },
    { (8, 16), (8, 32), (16, 32), (32, 64) },
  };

  /// <summary>Vertical position relative to the cell centre, −128 to 127.</summary>
  public int Y => (sbyte)(this.Attribute0 & 0xFF);

  /// <summary>Horizontal position relative to the cell centre, −256 to 255.</summary>
  public int X => (this.Attribute1 & 0x1FF) >= 0x100 ? (this.Attribute1 & 0x1FF) - 0x200 : this.Attribute1 & 0x1FF;

  /// <summary>Whether the OBJ is drawn through an affine matrix.</summary>
  public bool Affine => (this.Attribute0 & 0x100) != 0;

  /// <summary>Whether an affine OBJ is given twice its size to draw into.</summary>
  public bool DoubleSize => this.Affine && (this.Attribute0 & 0x200) != 0;

  /// <summary>Whether the OBJ is switched off (bit 9 without the affine bit).</summary>
  public bool Hidden => !this.Affine && (this.Attribute0 & 0x200) != 0;

  public bool Mirror => !this.Affine && (this.Attribute1 & 0x1000) != 0;
  public bool Flip => !this.Affine && (this.Attribute1 & 0x2000) != 0;

  /// <summary>Shape 0 square, 1 wide, 2 tall; 3 is not drawn.</summary>
  public int Shape => this.Attribute0 >> 14;

  /// <summary>The first character, in units of the mapping boundary.</summary>
  public int CharacterName => this.Attribute2 & 0x3FF;

  /// <summary>The sixteen-colour palette number.</summary>
  public int PaletteNumber => this.Attribute2 >> 12;

  /// <summary>The size in pixels, or (0, 0) for the prohibited shape 3.</summary>
  public (int Width, int Height) Size => this.Shape == 3 ? (0, 0) : _SIZES[this.Shape, this.Attribute1 >> 14];

  internal static (int Shape, int Size)? FindShape(int width, int height) {
    for (var shape = 0; shape < _SIZES.GetLength(0); ++shape)
    for (var size = 0; size < _SIZES.GetLength(1); ++size)
      if (_SIZES[shape, size] == (width, height))
        return (shape, size);

    return null;
  }
}

/// <summary>One cell: the OBJs it is put together from, in OAM order (the first drawn on top).</summary>
/// <param name="Objs">The OBJs.</param>
/// <param name="Attributes">The cell attribute word.</param>
/// <param name="Bounds">The stored bounding rectangle (max X, max Y, min X, min Y), or <c>null</c> when the bank has none.</param>
/// <param name="CharacterBase">The character offset a VRAM-transfer bank adds to every character name, in boundary units.</param>
public sealed record NcerCell(IReadOnlyList<NcerObj> Objs, ushort Attributes, (short MaxX, short MaxY, short MinX, short MinY)? Bounds, int CharacterBase);

/// <summary>A cell's transfer source byte offset and byte count in its character graphics.</summary>
public readonly record struct NcerVramTransferEntry(uint SourceOffset, uint Size);

/// <summary>A VRAM transfer bank's maximum transfer size in bytes and one entry per cell.</summary>
public sealed record NcerVramTransfer(uint MaximumSize, IReadOnlyList<NcerVramTransferEntry> Entries);

/// <summary>The optional Nintendo LZ wrapper around an NCER file.</summary>
public enum NcerCompression : byte {
  None = 0,
  Lz10 = 0x10,
  Lz11 = 0x11,
}

/// <summary>A Nintendo DS NITRO-System cell bank (NCER): sprites put together from OBJs over an NCGR.</summary>
/// <remarks>
/// Each cell is one picture. Read by path, the <c>.ncgr</c> and <c>.nclr</c> of the same name are used;
/// without characters each OBJ is drawn as an opaque grey rectangle. Affine OBJs are drawn with the
/// identity matrix because the matrices live in the program. See SPEC.md.
/// </remarks>
[FormatMagicBytes([0x52, 0x45, 0x43, 0x4E, 0xFF, 0xFE])]
[FormatMimeType("image/x-nintendo-ncer")]
public sealed record NcerFile
  : IImageFormatReader<NcerFile>, IImageToRawImage<NcerFile>, IMultiImageFileFormat<NcerFile>,
    IImageFromRawImage<NcerFile>, IImageFormatWriter<NcerFile> {

  /// <summary>The file magic as read: "NCER" (stored back to front).</summary>
  public const string Magic = "NCER";

  static string IImageFormatMetadata<NcerFile>.PrimaryExtension => ".ncer";
  static string[] IImageFormatMetadata<NcerFile>.FileExtensions => [".ncer"];
  static FormatCapability IImageFormatMetadata<NcerFile>.Capabilities => FormatCapability.MultiImage;
  static NcerFile IImageFormatReader<NcerFile>.FromSpan(ReadOnlySpan<byte> data) => NcerReader.FromSpan(data);
  static NcerFile IImageFormatReader<NcerFile>.FromFile(FileInfo file) => NcerReader.FromFile(file);
  static byte[] IImageFormatWriter<NcerFile>.ToBytes(NcerFile file) => NcerWriter.ToBytes(file);
  static void IImageFormatWriter<NcerFile>.WriteCompanions(NcerFile file, FileInfo target) => NcerWriter.WriteCompanions(file, target);

  static bool? IImageFormatMetadata<NcerFile>.MatchesSignature(ReadOnlySpan<byte> header)
    => NitroG2d.HasMagic(header, Magic) || NitroG2d.IsCompressed(header, Magic) ? true : null;

  public ushort Version { get; init; } = 0x0100;

  /// <summary>The cells.</summary>
  public IReadOnlyList<NcerCell> Cells { get; init; } = [];

  /// <summary>The bank attribute word; bit 0 means each cell stores a bounding rectangle.</summary>
  public ushort BankAttributes { get; init; }

  /// <summary>The mapping mode as stored: 0–3 for 1D mapping with a 32, 64, 128 or 256-byte boundary, 4 for 2D mapping.</summary>
  public int MappingMode { get; init; }

  /// <summary>The cell names from the LABL section, when there is one.</summary>
  public IReadOnlyList<string> Labels { get; init; } = [];

  /// <summary>Whether to emit a LABL section even when it contains no names.</summary>
  public bool HasLabelSection { get; init; }

  /// <summary>The optional transfer table with the exact source offsets and sizes.</summary>
  public NcerVramTransfer? VramTransfer { get; init; }

  /// <summary>Use the all-ones null transfer offset found in some banks.</summary>
  public bool UseNullTransferSentinel { get; init; }

  /// <summary>The optional UCAT attribute table, with the same number of words for each cell.</summary>
  public IReadOnlyList<IReadOnlyList<uint>>? UserAttributes { get; init; }

  /// <summary>Opaque bytes addressed by the optional CEBK runtime string bank pointer.</summary>
  public byte[]? RuntimeStringBank { get; init; }

  /// <summary>Opaque CEBK extension data after the optional UCAT record.</summary>
  public byte[]? UnknownCellExtension { get; init; }

  /// <summary>An opaque UEXT section body, or <c>null</c> if the section is absent.</summary>
  public byte[]? UserExtension { get; init; }

  /// <summary>Whether section lengths exclude their headers, as in the early G2D runtime.</summary>
  public bool LegacySectionLengths { get; init; }

  /// <summary>Whether the cell bank section is padded to a multiple of four bytes.</summary>
  public bool PadCellBank { get; init; } = true;

  /// <summary>Whether the label section is padded to a multiple of four bytes.</summary>
  public bool PadLabelSection { get; init; }

  /// <summary>The compression wrapper around the complete NCER file.</summary>
  public NcerCompression Compression { get; init; }

  /// <summary>The characters, from the <c>.ncgr</c> beside the file, or <c>null</c>.</summary>
  public NcgrFile? Character { get; init; }

  /// <summary>The palette, from the <c>.nclr</c> beside the file, or <c>null</c>.</summary>
  public NclrFile? Palette { get; init; }

  /// <summary>One picture per cell; a bank without cells still yields one empty picture.</summary>
  public static int ImageCount(NcerFile file) => Math.Max(1, file.Cells.Count);

  public static RawImage ToRawImage(NcerFile file) => ToRawImage(file, 0);

  /// <summary>Packs one picture into a cell and its character and palette companions.</summary>
  public static NcerFile FromRawImage(RawImage image) => NcerRaster.CreateCellBank(image);

  static NcerFile IImageFromRawImage<NcerFile>.FromRawImage(RawImage image, FileInfo target)
    => FromRawImage(image) with { Compression = _IsWrappedPath(target) ? NcerCompression.Lz10 : NcerCompression.None };

  internal static FileInfo CompanionTarget(FileInfo file)
    => _IsWrappedPath(file) ? new(Path.ChangeExtension(file.FullName, null)) : file;

  private static bool _IsWrappedPath(FileInfo file) => file.Name.EndsWith(".ncer.lz", StringComparison.OrdinalIgnoreCase);

  internal static int CharacterBoundary(int mappingMode) => mappingMode == 4 ? 32 : 32 << mappingMode;

  /// <summary>Draws cell <paramref name="index"/> inside the rectangle its OBJs cover.</summary>
  public static RawImage ToRawImage(NcerFile file, int index) {
    ArgumentNullException.ThrowIfNull(file);
    ArgumentOutOfRangeException.ThrowIfNegative(index);
    ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(index, ImageCount(file));
    if (file.Cells.Count == 0)
      return new() { Width = 1, Height = 1, Format = PixelFormat.Rgba32, PixelData = new byte[4] };

    var cell = file.Cells[index];
    int minX = int.MaxValue, minY = int.MaxValue, maxX = int.MinValue, maxY = int.MinValue;
    foreach (var obj in cell.Objs) {
      var (w, h) = obj.Size;
      if (w == 0 || obj.Hidden)
        continue;

      var scale = obj.DoubleSize ? 2 : 1;
      minX = Math.Min(minX, obj.X);
      minY = Math.Min(minY, obj.Y);
      maxX = Math.Max(maxX, obj.X + w * scale);
      maxY = Math.Max(maxY, obj.Y + h * scale);
    }

    if (minX == int.MaxValue)
      return new() { Width = 1, Height = 1, Format = PixelFormat.Rgba32, PixelData = new byte[4] };

    var width = maxX - minX;
    var height = maxY - minY;
    var rgba = new byte[width * height * 4];
    var character = file.Character;
    var boundary = CharacterBoundary(file.MappingMode is >= 0 and <= 4 ? file.MappingMode : 0);
    var twoD = file.MappingMode == 4;
    var characterBase = file.VramTransfer is { } transfer && index < transfer.Entries.Count
      ? transfer.Entries[index].SourceOffset / boundary
      : cell.CharacterBase;

    // The first OBJ is on top, so draw from the last.
    for (var o = cell.Objs.Count - 1; o >= 0; --o) {
      var obj = cell.Objs[o];
      var (w, h) = obj.Size;
      if (w == 0 || obj.Hidden)
        continue;

      var offset = obj.DoubleSize ? (w / 2, h / 2) : (0, 0);
      var left = obj.X + offset.Item1 - minX;
      var top = obj.Y + offset.Item2 - minY;
      if (character == null) {
        for (var y = 0; y < h; ++y)
        for (var x = 0; x < w; ++x) {
          var target = rgba.AsSpan(((top + y) * width + left + x) * 4, 4);
          if (file.Palette is { Colors.Length: > 0 })
            NitroPixels.Put(target, file.Palette, 0);
          else {
            target[0] = target[1] = target[2] = 0x80;
            target[3] = 255;
          }
        }

        continue;
      }

      // As NitroPaint: the character name counts boundary units, the tiles count bit-depth units.
      var name = (obj.CharacterName + characterBase) * boundary / (character.BitDepth * 8);
      var tilesWide = w / 8;
      for (var y = 0; y < h; ++y)
      for (var x = 0; x < w; ++x) {
        var sx = obj.Mirror ? w - 1 - x : x;
        var sy = obj.Flip ? h - 1 - y : y;
        long tile;
        if (twoD) {
          var column = sx / 8 + name % character.TilesX;
          var row = sy / 8 + name / character.TilesX;
          tile = column + row * character.TilesX;
        } else
          tile = name + sx / 8 + sy / 8 * tilesWide;

        if (tile < 0 || tile >= character.TileCount)
          continue;

        var value = character.Tiles[tile * 64 + (sy & 7) * 8 + (sx & 7)];
        if (value == 0)
          continue;

        var color = character.BitDepth == 4 ? obj.PaletteNumber * 16 + value : value;
        NitroPixels.Put(rgba.AsSpan(((top + y) * width + left + x) * 4, 4), file.Palette, color);
      }
    }

    return new() { Width = width, Height = height, Format = PixelFormat.Rgba32, PixelData = rgba };
  }
}
