using System;
using System.Buffers.Binary;
using FileFormat.Core;

namespace FileFormat.QdvImage;

/// <summary>In-memory representation of a QDV picture (.qdv).</summary>
/// <remarks>Five-byte header, RGB palette and one index per pixel. Compact palettes contain
/// HighestIndex + 1 entries; legacy files may store all 256 entries regardless of that field.</remarks>
[FormatDetectionPriority(2000)]
[VerifiedBy(ConformanceOracle.XnView)]
public readonly record struct QdvImageFile
  : IImageFormatReader<QdvImageFile>, IImageToRawImage<QdvImageFile>,
    IImageFromRawImage<QdvImageFile>, IImageFormatWriter<QdvImageFile>, IImageInfoReader<QdvImageFile> {

  static string IImageFormatMetadata<QdvImageFile>.PrimaryExtension => ".qdv";
  static string[] IImageFormatMetadata<QdvImageFile>.FileExtensions => [".qdv"];
  static QdvImageFile IImageFormatReader<QdvImageFile>.FromSpan(ReadOnlySpan<byte> data) => QdvImageReader.FromSpan(data);
  static byte[] IImageFormatWriter<QdvImageFile>.ToBytes(QdvImageFile file) => QdvImageWriter.ToBytes(file);
  static VideoMode[] IImageFormatMetadata<QdvImageFile>.VideoModes => [
    new("Default", [(new IntegerRange(1, ushort.MaxValue), new IntegerRange(1, ushort.MaxValue))], [PaletteCount])
  ];

  static bool? IImageFormatMetadata<QdvImageFile>.MatchesSignature(ReadOnlySpan<byte> header)
    => QdvImageReader.TryLayout(header, out _, out _, out _);

  public static ImageInfo? ReadImageInfo(ReadOnlySpan<byte> header) {
    if (header.Length < HeaderSize) return null;
    var width = BinaryPrimitives.ReadUInt16BigEndian(header);
    var height = BinaryPrimitives.ReadUInt16BigEndian(header[2..]);
    return width > 0 && height > 0 && (long)width * height <= MaxPixels
      ? new ImageInfo(width, height, 8, "Indexed", "None") : null;
  }

  internal const int MaxPixels = 64_000_000;

  /// <summary>Width and height as big-endian words, then the highest index in use.</summary>
  public const int HeaderSize = 5;

  /// <summary>Entries the palette holds.</summary>
  public const int PaletteCount = 256;

  /// <summary>Bytes the palette takes: one RGB triplet an entry.</summary>
  public const int PaletteSize = PaletteCount * 3;

  /// <summary>Pixel offset for the full-palette variant.</summary>
  public const int PixelOffset = HeaderSize + PaletteSize;

  /// <summary>The least a file can be: a header, a palette and one pixel.</summary>
  public const int MinFileSize = HeaderSize + 3 + 1;

  public int Width { get; init; }

  public int Height { get; init; }

  /// <summary>The highest palette index the picture uses, as the header states it.</summary>
  public byte HighestIndex { get; init; }

  /// <summary>The stored palette, one to 256 RGB triplets.</summary>
  public byte[] Palette { get; init; }

  /// <summary>One byte a pixel.</summary>
  public byte[] PixelData { get; init; }

  public static RawImage ToRawImage(QdvImageFile file) => new() {
    Width = file.Width,
    Height = file.Height,
    Format = PixelFormat.Indexed8,
    PixelData = (file.PixelData ?? [])[..],
    Palette = (file.Palette ?? new byte[PaletteSize])[..],
    PaletteCount = (file.Palette?.Length ?? PaletteSize) / 3,
  };

  /// <summary>Creates a QDV picture whose palette holds exactly the entries the header's highest-index byte declares.</summary>
  public static QdvImageFile FromRawImage(RawImage image) => FromRawImage(image, true);

  /// <summary>Creates a QDV picture with a compact palette, or with the legacy full 256-entry palette that
  /// readers deriving the palette length from the header byte (Deark among them) misread below 256 colours.</summary>
  public static QdvImageFile FromRawImage(RawImage image, bool compactPalette) {
    ArgumentNullException.ThrowIfNull(image);
    if (image.Width is < 1 or > ushort.MaxValue || image.Height is < 1 or > ushort.MaxValue
        || (long)image.Width * image.Height > MaxPixels || !image.HasEnoughPixelData)
      throw new ArgumentException("Invalid QDV image dimensions or raster.", nameof(image));
    var indexed = image.EnsureIndexedAtMost(PaletteCount);

    var palette = new byte[compactPalette ? indexed.PaletteCount * 3 : PaletteSize];
    (indexed.Palette ?? []).AsSpan(0, Math.Min(indexed.PaletteCount * 3, palette.Length)).CopyTo(palette);

    return new() {
      Width = indexed.Width,
      Height = indexed.Height,
      HighestIndex = (byte)Math.Max(0, Math.Min(PaletteCount - 1, indexed.PaletteCount - 1)),
      Palette = palette,
      PixelData = indexed.PixelData[..],
    };
  }
}
