using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using FileFormat.Core;
using FileFormat.PcScreenFont;

namespace FileFormat.AmigaFont;

/// <summary>A bitmap font of AmigaOS (.font and a folder with a file for each size), each size drawn as a sheet of its characters. See SPEC.md.</summary>
[VerifiedBy(ConformanceOracle.None)] // monobit reads the font into another font, not into this sheet.
public sealed record AmigaFontFile
  : IImageFormatReader<AmigaFontFile>, IImageToRawImage<AmigaFontFile>,
    IImageFromRawImage<AmigaFontFile>, IImageFormatWriter<AmigaFontFile>,
    IImageInfoReader<AmigaFontFile>, IMultiImageFileFormat<AmigaFontFile> {

  private const int _Characters = 256;
  private const int _MostColumns = ushort.MaxValue;
  private const int _MostNameLength = 31;

  private static readonly byte[] _Palette = [0, 0, 0, 255, 255, 255];

  static string IImageFormatMetadata<AmigaFontFile>.PrimaryExtension => ".font";
  static string[] IImageFormatMetadata<AmigaFontFile>.FileExtensions => [".font"];
  static FormatCapability IImageFormatMetadata<AmigaFontFile>.Capabilities => FormatCapability.MultiImage;
  static AmigaFontFile IImageFormatReader<AmigaFontFile>.FromSpan(ReadOnlySpan<byte> data) => AmigaFontReader.FromSpan(data);
  static AmigaFontFile IImageFormatReader<AmigaFontFile>.FromFile(FileInfo file) => AmigaFontReader.FromFile(file);
  static byte[] IImageFormatWriter<AmigaFontFile>.ToBytes(AmigaFontFile file) => AmigaFontWriter.ToBytes(file);
  static void IImageFormatWriter<AmigaFontFile>.WriteCompanions(AmigaFontFile file, FileInfo target) => AmigaFontWriter.WriteSizes(file, target);
  static VideoMode[] IImageFormatMetadata<AmigaFontFile>.VideoModes => [
    new("Plain font", [(IntegerRange.Any, IntegerRange.Any)], [2]),
    new("Colour font", [(IntegerRange.Any, IntegerRange.Any)], [2, 4, 8, 16, 32, 64, 128, 256]),
  ];

  /// <summary>Whether these bytes open the contents file of a font or the file of a size.</summary>
  public static bool? MatchesSignature(ReadOnlySpan<byte> header) => AmigaFontReader.Matches(header);

  /// <summary>Whether this is the file of a single size rather than a contents file with a folder beside it.</summary>
  public bool IsSizeFile { get; init; }

  /// <summary>The sizes in the order of the contents file, each of which is a picture.</summary>
  public IReadOnlyList<AmigaFontSize> Sizes { get; init; } = [];

  /// <summary>The paths of sizes that the contents file names but that are not there or have nothing to draw.</summary>
  public IReadOnlyList<string> SkippedFiles { get; init; } = [];

  /// <remarks>A contents file says nothing of the glyphs, so only the file of a size has an answer, and the whole of it is needed.</remarks>
  public static ImageInfo? ReadImageInfo(ReadOnlySpan<byte> header) {
    try {
      var size = AmigaFontReader.FromSpan(header).Sizes[0];
      var (width, height) = size.SheetSize;
      return new ImageInfo(width, height, size.Colors == null ? 1 : 8, "Indexed", "None");
    } catch (InvalidDataException) {
      return null;
    }
  }

  /// <summary>How many sizes there are.</summary>
  public static int ImageCount(AmigaFontFile file) {
    ArgumentNullException.ThrowIfNull(file);
    return file.Sizes.Count;
  }

  /// <summary>Draws the sheet of the first size.</summary>
  public static RawImage ToRawImage(AmigaFontFile file) => ToRawImage(file, 0);

  /// <summary>Draws the sheet of one of the sizes, sixteen characters to a row; a plain font is white on black.</summary>
  public static RawImage ToRawImage(AmigaFontFile file, int index) {
    ArgumentOutOfRangeException.ThrowIfNegative(index);
    ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(index, ImageCount(file));

    var size = file.Sizes[index];
    if (size.Cell.IsEmpty)
      throw new InvalidDataException("A font without a single pixel cannot be drawn.");

    var (width, height) = size.SheetSize;
    var pixels = new byte[checked(width * height)];
    if (size.Colors == null) {
      _Draw(size, 0, 1, pixels, width);
      return new() {
        Width = width,
        Height = height,
        Format = PixelFormat.Indexed1,
        PixelData = PackedRows.Pack(pixels, pixels.Length, 1, 1),
        Palette = _Palette[..],
        PaletteCount = 2,
      };
    }

    // As with images of the system, the planes of the font go to the picked planes of the screen in turn.
    var (plane, filled) = (0, 0);
    for (var bit = 0; bit < AmigaFontReader.MostPlanes; ++bit)
      if (plane < size.Planes.Count && (size.Colors.PlanePick >> bit & 1) != 0)
        _Draw(size, plane++, (byte)(1 << bit), pixels, width);
      else if (plane < size.Planes.Count)
        filled |= size.Colors.PlaneOnOff & 1 << bit;

    if (filled != 0)
      for (var i = 0; i < pixels.Length; ++i)
        pixels[i] |= (byte)filled;

    var palette = _PaletteOf(size.Colors, pixels.Max());
    return new() {
      Width = width,
      Height = height,
      Format = PixelFormat.Indexed8,
      PixelData = pixels,
      Palette = palette,
      PaletteCount = palette.Length / 3,
    };
  }

  private static void _Draw(AmigaFontSize size, int plane, byte value, byte[] pixels, int sheetWidth) {
    var (bitmap, stride, cell) = (size.Planes[plane], size.BytesPerRow, size.Cell);
    for (var index = 0; index < size.DrawnCount; ++index) {
      var box = size.BoxOf(index);
      var column = size.Places[index].Column;
      var columns = Math.Min(box.Width, stride * 8 - column);
      var target = index / PcScreenFontFile.SheetColumns * cell.Height * sheetWidth + index % PcScreenFontFile.SheetColumns * cell.Width + box.X - cell.X;
      for (var y = 0; y < size.Height; ++y, target += sheetWidth)
        for (var x = 0; x < columns; ++x)
          if ((bitmap[y * stride + (column + x >> 3)] & 0x80 >> (column + x & 7)) != 0)
            pixels[target + x] |= value;
    }
  }

  private static byte[] _PaletteOf(AmigaFontColors colors, int highestUsed) {
    var table = colors.ColorTable;
    var palette = new byte[3 * Math.Max(Math.Max(highestUsed + 1, 2), table.Count)];
    var (low, range) = (colors.LowestColor, Math.Max(1, colors.HighestColor - colors.LowestColor));
    for (var i = 0; i < palette.Length / 3; ++i) {
      var color = palette.AsSpan(3 * i, 3);
      if (i < table.Count)
        (color[0], color[1], color[2]) = ((byte)((table[i] >> 8 & 15) * 17), (byte)((table[i] >> 4 & 15) * 17), (byte)((table[i] & 15) * 17));
      else
        color.Fill((byte)Math.Clamp((i - low) * 255 / range, 0, 255));
    }

    return palette;
  }

  /// <summary>Cuts a font of one size out of a glyph sheet and keeps it as the file of that size.</summary>
  /// <remarks>
  /// The cells are found as for PSF fonts, with no more than the 256 characters and the 65535 columns a font has room for. A
  /// picture in black and white becomes a plain font, any other a colour font.
  /// </remarks>
  public static AmigaFontFile FromRawImage(RawImage image) => new() { IsSizeFile = true, Sizes = [_Cut(image, "Sheet")] };

  /// <summary>As <see cref="FromRawImage(RawImage)"/>; under a name with <c>.font</c> it becomes a contents file with the size in a folder of that name.</summary>
  public static AmigaFontFile FromRawImage(RawImage image, FileInfo target) {
    ArgumentNullException.ThrowIfNull(target);
    if (!target.Extension.Equals(".font", StringComparison.OrdinalIgnoreCase))
      return FromRawImage(image);

    var name = new string([.. Path.GetFileNameWithoutExtension(target.Name).Select(static letter => letter is < ' ' or ':' or '\\' or > 'ÿ' ? '_' : letter)]);
    if (name.Length > _MostNameLength)
      name = name[.._MostNameLength];

    // Windows drops blanks and dots at the end of a name.
    name = name.TrimEnd(' ', '.');
    if (!AmigaFontReader.IsInside(name))
      name = "Sheet";

    var size = _Cut(image, name);
    return new() { Sizes = [size with { FileName = $"{name}/{size.Height}" }] };
  }

  private static AmigaFontSize _Cut(RawImage image, string name) {
    ArgumentNullException.ThrowIfNull(image);
    if (image.Width > _MostColumns || image.Height > ushort.MaxValue)
      throw new ArgumentException($"A font has no room for a picture of {image.Width}x{image.Height} pixels.", nameof(image));

    var sheet = PcScreenFontFile.Cut(image, Math.Clamp(_MostColumns / Math.Max(1, image.Width), 1, _Characters / PcScreenFontFile.SheetColumns));
    var (width, height, count) = (sheet.GlyphWidth, sheet.GlyphHeight, sheet.GlyphCount);
    var (indices, colors) = _ColorsOf(image);

    var bytesPerRow = (width * count + 15) / 16 * 2;
    var planes = new byte[colors == null ? 1 : Math.Max(1, 32 - BitOperations.LeadingZeroCount((uint)colors.HighestColor))][];
    for (var plane = 0; plane < planes.Length; ++plane) {
      var bitmap = planes[plane] = new byte[bytesPerRow * height];
      for (var i = 0; i < indices.Length; ++i) {
        if ((indices[i] >> plane & 1) == 0)
          continue;

        var (y, x) = Math.DivRem(i, image.Width);
        var column = (y / height * PcScreenFontFile.SheetColumns + x / width) * width + x % width;
        bitmap[y % height * bytesPerRow + (column >> 3)] |= (byte)(0x80 >> (column & 7));
      }
    }

    var first = count <= _Characters - ' ' ? ' ' : 0;
    return new() {
      Name = name,
      Height = (ushort)height,
      Styles = colors == null ? AmigaFontStyles.None : AmigaFontStyles.Color,
      Traits = AmigaFontTraits.Designed | AmigaFontTraits.FromDisk,
      NominalWidth = (ushort)width,
      Baseline = (ushort)(height - 1),
      BoldSmear = 1,
      FirstCharacter = (byte)first,
      LastCharacter = (byte)(first + count - 1),
      BytesPerRow = (ushort)bytesPerRow,
      Planes = planes,
      // The glyph for missing characters has no width, so that the sheet stays the picture.
      Places = [.. Enumerable.Range(0, count).Select(i => new AmigaFontPlace((ushort)(i * width), (ushort)width)), default],
      Colors = colors,
    };
  }

  /// <summary>An index for each pixel and the colours they stand for, or <c>null</c> for black and white.</summary>
  private static (byte[] Indices, AmigaFontColors? Colors) _ColorsOf(RawImage image) {
    var rgb = PixelConverter.Convert(image, PixelFormat.Rgb24).PixelData;
    var colors = new ushort[image.Width * image.Height];
    for (var i = 0; i < colors.Length; ++i)
      colors[i] = (ushort)(_Nibble(rgb[3 * i]) << 8 | _Nibble(rgb[3 * i + 1]) << 4 | _Nibble(rgb[3 * i + 2]));

    if (colors.All(static color => color is 0 or 0xFFF))
      return (Array.ConvertAll(colors, static color => (byte)(color & 1)), null);

    if (colors.Distinct().Count() > _Characters)
      colors = _Reduce(colors);

    ushort[] table = [.. colors.GroupBy(static color => color).OrderByDescending(static group => group.Count()).ThenBy(static group => group.Key).Select(static group => group.Key)];
    var places = new byte[1 << 12];
    for (var i = 0; i < table.Length; ++i)
      places[table[i]] = (byte)i;

    return (Array.ConvertAll(colors, color => places[color]), new() { HighestColor = (byte)(table.Length - 1), ColorTable = table });
  }

  private static ushort[] _Reduce(ushort[] colors) {
    var bgra = new byte[4 * colors.Length];
    for (var i = 0; i < colors.Length; ++i)
      (bgra[4 * i], bgra[4 * i + 1], bgra[4 * i + 2], bgra[4 * i + 3]) = ((byte)((colors[i] & 15) * 17), (byte)((colors[i] >> 4 & 15) * 17), (byte)((colors[i] >> 8) * 17), 255);

    var reduced = ColorQuantizer.Quantize(bgra, colors.Length, _Characters);
    return Array.ConvertAll(reduced.Indices, index => (ushort)(_Nibble(reduced.Palette[3 * index]) << 8 | _Nibble(reduced.Palette[3 * index + 1]) << 4 | _Nibble(reduced.Palette[3 * index + 2])));
  }

  private static int _Nibble(byte channel) => (channel + 8) / 17;
}
