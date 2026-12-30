using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using FileFormat.Core;

namespace FileFormat.LabEyeIm;

/// <summary>A line of the text header: a key and its value.</summary>
public readonly record struct LabEyeImHeaderLine(string Key, string Value);

/// <summary>A LabEye / IFUNC Image Memory file (.im), the "IM" format of PIL and Pillow.</summary>
/// <remarks>
/// Converted from Pillow 13.0.0 (MIT-CMU): <c>ImImagePlugin.py</c> for the header and its types,
/// <c>Unpack.c</c> and <c>BitDecode.c</c> for the samples, <c>Convert.c</c> and <c>ConvertYCbCr.c</c> for CMYK and
/// YCbCr. See SPEC.md beside this file.
/// <para/>
/// Each frame is an image of its own. <see cref="Data"/> holds every frame as the file has it, so a file is written
/// back as it was read.
/// </remarks>
public sealed class LabEyeImFile
  : IImageFormatReader<LabEyeImFile>, IImageToRawImage<LabEyeImFile>, IImageFromRawImage<LabEyeImFile>,
    IImageFormatWriter<LabEyeImFile>, IImageInfoReader<LabEyeImFile>, IMultiImageFileFormat<LabEyeImFile> {

  internal const string TypeKey = "Image type";
  internal const string SizeKey = "Image size (x*y)";
  internal const string FramesKey = "File size (no of images)";
  internal const string LutKey = "Lut";
  internal const string NameKey = "Name";
  internal const string CommentKey = "Comment";
  internal const string DateKey = "Date";
  internal const string EquipmentKey = "Digitalization equipment";
  internal const string ScaleKey = "Scale (x,y)";

  /// <summary>The keys Pillow knows; a header needs one of them.</summary>
  internal static readonly string[] KnownKeys = [CommentKey, DateKey, EquipmentKey, FramesKey, LutKey, NameKey, ScaleKey, SizeKey, TypeKey];

  /// <summary>The size of a lookup table: 256 red, 256 green, 256 blue.</summary>
  public const int LutSize = 768;

  /// <summary>The longest header line, its line end included.</summary>
  internal const int LongestLine = 100;

  private (double Lowest, double Highest)? _range;

  static string IImageFormatMetadata<LabEyeImFile>.PrimaryExtension => ".im";
  static string[] IImageFormatMetadata<LabEyeImFile>.FileExtensions => [".im"];
  static LabEyeImFile IImageFormatReader<LabEyeImFile>.FromSpan(ReadOnlySpan<byte> data) => LabEyeImReader.FromSpan(data);
  static byte[] IImageFormatWriter<LabEyeImFile>.ToBytes(LabEyeImFile file) => LabEyeImWriter.ToBytes(file);

  /// <summary>Whether these bytes open with a header line of one of the known keys.</summary>
  public static bool? MatchesSignature(ReadOnlySpan<byte> header) => LabEyeImReader.StartsWithKnownLine(header) ? true : null;

  /// <summary>The header lines in the order of the file, the ones this reader has no name for included.</summary>
  public IReadOnlyList<LabEyeImHeaderLine> HeaderLines { get; init; } = [];

  /// <summary>The value of <c>Image type</c>, such as <c>RGB image</c>.</summary>
  public string ImageType { get; init; } = "Greyscale image";

  /// <summary>Pixels a row.</summary>
  public int Width { get; init; }

  /// <summary>Rows a frame.</summary>
  public int Height { get; init; }

  /// <summary>How many frames follow one another.</summary>
  public int FrameCount { get; init; } = 1;

  /// <summary>The lookup table, 256 red, 256 green and 256 blue, or <c>null</c> without one.</summary>
  public byte[]? Lut { get; init; }

  /// <summary>Every frame's samples as the file has them.</summary>
  public byte[] Data { get; init; } = [];

  /// <summary>What follows the last frame, kept as it is.</summary>
  public byte[] TrailingData { get; init; } = [];

  /// <summary>How the samples lie.</summary>
  public LabEyeImLayout Layout => LabEyeImLayout.Of(this.ImageType) ?? throw new NotSupportedException($"IM image type \"{this.ImageType}\" cannot be read.");

  /// <summary>Whether the table has a colour in it, which makes a grey or index image a palette image.</summary>
  public bool HasColorLut {
    get {
      if (this.Lut is not { Length: LutSize } lut)
        return false;

      for (var i = 0; i < 256; ++i)
        if (lut[i] != lut[i + 256] || lut[i] != lut[i + 512])
          return true;

      return false;
    }
  }

  /// <summary>The mode Pillow opens the file in: <c>1</c>, <c>L</c>, <c>P</c>, <c>LA</c>, <c>PA</c>, <c>RGB</c>, <c>RGBA</c>, <c>CMYK</c>, <c>YCbCr</c>, <c>I;16</c>, <c>I;16L</c>, <c>I;16B</c>, <c>I</c> or <c>F</c>.</summary>
  public string Mode {
    get {
      var mode = this.Layout.Mode;
      if (!this.HasColorLut)
        return mode;

      return mode switch {
        "L" or "P" => "P",
        "LA" => "PA",
        _ => mode,
      };
    }
  }

  /// <summary>The comments in the order of the file.</summary>
  public IEnumerable<string> Comments => this.HeaderLines.Where(static l => l.Key == CommentKey).Select(static l => l.Value);

  /// <summary>The value of a header line, the last one where a key repeats, or <c>null</c>.</summary>
  public string? this[string key] => this.HeaderLines.Where(l => l.Key == key).Select(static l => l.Value).LastOrDefault();

  public static ImageInfo? ReadImageInfo(ReadOnlySpan<byte> header) {
    if (!LabEyeImReader.TryParseHeader(header, out var parsed, out _))
      return null;

    var mode = parsed.ModeAfterLut(header);
    var bits = mode switch {
      "1" => 1,
      "L" or "P" => parsed.Layout.Encoding switch { LabEyeImEncoding.Packed2 => 2, LabEyeImEncoding.Packed4 => 4, _ => 8 },
      "LA" => 16,
      "PA" or "RGBA" => 32,
      "RGB" or "CMYK" or "YCbCr" => 24,
      _ => 16,
    };
    var colorMode = mode switch {
      "1" or "L" or "I;16" or "I;16L" or "I;16B" or "I" or "F" => "Grayscale",
      "LA" => "GrayscaleAlpha",
      "P" or "PA" => "Indexed",
      "RGBA" => "RGBA",
      _ => "RGB",
    };
    return new(parsed.Width, parsed.Height, bits, colorMode, "None", parsed.FrameCount);
  }

  public static int ImageCount(LabEyeImFile file) {
    ArgumentNullException.ThrowIfNull(file);
    return file.FrameCount;
  }

  /// <summary>Draws the first frame.</summary>
  public static RawImage ToRawImage(LabEyeImFile file) => ToRawImage(file, 0);

  /// <summary>The samples of a frame as Pillow keeps them, one pixel after the other.</summary>
  /// <remarks>
  /// A byte a pixel for <c>1</c> (0 or 255), <c>L</c> and <c>P</c>; two for <c>LA</c> and <c>PA</c>; three for
  /// <c>RGB</c> and <c>YCbCr</c>; four for <c>RGBA</c> and <c>CMYK</c>; 16-bit little-endian for <c>I;16</c> and
  /// <c>I;16L</c>, big-endian for <c>I;16B</c>; 32-bit little-endian whole numbers for <c>I</c> and singles for <c>F</c>.
  /// </remarks>
  public static byte[] Samples(LabEyeImFile file, int frame) {
    ArgumentNullException.ThrowIfNull(file);
    ArgumentOutOfRangeException.ThrowIfNegative(frame);
    ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(frame, file.FrameCount);

    var layout = file.Layout;
    var frameBytes = (int)layout.FrameBytes(file.Width, file.Height);
    return LabEyeImCodec.Decode(file.Data.AsSpan(frame * frameBytes, frameBytes), layout, file.Width, file.Height);
  }

  /// <summary>Draws a frame.</summary>
  public static RawImage ToRawImage(LabEyeImFile file, int index) {
    var samples = Samples(file, index);
    var (width, height) = (file.Width, file.Height);
    var count = width * height;
    var mode = file.Mode;
    var entries = new List<TextMetadataEntry>();
    foreach (var line in file.HeaderLines)
      if (line.Key is CommentKey or NameKey or DateKey or EquipmentKey)
        entries.Add(new(line.Key, line.Value));

    var metadata = entries.Count == 0 ? null : new ImageMetadata { TextEntries = entries };
    switch (mode) {
      case "1":
      case "L":
        return new() { Width = width, Height = height, Format = PixelFormat.Gray8, PixelData = samples, Metadata = metadata };

      case "P" when file.HasColorLut:
        return new() {
          Width = width, Height = height, Format = PixelFormat.Indexed8, PixelData = samples,
          Palette = _Palette(file.Lut!), PaletteCount = 256, Metadata = metadata,
        };

      case "P": {
        // Pillow draws an index image without a palette black; the indices are shown as the greys they stand for.
        var scale = file.Layout.Encoding switch { LabEyeImEncoding.Packed2 => 85, LabEyeImEncoding.Packed4 => 17, _ => 1 };
        var greys = new byte[count];
        for (var i = 0; i < count; ++i)
          greys[i] = (byte)(samples[i] * scale);

        return new() { Width = width, Height = height, Format = PixelFormat.Gray8, PixelData = greys, Metadata = metadata };
      }

      case "LA":
        return new() { Width = width, Height = height, Format = PixelFormat.GrayAlpha16, PixelData = samples, Metadata = metadata };

      case "PA": {
        var palette = _Palette(file.Lut!);
        var rgba = new byte[count * 4];
        for (var i = 0; i < count; ++i) {
          palette.AsSpan(samples[i * 2] * 3, 3).CopyTo(rgba.AsSpan(i * 4));
          rgba[i * 4 + 3] = samples[i * 2 + 1];
        }

        return new() { Width = width, Height = height, Format = PixelFormat.Rgba32, PixelData = rgba, Metadata = metadata };
      }

      case "RGB":
        return new() { Width = width, Height = height, Format = PixelFormat.Rgb24, PixelData = samples, Metadata = metadata };

      case "RGBA":
        return new() { Width = width, Height = height, Format = PixelFormat.Rgba32, PixelData = samples, Metadata = metadata };

      case "CMYK":
        return new() { Width = width, Height = height, Format = PixelFormat.Rgb24, PixelData = LabEyeImCodec.CmykToRgb(samples, count), Metadata = metadata };

      case "YCbCr":
        return new() { Width = width, Height = height, Format = PixelFormat.Rgb24, PixelData = LabEyeImCodec.YCbCrToRgb(samples, count), Metadata = metadata };

      case "I;16" or "I;16L" or "I;16B": {
        var words = new byte[count * 2];
        var isBig = mode == "I;16B";
        for (var i = 0; i < count; ++i) {
          var value = isBig ? BinaryPrimitives.ReadUInt16BigEndian(samples.AsSpan(i * 2)) : BinaryPrimitives.ReadUInt16LittleEndian(samples.AsSpan(i * 2));
          BinaryPrimitives.WriteUInt16BigEndian(words.AsSpan(i * 2), value);
        }

        return new() { Width = width, Height = height, Format = PixelFormat.Gray16, PixelData = words, Metadata = metadata };
      }

      default: {
        // I and F are numbers, not brightnesses: spread over sixteen bits between the lowest and the highest of the file.
        var (lowest, highest) = file._range ??= _Range(file);
        var words = new byte[count * 2];
        for (var i = 0; i < count; ++i) {
          var value = _Number(samples, i, mode);
          var sample = double.IsNaN(value) || highest <= lowest ? 0 : Math.Round(Math.Clamp((value - lowest) / (highest - lowest), 0, 1) * ushort.MaxValue);
          BinaryPrimitives.WriteUInt16BigEndian(words.AsSpan(i * 2), (ushort)sample);
        }

        entries.Add(new("IM.Lowest", lowest.ToString("R", CultureInfo.InvariantCulture)));
        entries.Add(new("IM.Highest", highest.ToString("R", CultureInfo.InvariantCulture)));
        return new() { Width = width, Height = height, Format = PixelFormat.Gray16, PixelData = words, Metadata = new() { TextEntries = entries } };
      }
    }
  }

  private static double _Number(byte[] samples, int index, string mode) => mode == "I"
    ? BinaryPrimitives.ReadInt32LittleEndian(samples.AsSpan(index * 4))
    : BinaryPrimitives.ReadSingleLittleEndian(samples.AsSpan(index * 4));

  private static (double Lowest, double Highest) _Range(LabEyeImFile file) {
    var lowest = double.PositiveInfinity;
    var highest = double.NegativeInfinity;
    var mode = file.Mode;
    for (var frame = 0; frame < file.FrameCount; ++frame) {
      var samples = Samples(file, frame);
      for (var i = 0; i < samples.Length / 4; ++i) {
        var value = _Number(samples, i, mode);
        if (!double.IsFinite(value))
          continue;

        lowest = Math.Min(lowest, value);
        highest = Math.Max(highest, value);
      }
    }

    return lowest > highest ? (0, 0) : (lowest, highest);
  }

  /// <summary>The table as red, green, blue triples.</summary>
  private static byte[] _Palette(byte[] lut) {
    var palette = new byte[LutSize];
    for (var i = 0; i < 256; ++i) {
      palette[i * 3] = lut[i];
      palette[i * 3 + 1] = lut[i + 256];
      palette[i * 3 + 2] = lut[i + 512];
    }

    return palette;
  }

  /// <summary>Makes a single frame from a picture, in the type Pillow would write the nearest mode as.</summary>
  /// <remarks>
  /// Black and white becomes <c>0 1</c>, grey <c>Greyscale</c>, 16-bit grey <c>L 16</c>, floating-point grey
  /// <c>L 32F</c>, grey with alpha <c>LA</c>, an indexed picture <c>Greyscale</c> with a lookup table (<c>LA</c> with
  /// one where its palette has transparency), colour <c>RGB</c>, and colour with alpha <c>RGBA</c>.
  /// </remarks>
  public static LabEyeImFile FromRawImage(RawImage image) {
    ArgumentNullException.ThrowIfNull(image);
    if (image.Width < 1 || image.Height < 1)
      throw new ArgumentException("An IM file needs a picture of at least one pixel.", nameof(image));

    var (type, lut, frame) = LabEyeImCodec.Encode(image);
    var lines = new List<LabEyeImHeaderLine> {
      new(TypeKey, type),
      new(SizeKey, string.Create(CultureInfo.InvariantCulture, $"{image.Width}*{image.Height}")),
      new(FramesKey, "1"),
    };
    if (lut != null)
      lines.Add(new(LutKey, "1"));

    return new() { HeaderLines = lines, ImageType = type, Width = image.Width, Height = image.Height, Lut = lut, Data = frame };
  }
}
