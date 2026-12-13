using System;
using System.Collections.Generic;

namespace FileFormat.Jpeg;

/// <summary>
/// Pure-managed JPEG lossy encoder. Builds a <see cref="JpegImage"/> from RGB pixel data —
/// color-converts to YCbCr, downsamples chroma per <see cref="JpegSubsampling"/>, splits each
/// component into 8x8 blocks (with edge-replicating padding), runs forward DCT + quantization,
/// stores coefficients in zigzag order — then delegates the byte-stream emit to
/// <see cref="JpegCoefficientWriter"/>.
///
/// Handles 4:4:4, 4:2:2 and 4:2:0 chroma subsampling the same way.
/// </summary>
internal static class JpegManagedEncoder {

  /// <summary>Encodes RGB pixel data as a baseline JPEG with the specified subsampling.</summary>
  /// <param name="rgbPixelData">Packed RGB24 (or grayscale) pixel data, top-left origin, no padding.</param>
  /// <param name="quality">IJG quality factor, 1–100.</param>
  /// <param name="mode">Baseline or progressive.</param>
  /// <param name="subsampling">Chroma subsampling mode (ignored for grayscale).</param>
  /// <param name="optimizeHuffman">When true, performs two-pass optimal Huffman table construction.</param>
  /// <param name="isGrayscale">When true, <paramref name="rgbPixelData"/> is single-channel Gray8.</param>
  /// <param name="stripMetadata">When true, omits any preserved marker segments (always true for fresh encodes).</param>
  /// <param name="metadataSegments">EXIF/XMP/IPTC/COM marker segments to embed (typically built by
  /// <see cref="JpegMetadataCodec.ToMarkerSegments"/>). Ignored when <paramref name="stripMetadata"/> is true.</param>
  /// <param name="quantTablesNatural">Quantisation tables in natural order, luminance first, replacing
  /// the ones <paramref name="quality"/> would build. A handful of camera formats store the scan
  /// without its tables and expect a fixed pair to be supplied by the decoder; an encoder for one of
  /// those has to quantise against exactly those tables or nothing reads what it writes.</param>
  public static byte[] Encode(
    byte[] rgbPixelData, int width, int height,
    int quality, JpegMode mode, JpegSubsampling subsampling,
    bool optimizeHuffman, bool isGrayscale, bool stripMetadata = true,
    IReadOnlyList<JpegMarkerSegment>? metadataSegments = null,
    IReadOnlyList<int[]>? quantTablesNatural = null
  ) {
    var image = BuildImage(rgbPixelData, width, height, quality, mode, subsampling, isGrayscale, metadataSegments, quantTablesNatural);
    return JpegCoefficientWriter.Write(image, mode, optimizeHuffman, stripMetadata);
  }

  /// <summary>Builds quantised component blocks before choosing the entropy scan layout.</summary>
  internal static JpegImage BuildImage(
    byte[] rgbPixelData, int width, int height, int quality, JpegMode mode,
    JpegSubsampling subsampling, bool isGrayscale,
    IReadOnlyList<JpegMarkerSegment>? metadataSegments = null,
    IReadOnlyList<int[]>? quantTablesNatural = null
  ) {
    ArgumentNullException.ThrowIfNull(rgbPixelData);
    ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
    ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);

    // 1. Sampling factors. For grayscale only one component @ 1x1.
    //    For color: Y at maxH×maxV, Cb/Cr at 1×1 (subsampled by chromaH/chromaV).
    var (chromaH, chromaV) = isGrayscale
      ? (1, 1)
      : JpegColorConverter.GetChromaFactors(subsampling);
    var maxH = chromaH;
    var maxV = chromaV;

    // 2. Quantization tables — natural order for in-loop quantization,
    //    zigzag order for DQT serialization (the JPEG bitstream stores DQT in zigzag).
    var lumQuantNatural = quantTablesNatural is { Count: > 0 }
      ? quantTablesNatural[0]
      : JpegQuantizer.BuildQuantTable(isLuminance: true, quality);
    var lumQuantZigzag = _NaturalToZigzag(lumQuantNatural);

    int[]? chromQuantNatural = null;
    int[]? chromQuantZigzag = null;
    if (!isGrayscale) {
      chromQuantNatural = quantTablesNatural is { Count: > 1 }
        ? quantTablesNatural[1]
        : JpegQuantizer.BuildQuantTable(isLuminance: false, quality);
      chromQuantZigzag = _NaturalToZigzag(chromQuantNatural);
    }

    // 3. Component data: colour conversion, chroma downsampling, FDCT and quantisation, one row of
    //    MCUs at a time. Y spans the full MCU at maxH×maxV blocks, Cb and Cr one block each.
    var componentCount = isGrayscale ? 1 : 3;
    var components = new JpegComponentInfo[componentCount];
    var componentData = JpegForwardTransform.BuildComponents(
      rgbPixelData, width, height, isGrayscale, chromaH, chromaV, lumQuantNatural, chromQuantNatural);

    components[0] = new() { Id = 1, HSamplingFactor = (byte)maxH, VSamplingFactor = (byte)maxV, QuantTableId = 0 };
    if (!isGrayscale) {
      components[1] = new() { Id = 2, HSamplingFactor = 1, VSamplingFactor = 1, QuantTableId = 1 };
      components[2] = new() { Id = 3, HSamplingFactor = 1, VSamplingFactor = 1, QuantTableId = 1 };
    }

    var quantTables = new JpegQuantTable[isGrayscale ? 1 : 2];
    quantTables[0] = new() { TableId = 0, Values = lumQuantZigzag, Is16Bit = false };
    if (!isGrayscale)
      quantTables[1] = new() { TableId = 1, Values = chromQuantZigzag!, Is16Bit = false };

    var frame = new JpegFrameHeader {
      Precision = 8,
      Width = width,
      Height = height,
      Components = components,
      IsProgressive = mode == JpegMode.Progressive,
    };

    var image = new JpegImage {
      Frame = frame,
      QuantTables = quantTables,
      ComponentData = componentData,
      RestartInterval = 0,
    };
    if (metadataSegments != null)
      image.MarkerSegments.AddRange(metadataSegments);

    return image;
  }

  private static int[] _NaturalToZigzag(int[] natural) {
    var z = new int[64];
    for (var k = 0; k < 64; ++k)
      z[k] = natural[JpegZigZag.Order[k]];
    return z;
  }
}
