using System;
using System.Buffers.Binary;
using FileFormat.Core;

namespace FileFormat.TkImgRaw;

/// <summary>A TkImg RAW file: the raw format of TkImg's <c>img::raw</c> photo handler for Tcl/Tk.</summary>
/// <remarks>
/// Seven text lines say how large the picture is, how many channels it has (grey, grey and alpha, RGB or RGBA), in
/// which byte and row order and of which type its samples are; the samples follow as they lie in memory. See SPEC.md.
/// <para/>
/// Bytes are shown as they are and so are 16-bit samples. Whole numbers of 32 bits and floating-point numbers are
/// measurements more than brightnesses, so each channel is spread over 16 bits between its lowest and highest value,
/// as TkImg's own default <c>-map minmax</c> spreads it over 8. <see cref="Samples"/> always holds the numbers.
/// </remarks>
[FormatMagicBytes([0x4D, 0x61, 0x67, 0x69, 0x63, 0x3D, 0x52, 0x41, 0x57])]
public sealed class TkImgRawFile :
  IImageFormatReader<TkImgRawFile>, IImageToRawImage<TkImgRawFile>, IImageFromRawImage<TkImgRawFile>,
  IImageFormatWriter<TkImgRawFile>, IImageInfoReader<TkImgRawFile> {

  static string IImageFormatMetadata<TkImgRawFile>.PrimaryExtension => ".raw";
  static string[] IImageFormatMetadata<TkImgRawFile>.FileExtensions => [".raw"];
  static TkImgRawFile IImageFormatReader<TkImgRawFile>.FromSpan(ReadOnlySpan<byte> data) => TkImgRawReader.FromSpan(data);
  static byte[] IImageFormatWriter<TkImgRawFile>.ToBytes(TkImgRawFile file) => TkImgRawWriter.ToBytes(file);

  /// <summary>Claims the bytes only when all seven header lines can be read.</summary>
  static bool? IImageFormatMetadata<TkImgRawFile>.MatchesSignature(ReadOnlySpan<byte> header) => TkImgRawReader.Claims(header);

  /// <summary>How many pixels a row has.</summary>
  public int Width { get; init; }

  /// <summary>How many rows there are.</summary>
  public int Height { get; init; }

  /// <summary>1 grey, 2 grey and alpha, 3 RGB, 4 RGBA.</summary>
  public int Channels { get; init; } = 1;

  /// <summary>What a sample is.</summary>
  public TkImgRawPixelType PixelType { get; init; } = TkImgRawPixelType.Byte;

  /// <summary>Whether the samples are big-endian (<c>Motorola</c>) rather than little-endian (<c>Intel</c>).</summary>
  public bool IsBigEndian { get; init; }

  /// <summary>Whether the first row of <see cref="Samples"/> is the bottom one (<c>BottomUp</c>).</summary>
  public bool IsBottomUp { get; init; }

  /// <summary>The samples as the file has them: in its byte order and its row order, the channels of a pixel together.</summary>
  public byte[] Samples { get; init; } = [];

  /// <summary>How many bytes a sample of a type takes.</summary>
  public static int BytesPerSample(TkImgRawPixelType type) => type switch {
    TkImgRawPixelType.Double => 8,
    TkImgRawPixelType.Float or TkImgRawPixelType.Int => 4,
    TkImgRawPixelType.Short => 2,
    _ => 1,
  };

  /// <summary>The number a sample holds, rows counted from the top.</summary>
  public double Sample(int x, int y, int channel) {
    ArgumentOutOfRangeException.ThrowIfNegative(x);
    ArgumentOutOfRangeException.ThrowIfNegative(y);
    ArgumentOutOfRangeException.ThrowIfNegative(channel);
    ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(x, this.Width);
    ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(y, this.Height);
    ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(channel, this.Channels);
    var row = this.IsBottomUp ? this.Height - 1 - y : y;
    return this._Value(((long)row * this.Width + x) * this.Channels + channel);
  }

  /// <summary>The number of the sample at a place in <see cref="Samples"/>, counted in samples.</summary>
  private double _Value(long index) {
    var size = BytesPerSample(this.PixelType);
    var at = this.Samples.AsSpan(checked((int)(index * size)), size);
    var big = this.IsBigEndian;
    return this.PixelType switch {
      TkImgRawPixelType.Double => big ? BinaryPrimitives.ReadDoubleBigEndian(at) : BinaryPrimitives.ReadDoubleLittleEndian(at),
      TkImgRawPixelType.Float => big ? BinaryPrimitives.ReadSingleBigEndian(at) : BinaryPrimitives.ReadSingleLittleEndian(at),
      TkImgRawPixelType.Int => big ? BinaryPrimitives.ReadUInt32BigEndian(at) : BinaryPrimitives.ReadUInt32LittleEndian(at),
      TkImgRawPixelType.Short => big ? BinaryPrimitives.ReadUInt16BigEndian(at) : BinaryPrimitives.ReadUInt16LittleEndian(at),
      _ => at[0],
    };
  }

  public static ImageInfo? ReadImageInfo(ReadOnlySpan<byte> header) {
    if (TkImgRawReader.ReadHeader(header, out _) is not { } parsed)
      return null;

    var colorMode = parsed.Channels switch { 1 => "Grayscale", 2 => "GrayscaleAlpha", 3 => "RGB", _ => "RGBA" };
    var bits = parsed.Type == TkImgRawPixelType.Byte ? 8 : 16;
    return new ImageInfo(parsed.Width, parsed.Height, bits * parsed.Channels, colorMode);
  }

  public static RawImage ToRawImage(TkImgRawFile file) {
    ArgumentNullException.ThrowIfNull(file);
    var channels = file.Channels;
    var count = checked(file.Width * file.Height);
    var isByte = file.PixelType == TkImgRawPixelType.Byte;
    var pixels = new byte[checked(count * channels * (isByte ? 1 : 2))];

    // Where a channel lies and how wide it is, for the numbers that have to be spread.
    var lowest = new double[channels];
    var highest = new double[channels];
    var isSpread = file.PixelType is TkImgRawPixelType.Int or TkImgRawPixelType.Float or TkImgRawPixelType.Double;
    if (isSpread) {
      lowest.AsSpan().Fill(double.PositiveInfinity);
      highest.AsSpan().Fill(double.NegativeInfinity);
      for (long i = 0; i < (long)count * channels; ++i) {
        var value = file._Value(i);
        if (!double.IsFinite(value))
          continue;

        var c = (int)(i % channels);
        lowest[c] = Math.Min(lowest[c], value);
        highest[c] = Math.Max(highest[c], value);
      }
    }

    var rowSamples = file.Width * channels;
    for (var y = 0; y < file.Height; ++y) {
      var source = (long)(file.IsBottomUp ? file.Height - 1 - y : y) * rowSamples;
      var target = y * rowSamples;
      for (var s = 0; s < rowSamples; ++s) {
        var value = file._Value(source + s);
        if (isByte)
          pixels[target + s] = (byte)value;
        else {
          ushort word;
          if (!isSpread)
            word = (ushort)value;
          else {
            var c = s % channels;
            word = !double.IsFinite(value) || highest[c] <= lowest[c] ? (ushort)0
              : (ushort)Math.Round(Math.Clamp((value - lowest[c]) / (highest[c] - lowest[c]), 0, 1) * ushort.MaxValue);
          }

          BinaryPrimitives.WriteUInt16BigEndian(pixels.AsSpan((target + s) * 2), word);
        }
      }
    }

    return new() {
      Width = file.Width,
      Height = file.Height,
      Format = (channels, isByte) switch {
        (1, true) => PixelFormat.Gray8,
        (2, true) => PixelFormat.GrayAlpha16,
        (3, true) => PixelFormat.Rgb24,
        (_, true) => PixelFormat.Rgba32,
        (1, false) => PixelFormat.Gray16,
        (2, false) => PixelFormat.GrayAlpha32,
        (3, false) => PixelFormat.Rgb48,
        _ => PixelFormat.Rgba64,
      },
      PixelData = pixels,
    };
  }

  /// <summary>Makes a top-down, little-endian file of a picture.</summary>
  /// <remarks>
  /// Eight bits a sample become <c>byte</c>, more <c>short</c>, floating-point samples <c>float</c>; grey, grey and
  /// alpha, RGB and RGBA keep their channels, anything else becomes RGB or, with transparency, RGBA.
  /// </remarks>
  public static TkImgRawFile FromRawImage(RawImage image) {
    ArgumentNullException.ThrowIfNull(image);
    if (image.Width < 1 || image.Height < 1)
      throw new ArgumentException("A TkImg RAW file needs a picture of at least one pixel.", nameof(image));

    var info = RawPixelFormats.Get(image.Format);
    var isGrey = image.Format is PixelFormat.Gray8 or PixelFormat.Gray16 or PixelFormat.GrayAlpha16 or PixelFormat.GrayAlpha32
      or PixelFormat.GrayF16 or PixelFormat.GrayF32 or PixelFormat.GrayAlphaF16 or PixelFormat.GrayAlphaF32
      or PixelFormat.Gray10;
    var hasAlpha = image.HasAlpha;
    var channels = (isGrey ? 1 : 3) + (hasAlpha ? 1 : 0);

    if (image.IsFloatingPoint) {
      var target = channels switch { 1 => PixelFormat.GrayF32, 2 => PixelFormat.GrayAlphaF32, 3 => PixelFormat.RgbF32, _ => PixelFormat.RgbaF32 };
      var floats = image.EnsureFormat(target).PixelData;
      return _File(image, channels, TkImgRawPixelType.Float, floats[..checked(image.Width * image.Height * channels * 4)]);
    }

    if (info.ComponentBitDepth > 8 && !image.IsIndexed) {
      var target = channels switch { 1 => PixelFormat.Gray16, 2 => PixelFormat.GrayAlpha32, 3 => PixelFormat.Rgb48, _ => PixelFormat.Rgba64 };
      var words = image.EnsureFormat(target).PixelData[..checked(image.Width * image.Height * channels * 2)];
      for (var i = 0; i < words.Length; i += 2)
        (words[i], words[i + 1]) = (words[i + 1], words[i]);

      return _File(image, channels, TkImgRawPixelType.Short, words);
    }

    var bytes = channels switch {
      1 => image.EnsureFormat(PixelFormat.Gray8).PixelData,
      2 => image.EnsureFormat(PixelFormat.GrayAlpha16).PixelData,
      3 => image.EnsureFormat(PixelFormat.Rgb24).PixelData,
      _ => image.EnsureFormat(PixelFormat.Rgba32).PixelData,
    };
    return _File(image, channels, TkImgRawPixelType.Byte, bytes[..checked(image.Width * image.Height * channels)]);
  }

  private static TkImgRawFile _File(RawImage image, int channels, TkImgRawPixelType type, byte[] samples) => new() {
    Width = image.Width,
    Height = image.Height,
    Channels = channels,
    PixelType = type,
    Samples = samples,
  };
}
