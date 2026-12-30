using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FileFormat.Core;

namespace FileFormat.Kontron;

/// <summary>A KONTRON / PV image (.img): a 128-byte header, a colour table or not, and 8-bit images.</summary>
/// <remarks>
/// Layout from GrafX2's IMG loader and saver (read as a specification only) and the PV documentation; see SPEC.md.
/// That Kontron files have no colour table and may hold several images is a hypothesis taken from PV's text.
/// </remarks>
public sealed class KontronFile
  : IImageFormatReader<KontronFile>, IImageToRawImage<KontronFile>, IImageFromRawImage<KontronFile>,
    IImageFormatWriter<KontronFile>, IImageInfoReader<KontronFile>, IMultiImageFileFormat<KontronFile> {

  internal const int HeaderSize = 128;
  internal const int PaletteSize = 768;

  /// <summary>The file's first six bytes.</summary>
  internal static ReadOnlySpan<byte> Magic => [0x01, 0x00, 0x47, 0x12, 0x6D, 0xB0];

  static string IImageFormatMetadata<KontronFile>.PrimaryExtension => ".img";
  static string[] IImageFormatMetadata<KontronFile>.FileExtensions => [".img"];
  static KontronFile IImageFormatReader<KontronFile>.FromSpan(ReadOnlySpan<byte> data) => FromSpan(data);
  static byte[] IImageFormatWriter<KontronFile>.ToBytes(KontronFile file) => ToBytes(file);

  public static bool? MatchesSignature(ReadOnlySpan<byte> header)
    => header.Length >= 10 && header.StartsWith(Magic) && (header[6] | header[7]) != 0 && (header[8] | header[9]) != 0 ? true : null;

  public int Width { get; init; }
  public int Height { get; init; }

  /// <summary>The 118 header bytes after the sizes, whose meaning is not known; kept as read.</summary>
  public byte[] Reserved { get; init; } = new byte[118];

  /// <summary>256 red, green, blue triples, or null for a file without colour table (Kontron).</summary>
  public byte[]? Palette { get; init; }

  /// <summary>The samples of every image, one after another.</summary>
  public byte[] Data { get; init; } = [];

  /// <summary>Bytes after the last whole image.</summary>
  public byte[] TrailingData { get; init; } = [];

  public int FrameCount => this.Width * this.Height == 0 ? 0 : this.Data.Length / (this.Width * this.Height);

  public static KontronFile FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    if (!file.Exists)
      throw new FileNotFoundException("KONTRON file not found.", file.FullName);

    return FromSpan(File.ReadAllBytes(file.FullName));
  }

  public static KontronFile FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return FromSpan(data);
  }

  public static KontronFile FromSpan(ReadOnlySpan<byte> data) {
    var (width, height, hasPalette, frames) = _Layout(data, data.Length) ?? throw new InvalidDataException(_Why(data));
    var start = hasPalette ? HeaderSize + PaletteSize : HeaderSize;
    var size = width * height * frames;
    return new() {
      Width = width,
      Height = height,
      Reserved = data[10..HeaderSize].ToArray(),
      Palette = hasPalette ? data.Slice(HeaderSize, PaletteSize).ToArray() : null,
      Data = data.Slice(start, size).ToArray(),
      TrailingData = data[(start + size)..].ToArray(),
    };
  }

  private static string _Why(ReadOnlySpan<byte> data) {
    if (data.Length < HeaderSize || !data.StartsWith(Magic))
      return "Not a KONTRON / PV image: magic 01 00 47 12 6D B0 or 128-byte header missing.";

    var (width, height) = (BinaryPrimitives.ReadUInt16LittleEndian(data[6..]), BinaryPrimitives.ReadUInt16LittleEndian(data[8..]));
    return width == 0 || height == 0
      ? $"KONTRON / PV image of {width}x{height} pixels."
      : $"KONTRON / PV image of {width}x{height}: {data.Length} bytes are neither a header and whole images nor a header, a colour table and whole images.";
  }

  /// <summary>Sizes and layout from the header and the file's length, or null.</summary>
  private static (int Width, int Height, bool HasPalette, int Frames)? _Layout(ReadOnlySpan<byte> header, long length) {
    if (header.Length < 10 || !header.StartsWith(Magic) || length < HeaderSize)
      return null;

    int width = BinaryPrimitives.ReadUInt16LittleEndian(header[6..]);
    int height = BinaryPrimitives.ReadUInt16LittleEndian(header[8..]);
    if (width == 0 || height == 0)
      return null;

    long pixels = width * height;
    var afterPalette = length - HeaderSize - PaletteSize;
    if (afterPalette >= pixels && afterPalette % pixels == 0)
      return (width, height, true, (int)(afterPalette / pixels));

    var afterHeader = length - HeaderSize;
    if (afterHeader >= pixels && afterHeader % pixels == 0)
      return (width, height, false, (int)(afterHeader / pixels));

    // A colour table and an image, then bytes of no known use (GrafX2 reads such files).
    return afterPalette >= pixels ? (width, height, true, (int)(afterPalette / pixels)) : null;
  }

  public static ImageInfo? ReadImageInfo(ReadOnlySpan<byte> header) {
    if (_Layout(header, header.Length) is not var (width, height, hasPalette, frames))
      return null;

    return new(width, height, 8, hasPalette ? "Indexed" : "Grayscale", "None", frames);
  }

  public static int ImageCount(KontronFile file) {
    ArgumentNullException.ThrowIfNull(file);
    return file.FrameCount;
  }

  public static RawImage ToRawImage(KontronFile file) => ToRawImage(file, 0);

  public static RawImage ToRawImage(KontronFile file, int index) {
    ArgumentNullException.ThrowIfNull(file);
    ArgumentOutOfRangeException.ThrowIfNegative(index);
    ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(index, file.FrameCount);
    var size = file.Width * file.Height;
    var samples = file.Data.AsSpan(index * size, size).ToArray();
    return file.Palette is { } palette
      ? new() { Width = file.Width, Height = file.Height, Format = PixelFormat.Indexed8, PixelData = samples, Palette = palette[..], PaletteCount = 256 }
      : new() { Width = file.Width, Height = file.Height, Format = PixelFormat.Gray8, PixelData = samples };
  }

  /// <summary>Indexed colour with a colour table as GrafX2 writes it; everything else as greys without one.</summary>
  public static KontronFile FromRawImage(RawImage image) {
    ArgumentNullException.ThrowIfNull(image);
    if (image.Width is < 1 or > ushort.MaxValue || image.Height is < 1 or > ushort.MaxValue)
      throw new ArgumentException($"A KONTRON image is 1 to 65535 pixels a side, not {image.Width}x{image.Height}.", nameof(image));

    var reserved = new byte[118];
    if (image.IsIndexed && image.Palette is { } palette && !_IsGreyRamp(palette, image.PaletteCount)) {
      var indexed = image.EnsureFormat(PixelFormat.Indexed8);
      var table = new byte[PaletteSize];
      indexed.Palette!.AsSpan(0, Math.Min(PaletteSize, indexed.PaletteCount * 3)).CopyTo(table);
      reserved[4] = 0xFF;
      return new() { Width = image.Width, Height = image.Height, Reserved = reserved, Palette = table, Data = indexed.PixelData[..(image.Width * image.Height)] };
    }

    return new() { Width = image.Width, Height = image.Height, Reserved = reserved, Data = image.EnsureFormat(PixelFormat.Gray8).PixelData[..(image.Width * image.Height)] };
  }

  /// <summary>Whether index i is grey i, so nothing is lost writing greys.</summary>
  private static bool _IsGreyRamp(byte[] palette, int count) {
    for (var i = 0; i < count; ++i)
      if (palette[i * 3] != i || palette[i * 3 + 1] != i || palette[i * 3 + 2] != i)
        return false;

    return true;
  }

  public static byte[] ToBytes(KontronFile file) {
    ArgumentNullException.ThrowIfNull(file);
    if (file.Width is < 1 or > ushort.MaxValue || file.Height is < 1 or > ushort.MaxValue)
      throw new ArgumentException($"A KONTRON image is 1 to 65535 pixels a side, not {file.Width}x{file.Height}.", nameof(file));

    var size = file.Width * file.Height;
    if (file.Data.Length == 0 || file.Data.Length % size != 0)
      throw new ArgumentException($"{file.Data.Length} bytes are no whole number of {file.Width}x{file.Height} images.", nameof(file));

    if (file.Reserved.Length != 118)
      throw new ArgumentException("The header's unexplained part is 118 bytes.", nameof(file));

    if (file.Palette is { Length: not PaletteSize })
      throw new ArgumentException("A KONTRON colour table is 768 bytes.", nameof(file));

    if (file.Palette == null && file.TrailingData.Length > 0)
      throw new ArgumentException("Without a colour table, bytes after the images would be read as part of them.", nameof(file));

    var result = new List<byte>(HeaderSize + PaletteSize + file.Data.Length + file.TrailingData.Length);
    result.AddRange(Magic.ToArray());
    result.AddRange(new byte[4]);
    result.AddRange(file.Reserved);
    if (file.Palette != null)
      result.AddRange(file.Palette);

    result.AddRange(file.Data);
    result.AddRange(file.TrailingData);
    var bytes = result.ToArray();
    BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(6), (ushort)file.Width);
    BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(8), (ushort)file.Height);

    // Read back the way the reader decides, so no file is written that reads otherwise.
    if (_Layout(bytes, bytes.Length) is not var (_, _, hasPalette, frames) || hasPalette != (file.Palette != null) || frames != file.FrameCount)
      throw new ArgumentException($"{file.FrameCount} images of {file.Width}x{file.Height} {(file.Palette == null ? "without" : "with")} colour table would be read back as another layout; the size of a file is all that tells them apart.", nameof(file));

    return bytes;
  }
}
