using System;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Pfs;

/// <summary>A pfs stream: pfstools' frames of named floating-point channels, colour as CIE XYZ.</summary>
/// <remarks>
/// pfstools pipes these between its programs rather than storing them, so a file is whatever one of
/// those programs left behind — <c>pfsin picture.hdr &gt; picture.pfs</c>. A stream holds any number of
/// frames back to back, each a page here. Colour is CIE XYZ and comes back as linear RGB through the
/// library's own matrix; see SPEC.md.
/// </remarks>
[FormatMagicBytes([0x50, 0x46, 0x53, 0x31, 0x0A])]
[FormatMimeType("image/x-pfs")]
public readonly record struct PfsFile : IImageFormatReader<PfsFile>, IImageToRawImage<PfsFile>, IImageFromRawImage<PfsFile>,
  IImageFormatWriter<PfsFile>, IMultiImageFileFormat<PfsFile> {

  static string IImageFormatMetadata<PfsFile>.PrimaryExtension => ".pfs";
  static string[] IImageFormatMetadata<PfsFile>.FileExtensions => [".pfs"];
  static PfsFile IImageFormatReader<PfsFile>.FromSpan(ReadOnlySpan<byte> data) => PfsReader.FromSpan(data);
  static PfsFile IImageFormatReader<PfsFile>.FromFile(FileInfo file) => PfsReader.FromFile(file);
  static byte[] IImageFormatWriter<PfsFile>.ToBytes(PfsFile file) => PfsWriter.ToBytes(file);
  static FormatCapability IImageFormatMetadata<PfsFile>.Capabilities => FormatCapability.MultiImage;

  /// <summary>The stream's frames in order.</summary>
  public IReadOnlyList<PfsFrame> Frames { get; init; }

  public int Width => this.Frames is { Count: > 0 } ? this.Frames[0].Width : 0;
  public int Height => this.Frames is { Count: > 0 } ? this.Frames[0].Height : 0;

  // pfstools' src/pfs/colorspace.cpp, rgb2xyzD65Mat and xyz2rgbD65Mat: sRGB primaries, D65 white,
  // to seven digits. Copied exactly; converting with any other matrix would not invert theirs.
  private static readonly float[] _RgbToXyz = [
    0.412424f, 0.357579f, 0.180464f,
    0.212656f, 0.715158f, 0.072186f,
    0.019332f, 0.119193f, 0.950444f,
  ];

  private static readonly float[] _XyzToRgb = [
    3.240708f, -1.537259f, -0.498570f,
    -0.969257f, 1.875995f, 0.041555f,
    0.055636f, -0.203996f, 1.057069f,
  ];

  public static int ImageCount(PfsFile file) => file.Frames?.Count ?? 0;

  public static RawImage ToRawImage(PfsFile file) => ToRawImage(file, 0);

  /// <summary>Converts one frame.</summary>
  /// <remarks>
  /// X, Y and Z become RGB through pfstools' <c>xyz2rgbD65Mat</c>, as its <c>pfsoutpfm</c> does, and
  /// come out as <see cref="PixelFormat.RgbF32"/>, or <see cref="PixelFormat.RgbaF32"/> with an
  /// <c>ALPHA</c> channel. A frame with only <c>Y</c> is grey. The values are left as they are: a
  /// <c>LUMINANCE=DISPLAY</c> frame holds display values and is marked sRGB, any other linear light,
  /// absolute or not. A frame with none of those — depth, motion, a custom channel — shows its first
  /// channel as grey rather than nothing.
  /// </remarks>
  public static RawImage ToRawImage(PfsFile file, int index) {
    if (file.Frames is null || (uint)index >= (uint)file.Frames.Count)
      throw new ArgumentOutOfRangeException(nameof(index));

    var frame = file.Frames[index];
    var pixels = frame.Width * frame.Height;
    var display = frame.Tag("LUMINANCE") == "DISPLAY";
    var info = new RawImageColorInfo {
      Primaries = RawColorPrimaries.Bt709,
      Transfer = display ? RawTransferCharacteristic.Srgb : RawTransferCharacteristic.Linear,
      Range = RawColorRange.Full,
    };
    var alpha = frame.Channel("ALPHA")?.Data;

    if (frame.Channel("X") is { } x && frame.Channel("Y") is { } y && frame.Channel("Z") is { } z) {
      var channels = alpha != null ? 4 : 3;
      var data = new byte[pixels * channels * 4];
      for (var i = 0; i < pixels; ++i) {
        var at = i * channels * 4;
        float cx = x.Data[i], cy = y.Data[i], cz = z.Data[i];
        for (var c = 0; c < 3; ++c)
          _Put(data, at + c * 4, _XyzToRgb[c * 3] * cx + _XyzToRgb[c * 3 + 1] * cy + _XyzToRgb[c * 3 + 2] * cz);
        if (alpha != null)
          _Put(data, at + 12, alpha[i]);
      }

      return new() {
        Width = frame.Width, Height = frame.Height, Format = alpha != null ? PixelFormat.RgbaF32 : PixelFormat.RgbF32,
        PixelData = data, ColorInfo = info,
      };
    }

    var grey = frame.Channel("Y")?.Data ?? (frame.Channels.Count > 0 ? frame.Channels[0].Data : null)
               ?? throw new InvalidDataException("This pfs frame has no channels to show.");
    var greyChannels = alpha != null && !ReferenceEquals(alpha, grey) ? 2 : 1;
    var greyData = new byte[pixels * greyChannels * 4];
    for (var i = 0; i < pixels; ++i) {
      _Put(greyData, i * greyChannels * 4, grey[i]);
      if (greyChannels == 2)
        _Put(greyData, i * 8 + 4, alpha![i]);
    }

    return new() {
      Width = frame.Width, Height = frame.Height, Format = greyChannels == 2 ? PixelFormat.GrayAlphaF32 : PixelFormat.GrayF32,
      PixelData = greyData, ColorInfo = info,
    };
  }

  /// <summary>Builds a one-frame stream from a picture.</summary>
  /// <remarks>
  /// A floating-point picture is taken as linear light and tagged <c>LUMINANCE=RELATIVE</c>, as
  /// <c>pfsinpfm</c> tags one. Anything else is display values, tagged <c>LUMINANCE=DISPLAY</c> with
  /// <c>WHITE_Y=1</c> and its bit depth, the tags <c>pfsinppm</c> writes. Colour goes to XYZ through
  /// <c>rgb2xyzD65Mat</c>; a grey picture is written as a <c>Y</c> channel alone, which the
  /// specification allows; alpha becomes an <c>ALPHA</c> channel.
  /// </remarks>
  public static PfsFile FromRawImage(RawImage image) {
    ArgumentNullException.ThrowIfNull(image);

    var isFloat = RawImage.IsFloatingPointFormat(image.Format);
    var grey = image.Format is PixelFormat.Gray8 or PixelFormat.Gray16 or PixelFormat.GrayF16 or PixelFormat.GrayF32
      or PixelFormat.GrayAlpha16 or PixelFormat.GrayAlpha32 or PixelFormat.GrayAlphaF16 or PixelFormat.GrayAlphaF32;
    var hasAlpha = image.Format is PixelFormat.GrayAlpha16 or PixelFormat.GrayAlpha32 or PixelFormat.GrayAlphaF16
      or PixelFormat.GrayAlphaF32 or PixelFormat.Rgba32 or PixelFormat.Bgra32 or PixelFormat.Argb32 or PixelFormat.Rgba64
      or PixelFormat.RgbaF16 or PixelFormat.RgbaF32;
    var deep = image.Format is PixelFormat.Gray16 or PixelFormat.GrayAlpha32 or PixelFormat.Rgb48 or PixelFormat.Rgba64;

    var rgba = RawImageConverter.Convert(image, PixelFormat.RgbaF32);
    var pixels = image.Width * image.Height;
    var r = new float[pixels];
    var g = new float[pixels];
    var b = new float[pixels];
    var a = new float[pixels];
    for (var i = 0; i < pixels; ++i) {
      r[i] = _Get(rgba.PixelData, i * 16);
      g[i] = _Get(rgba.PixelData, i * 16 + 4);
      b[i] = _Get(rgba.PixelData, i * 16 + 8);
      a[i] = _Get(rgba.PixelData, i * 16 + 12);
    }

    var tags = new List<KeyValuePair<string, string>>();
    if (isFloat)
      tags.Add(new("LUMINANCE", "RELATIVE"));
    else {
      tags.Add(new("LUMINANCE", "DISPLAY"));
      tags.Add(new("WHITE_Y", "1"));
      tags.Add(new("BITDEPTH", deep ? "16" : "8"));
    }

    var channels = new List<PfsChannel>();
    if (grey)
      channels.Add(new("Y", [], r));
    else {
      var x = new float[pixels];
      var y = new float[pixels];
      var z = new float[pixels];
      for (var i = 0; i < pixels; ++i) {
        x[i] = _RgbToXyz[0] * r[i] + _RgbToXyz[1] * g[i] + _RgbToXyz[2] * b[i];
        y[i] = _RgbToXyz[3] * r[i] + _RgbToXyz[4] * g[i] + _RgbToXyz[5] * b[i];
        z[i] = _RgbToXyz[6] * r[i] + _RgbToXyz[7] * g[i] + _RgbToXyz[8] * b[i];
      }

      channels.Add(new("X", [], x));
      channels.Add(new("Y", [], y));
      channels.Add(new("Z", [], z));
    }

    if (hasAlpha)
      channels.Add(new("ALPHA", [], a));

    return new() { Frames = [new PfsFrame(image.Width, image.Height, tags, channels)] };
  }

  private static void _Put(byte[] data, int at, float value)
    => System.Buffers.Binary.BinaryPrimitives.WriteSingleLittleEndian(data.AsSpan(at), value);

  private static float _Get(byte[] data, int at)
    => System.Buffers.Binary.BinaryPrimitives.ReadSingleLittleEndian(data.AsSpan(at));
}
