using System.Collections.Generic;

namespace FileFormat.Xisf;

/// <summary>One <c>Image</c> (or <c>Thumbnail</c>) element of an XISF unit, with its decoded samples.</summary>
public sealed class XisfImage {

  /// <summary>The image's axis lengths, x first: two for an ordinary picture, three for a volume.</summary>
  public int[] Dimensions { get; init; } = [1, 1];

  /// <summary>The channel count, the last item of <c>geometry</c>.</summary>
  public int Channels { get; init; } = 1;

  public XisfSampleFormat SampleFormat { get; init; } = XisfSampleFormat.UInt8;
  public XisfColorSpace ColorSpace { get; init; } = XisfColorSpace.Gray;
  public XisfPixelStorage PixelStorage { get; init; } = XisfPixelStorage.Planar;

  /// <summary>The representable range from <c>bounds</c>, or <see langword="null"/> for an integer image's default range.</summary>
  public (double Lower, double Upper)? Bounds { get; init; }

  public string? ImageType { get; init; }
  public string? Id { get; init; }
  public string? Uuid { get; init; }
  public string? Orientation { get; init; }
  public double? Offset { get; init; }

  /// <summary>Whether the block was stored big-endian. <see cref="Samples"/> is always little-endian.</summary>
  public bool WasBigEndian { get; init; }

  /// <summary>The <c>compression</c> attribute as the file named it, e.g. <c>zstd+sh</c>; <see langword="null"/> when uncompressed.</summary>
  public string? CompressionCodec { get; init; }

  /// <summary>The samples in the stored pixel storage order, little-endian.</summary>
  public byte[] Samples { get; init; } = [];

  public IReadOnlyList<XisfFitsKeyword> FitsKeywords { get; init; } = [];
  public IReadOnlyList<XisfProperty> Properties { get; init; } = [];

  /// <summary>The image's ICC profile, unaltered.</summary>
  public byte[]? IccProfile { get; init; }

  /// <summary>The image's <c>Thumbnail</c>, which is not a page of the file.</summary>
  public XisfImage? Thumbnail { get; init; }

  public int Width => this.Dimensions[0];
  public int Height => this.Dimensions.Length > 1 ? this.Dimensions[1] : 1;

  /// <summary>The number of 2-D planes: the product of every axis after y.</summary>
  public int Planes {
    get {
      var planes = 1;
      for (var i = 2; i < this.Dimensions.Length; ++i)
        planes = checked(planes * this.Dimensions[i]);
      return planes;
    }
  }

  /// <summary>Bytes per stored sample.</summary>
  public int SampleSize => SizeOf(this.SampleFormat);

  internal static int SizeOf(XisfSampleFormat format) => format switch {
    XisfSampleFormat.UInt8 => 1,
    XisfSampleFormat.UInt16 => 2,
    XisfSampleFormat.UInt32 or XisfSampleFormat.Float32 => 4,
    XisfSampleFormat.Complex64 => 16,
    _ => 8,
  };

  /// <summary>Bytes in a complex sample's component, or the sample itself for real formats: the byte-order swap unit.</summary>
  internal static int WordSize(XisfSampleFormat format) => format switch {
    XisfSampleFormat.Complex32 => 4,
    XisfSampleFormat.Complex64 => 8,
    _ => SizeOf(format),
  };

  /// <summary>The colour space's nominal channel count.</summary>
  public int NominalChannels => this.ColorSpace == XisfColorSpace.Gray ? 1 : 3;
}
