using System;
using FileFormat.Core;

namespace FileFormat.JpegXt;

/// <summary>A JPEG XT image (ISO/IEC 18477): a legacy JPEG with extension layers in APP11 boxes.</summary>
/// <remarks>
/// Detection is by content only: the file must be a JPEG whose marker segments before the first
/// scan carry an APP11 <c>JP</c> box segment. A plain JPEG, an Ultra HDR JPEG (APP1/APP2 gain map),
/// an MPO, or a legacy JPEG-HDR file (whose <c>HDR_RI</c> or <c>DD</c> APP11 segments are not XT
/// boxes) is left to the JPEG reader, which shows its legacy picture.
/// </remarks>
[FormatDetectionPriority(5)]
[VerifiedBy(ConformanceOracle.None)]
public sealed class JpegXtFile :
  IImageFormatReader<JpegXtFile>, IImageToRawImage<JpegXtFile>, IImageFromRawImage<JpegXtFile>,
  IImageFormatWriter<JpegXtFile>, IImageInfoReader<JpegXtFile> {

  static string IImageFormatMetadata<JpegXtFile>.PrimaryExtension => ".jxt";
  static string[] IImageFormatMetadata<JpegXtFile>.FileExtensions => [".jxt"];
  static JpegXtFile IImageFormatReader<JpegXtFile>.FromSpan(ReadOnlySpan<byte> data) => JpegXtReader.FromSpan(data);
  static byte[] IImageFormatWriter<JpegXtFile>.ToBytes(JpegXtFile file) => JpegXtWriter.ToBytes(file);

  static bool? IImageFormatMetadata<JpegXtFile>.MatchesSignature(ReadOnlySpan<byte> header)
    => JpegXtBoxes.HasExtensionSegment(header) ? true : null;

  static ImageInfo? IImageInfoReader<JpegXtFile>.ReadImageInfo(ReadOnlySpan<byte> header) => JpegXtReader.ReadImageInfo(header);

  public int Width { get; init; }
  public int Height { get; init; }

  /// <summary>One for grey, three for colour, not counting alpha.</summary>
  public int Channels { get; init; } = 3;

  /// <summary>Bits per integer sample, 8 to 16; 16 for half-float samples.</summary>
  public int Bits { get; init; } = 8;

  /// <summary>Whether <see cref="Samples"/> hold IEEE 754 binary16 bit patterns (HDR) rather than integers.</summary>
  public bool IsHalfFloat { get; init; }

  /// <summary>Samples row by row, channels interleaved, at <see cref="Bits"/> bits each.</summary>
  public ushort[] Samples { get; init; } = [];

  /// <summary>Alpha samples, one per pixel at <see cref="AlphaBits"/> bits, or null.</summary>
  public ushort[]? Alpha { get; init; }

  /// <summary>Bits per alpha sample.</summary>
  public int AlphaBits { get; init; } = 8;

  /// <summary>The profile the file's type box names.</summary>
  public JpegXtProfile Profile { get; init; }

  /// <summary>
  /// The alpha composition method (ISO/IEC 18477-9): 0 opaque, 1 regular, 2 premultiplied, 3 matte
  /// removal; -1 without alpha. Samples are as coded; a premultiplied picture is not divided out.
  /// </summary>
  public int AlphaMode { get; init; } = -1;

  /// <summary>
  /// Whether the legacy checksum did not match, so the extension layers were dropped and only the
  /// legacy picture is held: a legacy editor re-encoded the picture after the extension was made.
  /// </summary>
  public bool ExtensionDiscarded { get; init; }

  public static RawImage ToRawImage(JpegXtFile file) {
    ArgumentNullException.ThrowIfNull(file);
    var pixels = file.Width * file.Height;
    var hasAlpha = file.Alpha != null;
    var channels = file.Channels + (hasAlpha ? 1 : 0);

    if (file.IsHalfFloat) {
      var format = (file.Channels, hasAlpha) switch {
        (1, false) => PixelFormat.GrayF16,
        (1, true) => PixelFormat.GrayAlphaF16,
        (_, false) => PixelFormat.RgbF16,
        _ => PixelFormat.RgbaF16,
      };
      var data = new byte[pixels * channels * 2];
      var alphaScale = 1.0f / ((1 << file.AlphaBits) - 1);
      for (var i = 0; i < pixels; ++i) {
        for (var c = 0; c < file.Channels; ++c) {
          var v = file.Samples[i * file.Channels + c];
          var at = (i * channels + c) * 2;
          data[at] = (byte)v;
          data[at + 1] = (byte)(v >> 8);
        }

        if (hasAlpha) {
          var half = BitConverter.HalfToUInt16Bits((Half)(file.Alpha![i] * alphaScale));
          var at = (i * channels + file.Channels) * 2;
          data[at] = (byte)half;
          data[at + 1] = (byte)(half >> 8);
        }
      }

      return new() { Width = file.Width, Height = file.Height, Format = format, PixelData = data };
    }

    if (file.Bits <= 8 && (!hasAlpha || file.AlphaBits <= 8)) {
      var format = (file.Channels, hasAlpha) switch {
        (1, false) => PixelFormat.Gray8,
        (1, true) => PixelFormat.GrayAlpha16,
        (_, false) => PixelFormat.Rgb24,
        _ => PixelFormat.Rgba32,
      };
      var data = new byte[pixels * channels];
      for (var i = 0; i < pixels; ++i) {
        for (var c = 0; c < file.Channels; ++c)
          data[i * channels + c] = (byte)_Widen(file.Samples[i * file.Channels + c], file.Bits, 8);
        if (hasAlpha)
          data[i * channels + file.Channels] = (byte)_Widen(file.Alpha![i], file.AlphaBits, 8);
      }

      return new() { Width = file.Width, Height = file.Height, Format = format, PixelData = data };
    }

    {
      var format = (file.Channels, hasAlpha) switch {
        (1, false) => PixelFormat.Gray16,
        (1, true) => PixelFormat.GrayAlpha32,
        (_, false) => PixelFormat.Rgb48,
        _ => PixelFormat.Rgba64,
      };
      var data = new byte[pixels * channels * 2];
      for (var i = 0; i < pixels; ++i) {
        for (var c = 0; c < file.Channels; ++c)
          _PutBig(data, (i * channels + c) * 2, _Widen(file.Samples[i * file.Channels + c], file.Bits, 16));
        if (hasAlpha)
          _PutBig(data, (i * channels + file.Channels) * 2, _Widen(file.Alpha![i], file.AlphaBits, 16));
      }

      return new() { Width = file.Width, Height = file.Height, Format = format, PixelData = data };
    }
  }

  /// <summary>Takes a picture for writing, keeping its range: half or single floats become half-float HDR, sixteen-bit integers stay sixteen-bit, everything else is coded at eight bits.</summary>
  /// <remarks>Single-precision floats are rounded to half precision, the widest the integer profile carries.</remarks>
  public static JpegXtFile FromRawImage(RawImage image) {
    ArgumentNullException.ThrowIfNull(image);
    var (target, channels, bits, half, alpha) = image.Format switch {
      PixelFormat.GrayF16 or PixelFormat.GrayF32 => (PixelFormat.GrayF16, 1, 16, true, false),
      PixelFormat.GrayAlphaF16 or PixelFormat.GrayAlphaF32 => (PixelFormat.GrayAlphaF16, 1, 16, true, true),
      PixelFormat.RgbF16 or PixelFormat.RgbF32 => (PixelFormat.RgbF16, 3, 16, true, false),
      PixelFormat.RgbaF16 or PixelFormat.RgbaF32 => (PixelFormat.RgbaF16, 3, 16, true, true),
      PixelFormat.Gray16 or PixelFormat.Gray10 => (PixelFormat.Gray16, 1, 16, false, false),
      PixelFormat.GrayAlpha32 => (PixelFormat.GrayAlpha32, 1, 16, false, true),
      PixelFormat.Rgb48 or PixelFormat.Rgb30 => (PixelFormat.Rgb48, 3, 16, false, false),
      PixelFormat.Rgba64 => (PixelFormat.Rgba64, 3, 16, false, true),
      PixelFormat.Gray8 => (PixelFormat.Gray8, 1, 8, false, false),
      PixelFormat.GrayAlpha16 => (PixelFormat.GrayAlpha16, 1, 8, false, true),
      PixelFormat.Rgb24 or PixelFormat.Bgr24 or PixelFormat.Rgb565 => (PixelFormat.Rgb24, 3, 8, false, false),
      _ => (PixelFormat.Rgba32, 3, 8, false, true),
    };

    var converted = image.Format == target ? image : PixelConverter.Convert(image, target);
    var pixels = converted.Width * converted.Height;
    var stride = channels + (alpha ? 1 : 0);
    var samples = new ushort[pixels * channels];
    var alphaSamples = alpha ? new ushort[pixels] : null;
    var src = converted.PixelData;
    for (var i = 0; i < pixels; ++i) {
      for (var c = 0; c < stride; ++c) {
        var at = i * stride + c;
        ushort v;
        if (half)
          v = (ushort)(src[at * 2] | (src[at * 2 + 1] << 8));
        else if (bits == 16)
          v = (ushort)((src[at * 2] << 8) | src[at * 2 + 1]);
        else
          v = src[at];

        if (c < channels)
          samples[i * channels + c] = v;
        else if (half) // Half alpha becomes an eight-bit plane; alpha is coded as integers.
          alphaSamples![i] = (ushort)Math.Clamp((int)Math.Round((float)BitConverter.UInt16BitsToHalf(v) * 255f), 0, 255);
        else
          alphaSamples![i] = v;
      }
    }

    return new() {
      Width = converted.Width, Height = converted.Height, Channels = channels, Bits = bits, IsHalfFloat = half,
      Samples = samples, Alpha = alphaSamples, AlphaBits = half ? 8 : bits, AlphaMode = alpha ? 1 : -1,
      Profile = JpegXtProfile.Lossless,
    };
  }

  /// <summary>Rescales an integer sample by bit replication.</summary>
  private static int _Widen(int v, int from, int to) {
    if (from == to)
      return v;
    if (from > to)
      return v >> (from - to);

    var result = 0;
    var shift = to - from;
    for (; shift > -from; shift -= from)
      result |= shift >= 0 ? v << shift : v >> -shift;
    return result & ((1 << to) - 1);
  }

  private static void _PutBig(byte[] data, int at, int v) {
    data[at] = (byte)(v >> 8);
    data[at + 1] = (byte)v;
  }
}
