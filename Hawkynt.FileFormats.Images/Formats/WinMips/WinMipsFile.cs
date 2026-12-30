using System;
using System.Buffers.Binary;
using System.Text;
using FileFormat.Core;

namespace FileFormat.WinMips;

/// <summary>A WinMiPS or IRIS picture (.pic): the astronomy format of Christian Buil's programs.</summary>
/// <remarks>
/// A header of 290 bytes says how large the picture is, how it was binned, when it was taken and between which values
/// to show it; one or three planes of unsigned 16-bit samples follow, the first row at the bottom as in FITS. See SPEC.md.
/// </remarks>
[FormatMagicBytes([0xFC, 0x31, 0x22, 0x01])]
public sealed class WinMipsFile :
  IImageFormatReader<WinMipsFile>, IImageToRawImage<WinMipsFile>, IImageFromRawImage<WinMipsFile>,
  IImageFormatWriter<WinMipsFile>, IImageInfoReader<WinMipsFile> {

  /// <summary>How long the header is.</summary>
  public const int HeaderSize = 290;

  internal const uint Magic = 0x012231FC;

  static string IImageFormatMetadata<WinMipsFile>.PrimaryExtension => ".pic";
  static string[] IImageFormatMetadata<WinMipsFile>.FileExtensions => [".pic"];
  static WinMipsFile IImageFormatReader<WinMipsFile>.FromSpan(ReadOnlySpan<byte> data) => WinMipsReader.FromSpan(data);
  static byte[] IImageFormatWriter<WinMipsFile>.ToBytes(WinMipsFile file) => WinMipsWriter.ToBytes(file);

  /// <summary>How many pixels a row has.</summary>
  public int Width { get; init; }

  /// <summary>How many rows there are.</summary>
  public int Height { get; init; }

  /// <summary>1 for grey, 3 for RGB.</summary>
  public int Planes { get; init; } = 1;

  /// <summary>The window the picture was taken from: x1, y1, x2, y2.</summary>
  public (ushort X1, ushort Y1, ushort X2, ushort Y2) Window { get; init; }

  /// <summary>How many pixels of the sensor were binned across.</summary>
  public ushort BinningX { get; init; } = 1;

  /// <summary>How many pixels of the sensor were binned down.</summary>
  public ushort BinningY { get; init; } = 1;

  /// <summary>The date of the observation as the file has it, up to 10 characters.</summary>
  public string Date { get; init; } = string.Empty;

  /// <summary>The time of the observation as the file has it, up to 12 characters.</summary>
  public string Time { get; init; } = string.Empty;

  /// <summary>The value shown as white.</summary>
  public ushort High { get; init; }

  /// <summary>The value shown as black.</summary>
  public ushort Low { get; init; }

  /// <summary>The samples as the file has them: unsigned 16-bit little-endian, plane after plane, the bottom row first.</summary>
  public byte[] Samples { get; init; } = [];

  /// <summary>The header as read, kept for the bytes whose meaning is not known; <c>null</c> for a new file.</summary>
  public byte[]? Header { get; init; }

  /// <summary>The value of a sample, rows counted from the top.</summary>
  public ushort Sample(int x, int y, int plane) {
    ArgumentOutOfRangeException.ThrowIfNegative(x);
    ArgumentOutOfRangeException.ThrowIfNegative(y);
    ArgumentOutOfRangeException.ThrowIfNegative(plane);
    ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(x, this.Width);
    ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(y, this.Height);
    ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(plane, this.Planes);
    var index = ((long)plane * this.Height + (this.Height - 1 - y)) * this.Width + x;
    return BinaryPrimitives.ReadUInt16LittleEndian(this.Samples.AsSpan(checked((int)(index * 2))));
  }

  public static ImageInfo? ReadImageInfo(ReadOnlySpan<byte> header) {
    if (header.Length < HeaderSize || BinaryPrimitives.ReadUInt32LittleEndian(header) != Magic)
      return null;

    var planes = BinaryPrimitives.ReadUInt16LittleEndian(header[92..]);
    return new ImageInfo(BinaryPrimitives.ReadUInt16LittleEndian(header[68..]), BinaryPrimitives.ReadUInt16LittleEndian(header[70..]),
      16 * planes, planes == 3 ? "RGB" : "Grayscale");
  }

  public static RawImage ToRawImage(WinMipsFile file) {
    ArgumentNullException.ThrowIfNull(file);
    var (width, height, planes) = (file.Width, file.Height, file.Planes);
    var pixels = new byte[checked(width * height * planes * 2)];
    var isSpread = file.High > file.Low;
    for (var plane = 0; plane < planes; ++plane)
      for (var y = 0; y < height; ++y)
        for (var x = 0; x < width; ++x) {
          int value = file.Sample(x, y, plane);
          var word = isSpread ? Math.Clamp(Math.Round((value - file.Low) * 65535.0 / (file.High - file.Low)), 0, 65535) : value;
          BinaryPrimitives.WriteUInt16BigEndian(pixels.AsSpan(((y * width + x) * planes + plane) * 2), (ushort)word);
        }

    return new() {
      Width = width,
      Height = height,
      Format = planes == 3 ? PixelFormat.Rgb48 : PixelFormat.Gray16,
      PixelData = pixels,
    };
  }

  /// <summary>Makes a file of a picture: grey as one plane, anything else as three.</summary>
  /// <remarks>
  /// Samples are written as they are, with thresholds 0 and 255 for 8-bit pictures and 0 and 65535 for deeper ones,
  /// so the picture comes back unchanged. Transparency is dropped.
  /// </remarks>
  public static WinMipsFile FromRawImage(RawImage image) {
    ArgumentNullException.ThrowIfNull(image);
    if (image.Width is < 1 or > ushort.MaxValue || image.Height is < 1 or > ushort.MaxValue)
      throw new ArgumentException("A PIC picture is 1 to 65535 pixels wide and high.", nameof(image));

    var isGrey = image.Format is PixelFormat.Gray8 or PixelFormat.Gray16 or PixelFormat.GrayAlpha16 or PixelFormat.GrayAlpha32
      or PixelFormat.GrayF16 or PixelFormat.GrayF32 or PixelFormat.GrayAlphaF16 or PixelFormat.GrayAlphaF32 or PixelFormat.Gray10;
    var planes = isGrey ? 1 : 3;
    var isDeep = image.IsFloatingPoint || RawPixelFormats.Get(image.Format).ComponentBitDepth > 8 && !image.IsIndexed;
    var (width, height) = (image.Width, image.Height);
    var source = isDeep
      ? image.EnsureFormat(isGrey ? PixelFormat.Gray16 : PixelFormat.Rgb48).PixelData
      : image.EnsureFormat(isGrey ? PixelFormat.Gray8 : PixelFormat.Rgb24).PixelData;

    var samples = new byte[checked(width * height * planes * 2)];
    for (var plane = 0; plane < planes; ++plane)
      for (var y = 0; y < height; ++y)
        for (var x = 0; x < width; ++x) {
          var at = (y * width + x) * planes + plane;
          var value = isDeep ? BinaryPrimitives.ReadUInt16BigEndian(source.AsSpan(at * 2)) : source[at];
          var target = ((plane * height + (height - 1 - y)) * width + x) * 2;
          BinaryPrimitives.WriteUInt16LittleEndian(samples.AsSpan(target), (ushort)value);
        }

    return new() {
      Width = width,
      Height = height,
      Planes = planes,
      High = isDeep ? ushort.MaxValue : byte.MaxValue,
      Samples = samples,
    };
  }

  internal static string _Text(ReadOnlySpan<byte> data) {
    var end = data.IndexOf((byte)0);
    return Encoding.Latin1.GetString(end < 0 ? data : data[..end]);
  }
}
