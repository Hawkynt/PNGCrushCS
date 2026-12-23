using System;
using System.IO;
using FileFormat.Core;

namespace FileFormat.PgmYuv;

/// <summary>A planar YUV 4:2:0 picture stored as a PGM (P5) whose height is three halves of the picture's.</summary>
/// <remarks>
/// FFmpeg's <c>pgmyuv</c> codec defines the format: the luma rows come first, then each of the
/// following rows holds one row of Cb samples and one row of Cr samples side by side. Nothing in the
/// file says it is not an ordinary greyscale PGM, so it is never claimed by its signature — a
/// <c>P5</c> file belongs to the Netpbm reader, and this one reads only what is handed to it by name.
/// Colour range and matrix are not stored; FFmpeg takes the samples as limited-range BT.601, and so
/// does this.
/// </remarks>
[FormatMimeType("image/x-portable-graymap-yuv")]
[VerifiedBy(ConformanceOracle.FFmpeg)]
public readonly record struct PgmYuvFile : IImageFormatReader<PgmYuvFile>, IImageToRawImage<PgmYuvFile>, IImageFromRawImage<PgmYuvFile>, IImageFormatWriter<PgmYuvFile> {

  static string IImageFormatMetadata<PgmYuvFile>.PrimaryExtension => ".pgmyuv";
  static string[] IImageFormatMetadata<PgmYuvFile>.FileExtensions => [".pgmyuv"];
  static PgmYuvFile IImageFormatReader<PgmYuvFile>.FromSpan(ReadOnlySpan<byte> data) => PgmYuvReader.FromSpan(data);
  static PgmYuvFile IImageFormatReader<PgmYuvFile>.FromFile(FileInfo file) => PgmYuvReader.FromFile(file);
  static byte[] IImageFormatWriter<PgmYuvFile>.ToBytes(PgmYuvFile file) => PgmYuvWriter.ToBytes(file);

  /// <summary>Picture width in pixels; always even.</summary>
  public int Width { get; init; }

  /// <summary>Picture height in pixels, two thirds of the height the PGM header states; always even.</summary>
  public int Height { get; init; }

  /// <summary>The header's maximum sample value, 1 to 65535. Above 255 every sample is two bytes, big-endian.</summary>
  public int MaxValue { get; init; }

  /// <summary>Luma samples as stored, <see cref="Width"/> × <see cref="Height"/>.</summary>
  public ushort[] Y { get; init; }

  /// <summary>Cb samples as stored, half the width and half the height.</summary>
  public ushort[] U { get; init; }

  /// <summary>Cr samples as stored, half the width and half the height.</summary>
  public ushort[] V { get; init; }

  /// <summary>The samples as FFmpeg's decoder hands them out, still YUV.</summary>
  /// <remarks>
  /// A maximum below 256 is taken as eight bits without rescaling, 256–511 as nine and 512–1023 as
  /// ten bits, again as they stand; anything wider is rescaled to sixteen bits with FFmpeg's own
  /// fixed-point factor, so a sample comes out exactly as <c>-pix_fmt yuv420p16le</c> gives it.
  /// </remarks>
  public static RawImage ToRawImage(PgmYuvFile file) {
    var (format, bits) = file.MaxValue switch {
      < 256 => (PixelFormat.Yuv420P8, 8),
      < 512 => (PixelFormat.Yuv420P9, 9),
      < 1024 => (PixelFormat.Yuv420P10, 10),
      _ => (PixelFormat.Yuv420P16, 16),
    };

    var factor = (65535 * 32768 + file.MaxValue / 2) / file.MaxValue;
    var lumaCount = file.Y.Length;
    var chromaCount = file.U.Length;
    var total = lumaCount + chromaCount * 2;
    var bytesPerSample = bits == 8 ? 1 : 2;
    var data = new byte[total * bytesPerSample];
    var at = 0;
    foreach (var plane in (ReadOnlySpan<ushort[]>)[file.Y, file.U, file.V])
      foreach (var sample in plane) {
        var value = bits == 16 ? (int)(((long)sample * factor + 16384) >> 15) : sample;
        if (bytesPerSample == 1)
          data[at++] = (byte)value;
        else {
          data[at++] = (byte)value;
          data[at++] = (byte)(value >> 8);
        }
      }

    return new() {
      Width = file.Width,
      Height = file.Height,
      Format = format,
      PixelData = data,
      ColorInfo = RawImageColorInfo.Bt601Limited,
    };
  }

  /// <summary>Builds a picture from native 4:2:0 samples, or from colour through limited-range BT.601.</summary>
  /// <remarks>
  /// 8-, 9-, 10- and 16-bit 4:2:0 YUV keep their samples and get the maximum FFmpeg would write
  /// for them. Anything else is converted to RGB first and then to eight-bit YUV with the BT.601
  /// matrix at limited range — what FFmpeg assumes on reading — each chroma sample the mean of its
  /// two by two block. Odd sizes are refused, as FFmpeg's encoder refuses them.
  /// </remarks>
  public static PgmYuvFile FromRawImage(RawImage image) {
    ArgumentNullException.ThrowIfNull(image);
    if ((image.Width & 1) != 0 || (image.Height & 1) != 0 || image.Width <= 0 || image.Height <= 0)
      throw new ArgumentException($"PGMYUV needs an even width and height, not {image.Width} x {image.Height}.", nameof(image));

    var width = image.Width;
    var height = image.Height;
    var lumaCount = width * height;
    var chromaCount = lumaCount / 4;
    var maxValue = image.Format switch {
      PixelFormat.Yuv420P8 => 255,
      PixelFormat.Yuv420P9 => 511,
      PixelFormat.Yuv420P10 => 1023,
      PixelFormat.Yuv420P16 => 65535,
      _ => 0,
    };

    if (maxValue != 0) {
      var bytes = maxValue == 255 ? 1 : 2;
      if (image.PixelData.Length < (lumaCount + chromaCount * 2) * bytes)
        throw new ArgumentException("The YUV picture carries fewer samples than its size needs.", nameof(image));

      ushort[] Plane(int first, int count) {
        var plane = new ushort[count];
        for (var i = 0; i < count; ++i)
          plane[i] = bytes == 1
            ? image.PixelData[first + i]
            : (ushort)(image.PixelData[(first + i) * 2] | image.PixelData[(first + i) * 2 + 1] << 8);
        return plane;
      }

      return new() {
        Width = width, Height = height, MaxValue = maxValue,
        Y = Plane(0, lumaCount), U = Plane(lumaCount, chromaCount), V = Plane(lumaCount + chromaCount, chromaCount),
      };
    }

    var rgb = PixelConverter.Convert(image, PixelFormat.Rgb24).PixelData;
    var y = new ushort[lumaCount];
    var u = new ushort[chromaCount];
    var v = new ushort[chromaCount];
    for (var i = 0; i < lumaCount; ++i)
      y[i] = (ushort)_Limit(16 + (65.481 * rgb[i * 3] + 128.553 * rgb[i * 3 + 1] + 24.966 * rgb[i * 3 + 2]) / 255);

    var chromaWidth = width / 2;
    for (var cy = 0; cy < height / 2; ++cy)
    for (var cx = 0; cx < chromaWidth; ++cx) {
      double r = 0, g = 0, b = 0;
      for (var dy = 0; dy < 2; ++dy)
      for (var dx = 0; dx < 2; ++dx) {
        var p = ((cy * 2 + dy) * width + cx * 2 + dx) * 3;
        r += rgb[p];
        g += rgb[p + 1];
        b += rgb[p + 2];
      }

      r /= 4;
      g /= 4;
      b /= 4;
      u[cy * chromaWidth + cx] = (ushort)_Limit(128 + (-37.797 * r - 74.203 * g + 112.0 * b) / 255);
      v[cy * chromaWidth + cx] = (ushort)_Limit(128 + (112.0 * r - 93.786 * g - 18.214 * b) / 255);
    }

    return new() { Width = width, Height = height, MaxValue = 255, Y = y, U = u, V = v };
  }

  private static int _Limit(double value) => (int)Math.Clamp(Math.Round(value), 0, 255);
}
