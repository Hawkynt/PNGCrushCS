using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using FileFormat.Core;

namespace FileFormat.Hips;

/// <summary>A HIPS image sequence (HIPS-1 or HIPS-2): a text header and frames of raw samples.</summary>
/// <remarks>
/// HIPS-1 byte frames follow Netpbm's <c>hipstopgm.c</c> (permissive notice); the rest of HIPS-1, HIPS-2 and the
/// pixel formats follow a description derived from Michael Landy's HIPS-2 sources as NASA QuIP carries them, whose
/// code was not taken. See SPEC.md beside this file.
/// <para/>
/// Each frame is an image of its own. <see cref="Data"/> holds every frame as the file has it.
/// </remarks>
public sealed class HipsFile
  : IImageFormatReader<HipsFile>, IImageToRawImage<HipsFile>, IImageFromRawImage<HipsFile>,
    IImageFormatWriter<HipsFile>, IImageInfoReader<HipsFile>, IMultiImageFileFormat<HipsFile> {

  private (double Lowest, double Highest)? _range;

  static string IImageFormatMetadata<HipsFile>.PrimaryExtension => ".hips";
  static string[] IImageFormatMetadata<HipsFile>.FileExtensions => [".hips", ".hips1", ".hips2"];
  static HipsFile IImageFormatReader<HipsFile>.FromSpan(ReadOnlySpan<byte> data) => HipsReader.FromSpan(data);
  static byte[] IImageFormatWriter<HipsFile>.ToBytes(HipsFile file) => HipsWriter.ToBytes(file);

  /// <summary>HIPS-2 opens with the line <c>HIPS</c>; HIPS-1 has no signature.</summary>
  public static bool? MatchesSignature(ReadOnlySpan<byte> header) => header.StartsWith("HIPS\n"u8) ? true : null;

  /// <summary>Whether the header is HIPS-2 rather than HIPS-1.</summary>
  public bool IsHips2 { get; init; }

  /// <summary>Who or what made the sequence.</summary>
  public string OriginalName { get; init; } = "";

  /// <summary>The sequence's name.</summary>
  public string SequenceName { get; init; } = "";

  /// <summary>When the sequence was made, as text.</summary>
  public string OriginalDate { get; init; } = "";

  /// <summary>How many frames follow, colour planes included.</summary>
  public int FrameCount { get; init; } = 1;

  /// <summary>Pixels a row of a stored frame.</summary>
  public int Width { get; init; }

  /// <summary>Rows a stored frame.</summary>
  public int Height { get; init; }

  /// <summary>The region of interest: rows, columns, first row and first column. HIPS-1 has the whole frame.</summary>
  public (int Rows, int Columns, int FirstRow, int FirstColumn) Region { get; init; }

  /// <summary>The bits a pixel HIPS-1 states; HIPS-2 does not state it.</summary>
  public int BitsPerPixel { get; init; } = 8;

  /// <summary>What the samples are.</summary>
  public HipsPixelFormat PixelFormat { get; init; }

  /// <summary>How many colour planes the frames make up (HIPS-2).</summary>
  public int ColorCount { get; init; } = 1;

  /// <summary>What was done to the sequence, as the header has it.</summary>
  public string History { get; init; } = "";

  /// <summary>A description of the sequence, as the header has it.</summary>
  public string Description { get; init; } = "";

  /// <summary>The extended parameters of a HIPS-2 header.</summary>
  public IReadOnlyList<HipsParameter> Parameters { get; init; } = [];

  /// <summary>Whether the multi-byte samples are big-endian; see SPEC.md on how that is decided.</summary>
  public bool IsBigEndian { get; init; }

  /// <summary>Every frame as the file has it.</summary>
  public byte[] Data { get; init; } = [];

  /// <summary>What follows the last frame, kept as it is.</summary>
  public byte[] TrailingData { get; init; } = [];

  /// <summary>Bytes a pixel, or 0 for packed bits.</summary>
  public static int BytesPerPixel(HipsPixelFormat format) => format switch {
    HipsPixelFormat.Byte or HipsPixelFormat.SignedByte => 1,
    HipsPixelFormat.Short or HipsPixelFormat.UnsignedShort => 2,
    HipsPixelFormat.Rgb or HipsPixelFormat.Bgr => 3,
    HipsPixelFormat.Complex or HipsPixelFormat.Double => 8,
    HipsPixelFormat.DoubleComplex => 16,
    HipsPixelFormat.PackedMsbFirst or HipsPixelFormat.PackedLsbFirst => 0,
    _ => 4,
  };

  /// <summary>Bytes a stored frame.</summary>
  public static long FrameBytes(HipsPixelFormat format, int width, int height) => format is HipsPixelFormat.PackedMsbFirst or HipsPixelFormat.PackedLsbFirst
    ? (width + 7L) / 8 * height
    : (long)width * height * BytesPerPixel(format);

  public static ImageInfo? ReadImageInfo(ReadOnlySpan<byte> header) {
    if (!HipsReader.TryParseHeader(header, out var file, out _, out _))
      return null;

    var (bits, mode) = file.PixelFormat switch {
      HipsPixelFormat.Byte or HipsPixelFormat.PackedMsbFirst or HipsPixelFormat.PackedLsbFirst => (8, "Grayscale"),
      HipsPixelFormat.Rgb or HipsPixelFormat.Rgbz or HipsPixelFormat.Zrgb or HipsPixelFormat.Bgr or HipsPixelFormat.Bgrz or HipsPixelFormat.Zbgr => (24, "RGB"),
      _ => (16, "Grayscale"),
    };
    return new(file.Width, file.Height, bits, mode, "None", file.FrameCount);
  }

  public static int ImageCount(HipsFile file) {
    ArgumentNullException.ThrowIfNull(file);
    return file.FrameCount;
  }

  public static RawImage ToRawImage(HipsFile file) => ToRawImage(file, 0);

  public static RawImage ToRawImage(HipsFile file, int index) {
    ArgumentNullException.ThrowIfNull(file);
    ArgumentOutOfRangeException.ThrowIfNegative(index);
    ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(index, file.FrameCount);

    var (width, height) = (file.Width, file.Height);
    var count = width * height;
    var size = FrameBytes(file.PixelFormat, width, height);
    var frame = file.Data.AsSpan((int)(index * size), (int)size);
    switch (file.PixelFormat) {
      case HipsPixelFormat.Byte:
        return new() { Width = width, Height = height, Format = FileFormat.Core.PixelFormat.Gray8, PixelData = frame.ToArray() };

      case HipsPixelFormat.PackedMsbFirst or HipsPixelFormat.PackedLsbFirst: {
        var rowBytes = (width + 7) / 8;
        var greys = new byte[count];
        var isMsb = file.PixelFormat == HipsPixelFormat.PackedMsbFirst;
        for (var y = 0; y < height; ++y)
          for (var x = 0; x < width; ++x) {
            var bits = frame[y * rowBytes + (x >> 3)];
            var bit = isMsb ? bits >> (7 - (x & 7)) : bits >> (x & 7);
            greys[y * width + x] = (bit & 1) != 0 ? (byte)255 : (byte)0;
          }

        return new() { Width = width, Height = height, Format = FileFormat.Core.PixelFormat.Gray8, PixelData = greys };
      }

      case HipsPixelFormat.UnsignedShort: {
        var words = new byte[count * 2];
        for (var i = 0; i < count; ++i)
          BinaryPrimitives.WriteUInt16BigEndian(words.AsSpan(i * 2), file.IsBigEndian ? BinaryPrimitives.ReadUInt16BigEndian(frame[(i * 2)..]) : BinaryPrimitives.ReadUInt16LittleEndian(frame[(i * 2)..]));

        return new() { Width = width, Height = height, Format = FileFormat.Core.PixelFormat.Gray16, PixelData = words };
      }

      case HipsPixelFormat.Rgb or HipsPixelFormat.Rgbz or HipsPixelFormat.Zrgb or HipsPixelFormat.Bgr or HipsPixelFormat.Bgrz or HipsPixelFormat.Zbgr: {
        var step = BytesPerPixel(file.PixelFormat);
        var (r, g, b) = file.PixelFormat switch {
          HipsPixelFormat.Rgb or HipsPixelFormat.Rgbz => (0, 1, 2),
          HipsPixelFormat.Zrgb => (1, 2, 3),
          HipsPixelFormat.Bgr or HipsPixelFormat.Bgrz => (2, 1, 0),
          _ => (3, 2, 1),
        };
        var rgb = new byte[count * 3];
        for (var i = 0; i < count; ++i) {
          rgb[i * 3] = frame[i * step + r];
          rgb[i * 3 + 1] = frame[i * step + g];
          rgb[i * 3 + 2] = frame[i * step + b];
        }

        return new() { Width = width, Height = height, Format = FileFormat.Core.PixelFormat.Rgb24, PixelData = rgb };
      }

      default: {
        // Numbers, not brightnesses: spread over sixteen bits between the lowest and the highest of the whole file.
        var (lowest, highest) = file._range ??= _Range(file);
        var words = new byte[count * 2];
        for (var i = 0; i < count; ++i) {
          var value = Value(file, frame, i);
          var sample = double.IsNaN(value) || highest <= lowest ? 0 : Math.Round(Math.Clamp((value - lowest) / (highest - lowest), 0, 1) * ushort.MaxValue);
          BinaryPrimitives.WriteUInt16BigEndian(words.AsSpan(i * 2), (ushort)sample);
        }

        return new() {
          Width = width, Height = height, Format = FileFormat.Core.PixelFormat.Gray16, PixelData = words,
          Metadata = new() {
            TextEntries = [
              new("HIPS.Lowest", lowest.ToString("R", CultureInfo.InvariantCulture)),
              new("HIPS.Highest", highest.ToString("R", CultureInfo.InvariantCulture)),
            ],
          },
        };
      }
    }
  }

  /// <summary>The number a pixel of a frame holds; of a complex one its magnitude.</summary>
  public static double Value(HipsFile file, ReadOnlySpan<byte> frame, int index) {
    var big = file.IsBigEndian;
    var size = BytesPerPixel(file.PixelFormat);
    var at = frame[(index * size)..];
    return file.PixelFormat switch {
      HipsPixelFormat.Byte => at[0],
      HipsPixelFormat.SignedByte => (sbyte)at[0],
      HipsPixelFormat.Short => big ? BinaryPrimitives.ReadInt16BigEndian(at) : BinaryPrimitives.ReadInt16LittleEndian(at),
      HipsPixelFormat.UnsignedShort => big ? BinaryPrimitives.ReadUInt16BigEndian(at) : BinaryPrimitives.ReadUInt16LittleEndian(at),
      HipsPixelFormat.Int => big ? BinaryPrimitives.ReadInt32BigEndian(at) : BinaryPrimitives.ReadInt32LittleEndian(at),
      HipsPixelFormat.UnsignedInt => big ? BinaryPrimitives.ReadUInt32BigEndian(at) : BinaryPrimitives.ReadUInt32LittleEndian(at),
      HipsPixelFormat.Float => _Single(at, big),
      HipsPixelFormat.Complex => double.Hypot(_Single(at, big), _Single(at[4..], big)),
      HipsPixelFormat.Double => _Double(at, big),
      HipsPixelFormat.DoubleComplex => double.Hypot(_Double(at, big), _Double(at[8..], big)),
      _ => throw new NotSupportedException($"HIPS pixel format {file.PixelFormat} holds no single number."),
    };
  }

  private static double _Single(ReadOnlySpan<byte> at, bool big) => big ? BinaryPrimitives.ReadSingleBigEndian(at) : BinaryPrimitives.ReadSingleLittleEndian(at);

  private static double _Double(ReadOnlySpan<byte> at, bool big) => big ? BinaryPrimitives.ReadDoubleBigEndian(at) : BinaryPrimitives.ReadDoubleLittleEndian(at);

  private static (double Lowest, double Highest) _Range(HipsFile file) {
    var lowest = double.PositiveInfinity;
    var highest = double.NegativeInfinity;
    var count = file.Width * file.Height;
    var size = (int)FrameBytes(file.PixelFormat, file.Width, file.Height);
    for (var frame = 0; frame < file.FrameCount; ++frame) {
      var samples = file.Data.AsSpan(frame * size, size);
      for (var i = 0; i < count; ++i) {
        var value = Value(file, samples, i);
        if (!double.IsFinite(value))
          continue;

        lowest = Math.Min(lowest, value);
        highest = Math.Max(highest, value);
      }
    }

    return lowest > highest ? (0, 0) : (lowest, highest);
  }

  /// <summary>A sequence of one frame from a picture.</summary>
  /// <remarks>
  /// Grey becomes bytes, black and white packed bits, 16-bit grey unsigned shorts, floating-point grey floats and
  /// colour RGB. Unsigned shorts and RGB need HIPS-2; the rest is written as HIPS-1, which <c>hipstopgm</c> reads.
  /// </remarks>
  public static HipsFile FromRawImage(RawImage image) {
    ArgumentNullException.ThrowIfNull(image);
    if (image.Width < 1 || image.Height < 1)
      throw new ArgumentException("A HIPS sequence needs a picture of at least one pixel.", nameof(image));

    var (width, height) = (image.Width, image.Height);
    var count = width * height;
    HipsPixelFormat format;
    byte[] data;
    if (image.IsIndexed && image.Palette is { } palette && image.PaletteCount <= 2 && _IsBlackAndWhite(palette, image.PaletteCount) && !image.HasAlpha) {
      format = HipsPixelFormat.PackedMsbFirst;
      var indices = image.EnsureFormat(FileFormat.Core.PixelFormat.Indexed8).PixelData;
      var rowBytes = (width + 7) / 8;
      data = new byte[rowBytes * height];
      for (var y = 0; y < height; ++y)
        for (var x = 0; x < width; ++x)
          if (palette[indices[y * width + x] * 3] == 255)
            data[y * rowBytes + (x >> 3)] |= (byte)(0x80 >> (x & 7));
    } else if (image.Format is FileFormat.Core.PixelFormat.GrayF16 or FileFormat.Core.PixelFormat.GrayF32) {
      format = HipsPixelFormat.Float;
      data = image.EnsureFormat(FileFormat.Core.PixelFormat.GrayF32).PixelData[..(count * 4)];
    } else if (image.Format is FileFormat.Core.PixelFormat.Gray16 or FileFormat.Core.PixelFormat.Gray10) {
      format = HipsPixelFormat.UnsignedShort;
      var words = image.EnsureFormat(FileFormat.Core.PixelFormat.Gray16).PixelData;
      data = new byte[count * 2];
      for (var i = 0; i < count; ++i)
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(i * 2), BinaryPrimitives.ReadUInt16BigEndian(words.AsSpan(i * 2)));
    } else if (image.Format == FileFormat.Core.PixelFormat.Gray8 || image.IsIndexed && image.Palette is { } grey && _IsGrey(grey, image.PaletteCount)) {
      format = HipsPixelFormat.Byte;
      data = image.EnsureFormat(FileFormat.Core.PixelFormat.Gray8).PixelData[..count];
    } else {
      format = HipsPixelFormat.Rgb;
      data = image.EnsureFormat(FileFormat.Core.PixelFormat.Rgb24).PixelData[..(count * 3)];
    }

    return new() {
      IsHips2 = format is not (HipsPixelFormat.Byte or HipsPixelFormat.Float or HipsPixelFormat.PackedMsbFirst),
      Width = width, Height = height, Region = (height, width, 0, 0), PixelFormat = format,
      BitsPerPixel = format switch { HipsPixelFormat.PackedMsbFirst => 1, HipsPixelFormat.Float => 32, HipsPixelFormat.UnsignedShort => 16, HipsPixelFormat.Rgb => 24, _ => 8 },
      Data = data,
    };
  }

  private static bool _IsBlackAndWhite(byte[] palette, int colors) {
    for (var i = 0; i < colors; ++i) {
      int r = palette[i * 3], g = palette[i * 3 + 1], b = palette[i * 3 + 2];
      if (!((r | g | b) == 0 || (r & g & b) == 255))
        return false;
    }

    return true;
  }

  private static bool _IsGrey(byte[] palette, int colors) {
    for (var i = 0; i < colors; ++i)
      if (palette[i * 3] != palette[i * 3 + 1] || palette[i * 3] != palette[i * 3 + 2])
        return false;

    return true;
  }
}
