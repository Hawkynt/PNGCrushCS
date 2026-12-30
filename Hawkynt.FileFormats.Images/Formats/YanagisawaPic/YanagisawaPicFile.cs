using System;
using System.Collections.Generic;
using System.Text;
using FileFormat.Core;

namespace FileFormat.YanagisawaPic;

/// <summary>PIC by Yanagisawa (.pic), a picture format of Japanese home computers: X68000, PC-88VA, FM Towns, MSX, Macintosh.</summary>
/// <remarks>
/// A comment and a header are followed by the pixels where the colour changes, and by chains that follow such a pixel
/// down the lines. Pictures of 32 bits are refused: the author left their colours undecided.
/// </remarks>
[VerifiedBy(ConformanceOracle.Recoil2Png)]
public readonly record struct YanagisawaPicFile
  : IImageFormatReader<YanagisawaPicFile>, IImageToRawImage<YanagisawaPicFile>, IImageFromRawImage<YanagisawaPicFile>,
    IImageFormatWriter<YanagisawaPicFile>, IImageInfoReader<YanagisawaPicFile> {

  /// <summary>The most columns and rows the header can state.</summary>
  public const int MaximumExtent = 65535;

  /// <summary>The most pixels that are read or written here, 64 times what the screens of these computers had.</summary>
  public const int MaximumPixels = 1 << 26;

  private const string _COMMENT_KEY = "Comment";

  public YanagisawaPicFile() { }

  static string IImageFormatMetadata<YanagisawaPicFile>.PrimaryExtension => ".pic";
  static string[] IImageFormatMetadata<YanagisawaPicFile>.FileExtensions => [".pic"];
  static YanagisawaPicFile IImageFormatReader<YanagisawaPicFile>.FromSpan(ReadOnlySpan<byte> data) => YanagisawaPicReader.FromSpan(data);
  static byte[] IImageFormatWriter<YanagisawaPicFile>.ToBytes(YanagisawaPicFile file) => YanagisawaPicWriter.ToBytes(file);

  /// <summary>Whether a sensible header opens the file; many formats have the extension, and Psion's opens with the same letters.</summary>
  public static bool? MatchesSignature(ReadOnlySpan<byte> header) => YanagisawaPicReader.IsPic(header) ? true : null;

  /// <summary>The comment as it stands in the file, usually in Shift JIS.</summary>
  public byte[] Comment { get; init; } = [];

  /// <summary>What stands between the comment and the header, for no reader to look at.</summary>
  public byte[] Dummy { get; init; } = [];

  /// <summary>The computer the picture is for.</summary>
  public YanagisawaPicModel Model { get; init; }

  /// <summary>
  /// PC-88VA: bit 0 for 320 pixels a line on the whole screen, bit 1 for pixels of 8 bits stored in pairs. FM Towns: 0 with
  /// position and shape of the pixels, 5 for 320 pixels a line, 12 for 640. Generic: 0 for square pixels, 1 for those of
  /// the X68000, 15 for the shape the header states. 0 on the others.
  /// </summary>
  public int Mode { get; init; }

  /// <summary>The bits of a stored pixel: 4, 8, 12, 15, 16 or 24, not all of them on every computer.</summary>
  public int Depth { get; init; }

  /// <summary>Image width in pixels.</summary>
  public int Width { get; init; }

  /// <summary>Image height in pixels.</summary>
  public int Height { get; init; }

  /// <summary>The column on the screen, or -1; only where the header has it.</summary>
  public short X { get; init; } = -1;

  /// <summary>The row on the screen, or -1; only where the header has it.</summary>
  public short Y { get; init; } = -1;

  /// <summary>The width of a pixel against <see cref="VerticalAspect"/>, 0 where it is not stated.</summary>
  public byte HorizontalAspect { get; init; }

  /// <summary>The height of a pixel against <see cref="HorizontalAspect"/>, 0 where it is not stated.</summary>
  public byte VerticalAspect { get; init; }

  /// <summary>The bits of a component in the palette of a generic picture.</summary>
  public int PaletteBits { get; init; } = 8;

  /// <summary>The palette as stored, green first; empty where the pixels state colours.</summary>
  public int[] Palette { get; init; } = [];

  /// <summary>For each pixel a number in the palette, or a colour as the computer has it.</summary>
  public int[] ColorCodes { get; init; } = [];

  /// <summary>Whether the pixels are numbers in <see cref="Palette"/>.</summary>
  public bool HasPalette => YanagisawaPicColors.HasPalette(this.Model, this.Depth);

  /// <summary>Whether two pixels of 8 bits are stored as one of 16, which puts two lines beside each other.</summary>
  public bool IsPaired => this.Model == YanagisawaPicModel.Pc88Va && (this.Mode & 2) != 0;

  /// <summary>How much wider than high a pixel was on the screen of the computer.</summary>
  public double PixelAspectRatio => this switch {
    { HorizontalAspect: > 0, VerticalAspect: > 0 } => (double)this.HorizontalAspect / this.VerticalAspect,
    { Model: YanagisawaPicModel.X68000, Depth: > 4 } or { Model: YanagisawaPicModel.Generic, Mode: 1 } => 4 / 3d,
    { Model: YanagisawaPicModel.Pc88Va, Width: > 0 } => ((this.Mode & 1) != 0 ? 320d : 640d) / this.Width * this.Height / 400,
    _ => 1,
  };

  internal int StoredHeight => this.IsPaired ? this.Height / 2 : this.Height;
  internal int PixelBits => this.IsPaired ? 8 : this.Depth;
  internal int PaletteEntryBits => this.Model == YanagisawaPicModel.Generic ? 3 * this.PaletteBits : YanagisawaPicColors.X68000Bits;
  internal bool HasExtension => this.Model == YanagisawaPicModel.Generic || this is { Model: YanagisawaPicModel.FmTowns, Mode: 0 };
  internal bool HasCache => this.Depth > 8 && this.Model != YanagisawaPicModel.Macintosh;

  /// <summary>Tells of the picture without unpacking it, or null where that needs more of the file.</summary>
  public static ImageInfo? ReadImageInfo(ReadOnlySpan<byte> header) => YanagisawaPicReader.ReadInfo(header);

  /// <summary>Draws the picture, pixel for pixel; <see cref="PixelAspectRatio"/> tells how wide they were.</summary>
  public static RawImage ToRawImage(YanagisawaPicFile file) {
    var metadata = file.Comment.Length > 0 ? new ImageMetadata { TextEntries = [new(_COMMENT_KEY, _CommentEncoding.GetString(file.Comment))] } : null;
    if (file.PixelBits <= 8) {
      var count = 1 << file.PixelBits;
      var palette = new byte[3 * count];
      for (var i = 0; i < count; ++i)
        _Put(palette, i, file.HasPalette
          ? YanagisawaPicColors.PaletteToRgb(file.Model, file.PaletteBits, file.Palette[i])
          : YanagisawaPicColors.ToRgb(file.Model, file.Mode, file.PixelBits, i));

      return new() {
        Width = file.Width,
        Height = file.Height,
        Format = PixelFormat.Indexed8,
        PixelData = Array.ConvertAll(file.ColorCodes, static code => (byte)code),
        Palette = palette,
        PaletteCount = count,
        Metadata = metadata,
      };
    }

    var pixels = new byte[3 * file.ColorCodes.Length];
    for (var i = 0; i < file.ColorCodes.Length; ++i)
      _Put(pixels, i, YanagisawaPicColors.ToRgb(file.Model, file.Mode, file.Depth, file.ColorCodes[i]));

    return new() { Width = file.Width, Height = file.Height, Format = PixelFormat.Rgb24, PixelData = pixels, Metadata = metadata };
  }

  /// <summary>Makes a picture for the X68000, which every reader of the format opens.</summary>
  /// <remarks>
  /// Colours become the closest of its 65536. A palette of 16 or 256 is used where they fit, otherwise 15 bits where that
  /// changes nothing more, or 16.
  /// </remarks>
  public static YanagisawaPicFile FromRawImage(RawImage image) {
    var codes = _Codes(image, YanagisawaPicColors.ToX68000);
    var numbers = new Dictionary<int, int>();
    var hasSharedBit = false;
    foreach (var code in codes) {
      hasSharedBit |= (code & 1) != 0;
      if (numbers.Count <= 256)
        numbers.TryAdd(code, numbers.Count);
    }

    var result = _Create(image, YanagisawaPicModel.X68000, 0, 15, codes);
    if (numbers.Count > 256)
      return hasSharedBit ? result with { Depth = 16 } : result with { ColorCodes = Array.ConvertAll(codes, static code => code >> 1) };

    var palette = new int[numbers.Count <= 16 ? 16 : 256];
    foreach (var (code, number) in numbers)
      palette[number] = code;

    return result with { Depth = palette.Length == 16 ? 4 : 8, Palette = palette, ColorCodes = Array.ConvertAll(codes, code => numbers[code]) };
  }

  /// <summary>Makes a picture of one of the other kinds; each pixel gets the closest colour there is.</summary>
  /// <param name="image">The picture.</param>
  /// <param name="model">The computer it is for.</param>
  /// <param name="depth">The bits of a stored pixel. With 24 and <see cref="YanagisawaPicModel.Generic"/> no colour changes.</param>
  /// <param name="mode">See <see cref="Mode"/>. A generic picture of mode 15 is given square pixels.</param>
  public static YanagisawaPicFile FromRawImage(RawImage image, YanagisawaPicModel model, int depth, int mode = 0) {
    ArgumentNullException.ThrowIfNull(image);
    var result = _Create(image, model, mode, depth, []);
    if (result.Validate() is { } error)
      throw new ArgumentException(error, nameof(depth));

    if (!result.HasPalette) {
      var bits = result.PixelBits;
      return result with { ColorCodes = _Codes(image, rgb => YanagisawaPicColors.FromRgb(model, mode, bits, rgb)) };
    }

    var indexed = image.EnsureIndexedAtMost(1 << depth);
    var palette = new int[1 << depth];
    for (var i = 0; i < indexed.PaletteCount; ++i) {
      var rgb = indexed.Palette![3 * i] << 16 | indexed.Palette[3 * i + 1] << 8 | indexed.Palette[3 * i + 2];
      palette[i] = model == YanagisawaPicModel.X68000 ? YanagisawaPicColors.ToX68000(rgb) : YanagisawaPicColors.FromRgb(model, mode, 24, rgb);
    }

    return result with { Palette = palette, ColorCodes = Array.ConvertAll(indexed.PixelData, static index => (int)index) };
  }

  /// <summary>Says what is wrong with model, mode, depth or size, or null.</summary>
  internal string? Validate() {
    if (this.Width < 1 || this.Height < 1)
      return $"A PIC of {this.Width}x{this.Height} has no pixels.";

    if (this is { Model: YanagisawaPicModel.Generic, Depth: 32 })
      return "PIC files of 32 bits are not supported: the format's author never decided on their colours.";

    var (hasMode, hasDepth) = this.Model switch {
      YanagisawaPicModel.X68000 => (this.Mode == 0, this.Depth is 4 or 8 or 15 or 16),
      YanagisawaPicModel.Pc88Va => (this.Mode is >= 0 and <= 3, this.IsPaired ? this.Depth == 16 : this.Depth is 8 or 12 or 16),
      YanagisawaPicModel.FmTowns => (this.Mode is 0 or 5 or 12, this.Depth == 15),
      YanagisawaPicModel.Macintosh => (this.Mode is >= 0 and <= 15, this.Depth == 15),
      YanagisawaPicModel.Generic => (this.Mode is 0 or 1 or 15, this.Depth is 4 or 8 or 12 or 15 or 16 or 24),
      _ => (false, false),
    };

    return hasMode && hasDepth ? null : $"There is no PIC of model {(int)this.Model}, mode {this.Mode} and {this.Depth} bits.";
  }

  private static YanagisawaPicFile _Create(RawImage image, YanagisawaPicModel model, int mode, int depth, int[] codes) {
    if (image.Width > MaximumExtent || image.Height > MaximumExtent)
      throw new ArgumentException($"A PIC has up to {MaximumExtent} pixels a side, so {image.Width}x{image.Height} cannot be written.", nameof(image));

    var result = new YanagisawaPicFile { Comment = _Comment(image), Model = model, Mode = mode, Depth = depth, Width = image.Width, Height = image.Height, ColorCodes = codes };
    return result.HasExtension && mode != 1 ? result with { HorizontalAspect = 1, VerticalAspect = 1 } : result;
  }

  private static int[] _Codes(RawImage image, Func<int, int> convert) {
    ArgumentNullException.ThrowIfNull(image);
    var pixels = image.EnsureFormat(PixelFormat.Rgb24).PixelData;
    var result = new int[image.Width * image.Height];
    var (last, code) = (-1, 0);
    for (var i = 0; i < result.Length; ++i) {
      var rgb = pixels[3 * i] << 16 | pixels[3 * i + 1] << 8 | pixels[3 * i + 2];
      if (rgb != last)
        (last, code) = (rgb, convert(rgb));

      result[i] = code;
    }

    return result;
  }

  private static byte[] _Comment(RawImage image) {
    foreach (var entry in image.Metadata?.TextEntries ?? [])
      if (entry.Text.Length > 0 && (entry.Keyword.Length == 0 || entry.Keyword.Equals(_COMMENT_KEY, StringComparison.OrdinalIgnoreCase)))
        return _CommentEncoding.GetBytes(entry.Text.Replace((char)YanagisawaPicReader.CommentEnd, ' '));

    return [];
  }

  private static void _Put(byte[] target, int index, int rgb)
    => (target[3 * index], target[3 * index + 1], target[3 * index + 2]) = ((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);

  private static Encoding _CommentEncoding => CodePagesEncodingProvider.Instance.GetEncoding(932) ?? Encoding.Latin1;
}
