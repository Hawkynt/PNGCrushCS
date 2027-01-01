using System;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Ecw;

/// <summary>A picture in ER Mapper's Enhanced Compression Wavelet format, versions 1, 2 and 3.</summary>
/// <remarks>
/// It holds the coefficients of the file, not its pixels, so that a file read and written again loses nothing.
/// Image 0 shows the colours and the opacity; every further band is a grey image of its own. Opacity is a mask: the
/// original programs show a pixel either whole or not at all, whatever the band says in between.
/// </remarks>
[VerifiedBy(ConformanceOracle.None)]
public sealed record EcwFile : IImageFormatReader<EcwFile>, IImageToRawImage<EcwFile>, IImageFromRawImage<EcwFile>, IImageFormatWriter<EcwFile>, IImageInfoReader<EcwFile>, IMultiImageFileFormat<EcwFile> {

  /// <summary>The version that keeps its parts in boxes.</summary>
  internal const int BoxVersion = 3;

  /// <summary>Smallest width and height: a stage of the pyramid has to be smaller than the picture.</summary>
  internal const int SmallestSize = 2;

  /// <summary>Smallest width and height of a picture that gets another stage.</summary>
  private const int _SMALLEST_SPLIT = 128;

  private const int _TILE_SIZE = 64;

  // The eye sees colour less sharply, so the original programs pack it three times as coarsely.
  private const int _COLOUR_FACTOR = 3;

  internal EcwFile() { }

  static string IImageFormatMetadata<EcwFile>.PrimaryExtension => ".ecw";
  static string[] IImageFormatMetadata<EcwFile>.FileExtensions => [".ecw"];
  static EcwFile IImageFormatReader<EcwFile>.FromSpan(ReadOnlySpan<byte> data) => EcwReader.FromSpan(data);
  static byte[] IImageFormatWriter<EcwFile>.ToBytes(EcwFile file) => EcwWriter.ToBytes(file);
  static bool? IImageFormatMetadata<EcwFile>.MatchesSignature(ReadOnlySpan<byte> header)
    => header.Length < EcwBox.Signature.Length ? null : VersionOf(header) != null;

  /// <summary>Version of the format: 1, 2 or 3.</summary>
  public int Version { get; internal init; }

  /// <summary>Width in pixels.</summary>
  public int Width { get; internal init; }

  /// <summary>Height in pixels.</summary>
  public int Height { get; internal init; }

  /// <summary>Number of bands, opacity included.</summary>
  public int BandCount { get; internal init; }

  /// <summary>What the bands mean.</summary>
  public EcwColourModel ColourModel { get; internal init; }

  /// <summary>The band that holds the opacity, or <c>null</c>.</summary>
  public int? AlphaBand { get; internal init; }

  /// <summary>How many times smaller than its pixels the file was meant to get, as its writer stated it.</summary>
  public int TargetRatio { get; internal init; } = 1;

  /// <summary>How many times smaller than its pixels the file became; version 3 only.</summary>
  public float? ActualRatio { get; init; }

  /// <summary>When the picture was packed, in ISO 8601; version 3 only.</summary>
  public string? CompressionDate { get; init; }

  /// <summary>The company that packed the picture; version 3 only.</summary>
  public string? Company { get; init; }

  /// <summary>A description of the picture in XML; version 3 only.</summary>
  public string? MetadataXml { get; init; }

  /// <summary>Where the picture lies on the map.</summary>
  public EcwPlace Place { get; init; } = EcwPlace.None;

  internal int TileWidth { get; init; } = _TILE_SIZE;
  internal int TileHeight { get; init; } = _TILE_SIZE;

  /// <summary>What the quantisation steps are divided by.</summary>
  internal int Divisor { get; init; } = 1;

  /// <summary>Bits of the samples of each band, or one number for all.</summary>
  /// <remarks>Stated as in JPEG 2000. No file with other than 8 bits was at hand, so their reading is a conclusion.</remarks>
  internal int[] Depths { get; init; } = [8];

  /// <summary>The place as the file states it, which may say more than <see cref="Place"/>.</summary>
  internal byte[] GeoTags { get; init; } = [];

  /// <summary>The pyramid, coarsest stage first.</summary>
  internal EcwStage[] Stages { get; init; } = [];

  /// <summary>Number of bands that make the colours of image 0.</summary>
  internal int ColourBandCount => this.ColourModel switch {
    EcwColourModel.Greyscale => 1,
    EcwColourModel.YCbCr => 3,
    _ => this.BandCount >= 3 ? 3 : 1,
  };

  private int _ShownBandCount => this.ColourBandCount + (this.AlphaBand == null ? 0 : 1);

  internal int DepthOf(int band) => this.Depths[Math.Min(band, this.Depths.Length - 1)];

  /// <summary>Bytes one pixel takes, at least the two of a coefficient.</summary>
  internal static int PixelSizeOf(EcwFile file) => Math.Max(file._ShownBandCount * file._StoredDepth / 8, sizeof(short));

