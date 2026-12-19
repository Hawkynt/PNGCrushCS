using System;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Mpc;

/// <summary>ImageMagick's Magick Persistent Cache: a text header in <c>.mpc</c> and the build's pixel cache in <c>.cache</c> beside it.</summary>
/// <remarks>
/// The pixel cache is ImageMagick's memory written to disk, so it is only meaningful to the build
/// that wrote it, which the header names by a checksum; <see cref="MpcProfile"/> lists the builds
/// read here. The pair is read by file name; the header bytes alone are refused, because they hold
/// no pixels. Writing produces the header, and the cache goes beside it as a companion, for the
/// stock Q16 HDRI build of ImageMagick 7.1. See SPEC.md.
/// </remarks>
[FormatMagicBytes([0x69, 0x64, 0x3D, 0x4D, 0x61, 0x67, 0x69, 0x63, 0x6B, 0x50, 0x69, 0x78, 0x65, 0x6C, 0x43, 0x61, 0x63, 0x68, 0x65])]
[FormatMimeType("image/x-magick-cache")]
[VerifiedBy(ConformanceOracle.ImageMagick)]
public readonly record struct MpcFile : IImageFormatReader<MpcFile>, IImageToRawImage<MpcFile>, IImageFromRawImage<MpcFile>,
  IImageFormatWriter<MpcFile>, IMultiImageFileFormat<MpcFile> {

  static string IImageFormatMetadata<MpcFile>.PrimaryExtension => ".mpc";
  static string[] IImageFormatMetadata<MpcFile>.FileExtensions => [".mpc"];
  static MpcFile IImageFormatReader<MpcFile>.FromSpan(ReadOnlySpan<byte> data) => MpcReader.FromSpan(data);
  static MpcFile IImageFormatReader<MpcFile>.FromFile(FileInfo file) => MpcReader.FromFile(file);
  static byte[] IImageFormatWriter<MpcFile>.ToBytes(MpcFile file) => MpcWriter.ToBytes(file);
  static FormatCapability IImageFormatMetadata<MpcFile>.Capabilities => FormatCapability.MultiImage;

  /// <summary>Writes the pixel cache beside the header, under the same name with <c>.cache</c>.</summary>
  /// <remarks>Without it the header describes a picture nothing can show, ImageMagick included.</remarks>
  static void IImageFormatWriter<MpcFile>.WriteCompanions(MpcFile file, FileInfo target) {
    ArgumentNullException.ThrowIfNull(target);
    File.WriteAllBytes(Path.ChangeExtension(target.FullName, MpcReader.CacheExtension), MpcWriter.CacheBytes(file));
  }

  /// <summary>The ImageMagick build the cache belongs to.</summary>
  public MpcProfile Profile { get; init; }

  /// <summary>The images in order.</summary>
  public IReadOnlyList<MpcImage> Images { get; init; }

  public int Width => this.Images is { Count: > 0 } ? this.Images[0].Width : 0;
  public int Height => this.Images is { Count: > 0 } ? this.Images[0].Height : 0;

  public static int ImageCount(MpcFile file) => file.Images?.Count ?? 0;

  public static RawImage ToRawImage(MpcFile file) => ToRawImage(file, 0);

  /// <summary>Converts one image.</summary>
  /// <remarks>
  /// An HDRI build's samples are floats and may stand outside the quantum range, so they come out as
  /// 32-bit floats scaled to 0–1; a Q16 build's as sixteen-bit, a Q8 build's as eight-bit. The colour
  /// channels already hold every pixel's colour, a PseudoClass image's included, so the index channel
  /// is not needed. CMYK is turned into light as <c>(1 − ink)(1 − black)</c>.
  /// </remarks>
  public static RawImage ToRawImage(MpcFile file, int index) {
    if (file.Images is null || (uint)index >= (uint)file.Images.Count)
      throw new ArgumentOutOfRangeException(nameof(index));

    var image = file.Images[index];
    var range = (float)file.Profile.QuantumRange;
    var colour = image.ColorChannels;
    var grey = colour == 1;
    var outChannels = (grey ? 1 : 3) + (image.HasAlpha ? 1 : 0);
    var pixels = image.Width * image.Height;
    var values = new float[pixels * outChannels];
    for (var p = 0; p < pixels; ++p) {
      var from = p * image.Channels;
      var to = p * outChannels;
      if (colour == 4) {
        var white = range - image.Samples[from + 3];
        for (var c = 0; c < 3; ++c)
          values[to + c] = (range - image.Samples[from + c]) * white / range;
      } else
        for (var c = 0; c < colour; ++c)
          values[to + c] = image.Samples[from + c];

      if (image.HasAlpha)
        values[to + outChannels - 1] = image.Samples[from + colour];
    }

    var info = new RawImageColorInfo {
      Transfer = image.Colorspace.ToUpperInvariant() is "RGB" or "LINEARGRAY" ? RawTransferCharacteristic.Linear : RawTransferCharacteristic.Srgb,
      Primaries = RawColorPrimaries.Bt709,
      Range = RawColorRange.Full,
    };

    if (file.Profile.Hdri) {
      var data = new byte[values.Length * 4];
      for (var i = 0; i < values.Length; ++i)
        System.Buffers.Binary.BinaryPrimitives.WriteSingleLittleEndian(data.AsSpan(i * 4), values[i] / range);
      return new() {
        Width = image.Width, Height = image.Height, PixelData = data, ColorInfo = info,
        Format = (grey, image.HasAlpha) switch {
          (true, false) => PixelFormat.GrayF32,
          (true, true) => PixelFormat.GrayAlphaF32,
          (false, false) => PixelFormat.RgbF32,
          _ => PixelFormat.RgbaF32,
        },
      };
    }

    if (file.Profile.QuantumDepth == 8) {
      var data = new byte[values.Length];
      for (var i = 0; i < values.Length; ++i)
        data[i] = (byte)Math.Clamp(MathF.Round(values[i]), 0, 255);
      return new() {
        Width = image.Width, Height = image.Height, PixelData = data, ColorInfo = info,
        Format = (grey, image.HasAlpha) switch {
          (true, false) => PixelFormat.Gray8,
          (true, true) => PixelFormat.GrayAlpha16,
          (false, false) => PixelFormat.Rgb24,
          _ => PixelFormat.Rgba32,
        },
      };
    }

    // Sixteen-bit formats here are big-endian.
    var deep = new byte[values.Length * 2];
    for (var i = 0; i < values.Length; ++i)
      System.Buffers.Binary.BinaryPrimitives.WriteUInt16BigEndian(deep.AsSpan(i * 2), (ushort)Math.Clamp(MathF.Round(values[i]), 0, 65535));
    return new() {
      Width = image.Width, Height = image.Height, PixelData = deep, ColorInfo = info,
      Format = (grey, image.HasAlpha) switch {
        (true, false) => PixelFormat.Gray16,
        (true, true) => PixelFormat.GrayAlpha32,
        (false, false) => PixelFormat.Rgb48,
        _ => PixelFormat.Rgba64,
      },
    };
  }

  /// <summary>Builds a one-image cache for <see cref="MpcProfile.Default"/>: sRGB or grey, with alpha if the picture has it, DirectClass.</summary>
  /// <remarks>
  /// Eight-bit pictures are stated as depth 8 and sixteen-bit and floating-point ones as depth 16;
  /// samples are scaled to the quantum range, floats kept as they are, beyond 0–1 included.
  /// </remarks>
  public static MpcFile FromRawImage(RawImage image) {
    ArgumentNullException.ThrowIfNull(image);

    var grey = image.Format is PixelFormat.Gray8 or PixelFormat.Gray16 or PixelFormat.GrayF16 or PixelFormat.GrayF32
      or PixelFormat.GrayAlpha16 or PixelFormat.GrayAlpha32 or PixelFormat.GrayAlphaF16 or PixelFormat.GrayAlphaF32;
    var alpha = image.Format is PixelFormat.GrayAlpha16 or PixelFormat.GrayAlpha32 or PixelFormat.GrayAlphaF16
      or PixelFormat.GrayAlphaF32 or PixelFormat.Rgba32 or PixelFormat.Bgra32 or PixelFormat.Argb32 or PixelFormat.Rgba64
      or PixelFormat.RgbaF16 or PixelFormat.RgbaF32;
    var depth = image.Format is PixelFormat.Gray8 or PixelFormat.GrayAlpha16 or PixelFormat.Rgb24 or PixelFormat.Rgba32
      or PixelFormat.Bgra32 or PixelFormat.Bgr24 or PixelFormat.Argb32 or PixelFormat.Indexed8 or PixelFormat.Indexed4
      or PixelFormat.Indexed1 ? 8 : 16;

    var rgba = RawImageConverter.Convert(image, PixelFormat.RgbaF32);
    var pixels = image.Width * image.Height;
    var channels = (grey ? 1 : 3) + (alpha ? 1 : 0);
    var samples = new float[pixels * channels];
    var range = (float)MpcProfile.Default.QuantumRange;
    for (var p = 0; p < pixels; ++p) {
      var from = p * 16;
      float Get(int c) => System.Buffers.Binary.BinaryPrimitives.ReadSingleLittleEndian(rgba.PixelData.AsSpan(from + c * 4)) * range;
      var to = p * channels;
      if (grey)
        samples[to] = Get(0);
      else {
        samples[to] = Get(0);
        samples[to + 1] = Get(1);
        samples[to + 2] = Get(2);
      }

      if (alpha)
        samples[to + channels - 1] = Get(3);
    }

    return new() {
      Profile = MpcProfile.Default,
      Images = [
        new MpcImage {
          Width = image.Width, Height = image.Height, Depth = depth, Colorspace = grey ? "Gray" : "sRGB", HasAlpha = alpha,
          Channels = channels, Samples = samples,
        },
      ],
    };
  }
}