  /// <summary>The version a file states, or <c>null</c> when it is none of this format.</summary>
  internal static int? VersionOf(ReadOnlySpan<byte> data) {
    if (data.StartsWith(EcwBox.Signature[..^1]))
      return BoxVersion;

    return data.Length > EcwHeader.SubbandCount && data[0] == EcwHeader.Magic && data[EcwHeader.Version] is 1 or 2
      && data[EcwHeader.ColourModel] <= (byte)EcwColourModel.Rgb && data[EcwHeader.StageCount] != 0 && data[EcwHeader.SubbandCount] == EcwStage.SubbandCount
      ? data[EcwHeader.Version]
      : null;
  }

  public static ImageInfo? ReadImageInfo(ReadOnlySpan<byte> header) {
    try {
      var file = EcwReader.ReadHeader(header, out _, true);
      var bits = 0;
      for (var band = 0; band < file._ShownBandCount; ++band)
        bits += file._StoredDepth;

      var mode = (file.ColourBandCount == 1 ? "Grayscale" : "RGB") + (file.AlphaBand == null ? "" : "+Alpha");
      return new(file.Width, file.Height, bits, mode, "Wavelet", ImageCount(file));
    } catch (Exception e) when (e is InvalidDataException or NotSupportedException) {
      return null;
    }
  }

  public static int ImageCount(EcwFile file) => 1 + file.BandCount - file._ShownBandCount;

  public static RawImage ToRawImage(EcwFile file) => ToRawImage(file, 0);

  public static RawImage ToRawImage(EcwFile file, int index) {
    ArgumentNullException.ThrowIfNull(file);
    ArgumentOutOfRangeException.ThrowIfNegative(index);
    ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(index, ImageCount(file));
    if (index > 0)
      return EcwPixels.Read(file, [file._FurtherBand(index)], false);

    var bands = new int[file._ShownBandCount];
    for (var i = 0; i < file.ColourBandCount; ++i)
      bands[i] = i;

    if (file.AlphaBand is { } alpha)
      bands[^1] = alpha;

    return EcwPixels.Read(file, bands, file.ColourModel == EcwColourModel.YCbCr);
  }

  /// <summary>16 where a band that is shown has more than 8 bits.</summary>
  private int _StoredDepth {
    get {
      for (var band = 0; band < this.ColourBandCount; ++band)
        if (this.DepthOf(band) > 8)
          return 16;

      return 8;
    }
  }

  private int _FurtherBand(int index) {
    var band = this.ColourBandCount - 1 + index;
    return band >= this.AlphaBand ? band + 1 : band;
  }

  /// <summary>Takes a picture with the finest steps the format has.</summary>
  public static EcwFile FromRawImage(RawImage image) => FromRawImage(image, 1);

  /// <summary>Takes a picture.</summary>
  /// <param name="image">The picture; it is stored with 8 bits for each sample.</param>
  /// <param name="step">How coarsely the finest details are stored: 1 keeps every sample within a few steps, 20 to 120 is what the original programs choose.</param>
  /// <param name="place">Where the picture lies on the map.</param>
  public static EcwFile FromRawImage(RawImage image, int step, EcwPlace? place = null) {
    ArgumentNullException.ThrowIfNull(image);
    ArgumentOutOfRangeException.ThrowIfLessThan(step, 1);
    ArgumentOutOfRangeException.ThrowIfGreaterThan(step, short.MaxValue);
    if (image.Width < SmallestSize || image.Height < SmallestSize)
      throw new ArgumentException($"ECW pictures are at least {SmallestSize} pixels wide and high, not {image.Width} x {image.Height}.", nameof(image));

    var (planes, model, hasAlpha) = EcwPixels.Take(image);
    var file = new EcwFile {
      // Only version 3 can say that a band is opacity.
      Version = hasAlpha ? BoxVersion : 2,
      Width = image.Width,
      Height = image.Height,
      BandCount = planes.Length,
      ColourModel = model,
      AlphaBand = hasAlpha ? planes.Length - 1 : null,
      Stages = new EcwStage[_CountStages(image.Width, image.Height)],
      Place = place ?? EcwPlace.None,
    };

    var (width, height) = (image.Width, image.Height);
    for (var i = file.Stages.Length - 1; i >= 0; --i, step = Math.Max(step / 2, 1)) {
      var steps = new uint[planes.Length];
      for (var band = 0; band < steps.Length; ++band)
        steps[band] = (uint)(model == EcwColourModel.YCbCr && band is 1 or 2 && step > 1 ? step * _COLOUR_FACTOR : step);

      var stage = file.Stages[i] = new((width + 1) / 2, (height + 1) / 2, steps);
      for (var band = 0; band < planes.Length; ++band) {
        var parts = EcwWavelet.Split(planes[band], width, height);
        planes[band] = parts[0];
        for (var subband = i == 0 ? 0 : 1; subband < parts.Length; ++subband)
          _Quantise(parts[subband], steps[band], stage, band * EcwStage.SubbandCount + subband);
      }

      (width, height) = (stage.Width, stage.Height);
    }

    return file;
  }

  private static int _CountStages(int width, int height) {
    var result = 1;
    for (; (width = (width + 1) / 2) >= _SMALLEST_SPLIT && (height = (height + 1) / 2) >= _SMALLEST_SPLIT; ++result) { }

    return result;
  }

  private static void _Quantise(float[] plane, uint step, EcwStage stage, int index) {
    var target = stage.Claim(index);
    for (var i = 0; i < plane.Length; ++i)
      target[i] = (short)MathF.Round(plane[i] / step);
  }
}
