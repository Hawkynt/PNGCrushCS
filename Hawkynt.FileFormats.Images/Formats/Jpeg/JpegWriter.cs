using System;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Jpeg;

/// <summary>Encodes JPEG file bytes via lossless transcoding or lossy re-encoding.</summary>
/// <remarks>
/// <see cref="JpegFile.Metadata"/> only ever overrides what a lossless transcode embeds when the
/// caller explicitly set it (non-<c>null</c>) — a plain decode-then-write with <see cref="JpegFile.Metadata"/>
/// left at its default keeps re-emitting whatever <see cref="JpegFile.RawJpegBytes"/> already carries,
/// byte-identical to today. That is what every existing lossless-transcode caller (the optimizer, the
/// round-trip tests) already relies on; only a caller that actively read/edited metadata via
/// <see cref="JpegMetadataCodec"/> and set it back onto the file opts into the override.
/// </remarks>
internal static class JpegWriter {

  /// <summary>Serializes a <see cref="JpegFile"/> to bytes. Uses lossless transcode when raw bytes are available; otherwise lossy encode at quality 90.</summary>
  /// <remarks>
  /// <see cref="JpegFile.Process"/> picks the coding: a lossless picture is written as lossless JPEG
  /// (its own file again, unchanged, when it was read from one and nothing was overridden), an
  /// arithmetic one as SOF9 or SOF10 from the coefficients of its file where there is one, and
  /// everything else with Huffman coding as before — which turns an arithmetic file whose process
  /// was set back to Huffman into the same picture with Huffman coding, as jpegtran does.
  /// </remarks>
  public static byte[] ToBytes(JpegFile file) {
    ArgumentNullException.ThrowIfNull(file);

    switch (file.Process) {
      case JpegCodingProcess.Lossless:
        return _WriteLossless(file);
      case JpegCodingProcess.ArithmeticSequential:
      case JpegCodingProcess.ArithmeticProgressive:
        return JpegCoefficientWriter.WriteArithmetic(_Coefficients(file), file.Process == JpegCodingProcess.ArithmeticProgressive, stripMetadata: false);
    }

    if (file.RawJpegBytes != null && !_IsLossless(file.RawJpegBytes))
      return LosslessTranscode(file.RawJpegBytes, JpegMode.Baseline, optimizeHuffman: true, stripMetadata: false, metadataOverride: file.Metadata);

    if (file.RgbPixelData == null)
      throw new ArgumentException("Either RawJpegBytes or RgbPixelData must be non-null.", nameof(file));

    return LossyEncode(file.RgbPixelData, file.Width, file.Height, 90, JpegMode.Baseline, JpegSubsampling.Chroma444, optimizeHuffman: true, file.IsGrayscale, file.Metadata);
  }

  /// <summary>Whether a file is a lossless (SOF3) one, whose samples no DCT transcode can carry.</summary>
  private static bool _IsLossless(byte[] jpeg) {
    try {
      return JpegMarkerParser.ParseAllMarkers(jpeg).Frame.IsLossless;
    } catch (Exception exception) when (exception is InvalidDataException or IndexOutOfRangeException or ArgumentException) {
      return false; // the transcode reports what is wrong with it
    }
  }

  /// <summary>A lossless picture as lossless JPEG.</summary>
  private static byte[] _WriteLossless(JpegFile file) {
    // The file it was read from, where nothing asks for anything different.
    if (file.RawJpegBytes != null && file.Metadata == null && _IsLossless(file.RawJpegBytes))
      return file.RawJpegBytes[..];

    var channels = file.IsGrayscale ? 1 : 3;
    var samples = file.Samples;
    var precision = file.SamplePrecision;
    if (samples == null) {
      var rgb = file.RgbPixelData ?? throw new ArgumentException("A lossless JPEG needs Samples or RgbPixelData.", nameof(file));
      // Grey comes as one byte a pixel from a RawImage and as three from a decode.
      var stride = rgb.Length == file.Width * file.Height ? 1 : 3;
      samples = new ushort[file.Width * file.Height * channels];
      for (var i = 0; i < samples.Length; ++i)
        samples[i] = rgb[channels == 1 ? i * stride : i];

      precision = 8;
    }

    return JpegLosslessEncoder.Encode(
      samples, file.Width, file.Height, channels, precision,
      file.LosslessPredictor == 0 ? 1 : file.LosslessPredictor, file.LosslessPointTransform,
      file.Metadata != null ? JpegMetadataCodec.ToMarkerSegments(file.Metadata) : null);
  }

  /// <summary>The DCT coefficients to code a picture with: its own file's where it has one, a fresh quality-90 encode's otherwise.</summary>
  private static JpegImage _Coefficients(JpegFile file) {
    var source = file.RawJpegBytes != null && !_IsLossless(file.RawJpegBytes)
      ? file.RawJpegBytes
      : LossyEncode(
        file.RgbPixelData ?? throw new ArgumentException("Either RawJpegBytes or RgbPixelData must be non-null.", nameof(file)),
        file.Width, file.Height, 90, JpegMode.Baseline, JpegSubsampling.Chroma444, optimizeHuffman: false, file.IsGrayscale, file.Metadata);

    var image = JpegManagedDecoder.DecodeToCoefficients(source);
    if (file.Metadata != null && source == file.RawJpegBytes)
      _ApplyMetadata(image, file.Metadata);

    return image;
  }

  /// <summary>Replaces the metadata segments a decoded file carries with <paramref name="metadata"/>'s.</summary>
  private static void _ApplyMetadata(JpegImage image, ImageMetadata metadata) {
    var kept = _StripRecognizedMetadataSegments(image.MarkerSegments);
    kept.AddRange(JpegMetadataCodec.ToMarkerSegments(metadata));
    image.MarkerSegments.Clear();
    image.MarkerSegments.AddRange(kept);
  }

  public static byte[] LosslessTranscode(
    byte[] inputJpeg,
    JpegMode mode,
    bool optimizeHuffman,
    bool stripMetadata,
    ImageMetadata? metadataOverride = null
  ) {
    // Decode to coefficient level using the pure-managed decoder pipeline.
    var image = JpegManagedDecoder.DecodeToCoefficients(inputJpeg);

    // An explicit override replaces only the metadata-shaped segments (EXIF/XMP/IPTC/COM) it
    // recognises; every other segment (JFIF-adjacent APPn, Adobe APP14, unrecognised APPn, ...) is
    // left exactly as decoded, so an override that only touches e.g. Exif can't accidentally erase
    // an unrelated colour-transform marker it never looked at.
    if (metadataOverride != null)
      _ApplyMetadata(image, metadataOverride);

    // Re-emit as the target mode with the requested Huffman optimization.
    return JpegCoefficientWriter.Write(image, mode, optimizeHuffman, stripMetadata);
  }

  public static byte[] LossyEncode(
    byte[] rgbPixelData,
    int width,
    int height,
    int quality,
    JpegMode mode,
    JpegSubsampling subsampling,
    bool optimizeHuffman,
    bool isGrayscale,
    ImageMetadata? metadata = null
  ) => JpegManagedEncoder.Encode(
    rgbPixelData, width, height, quality, mode, subsampling, optimizeHuffman, isGrayscale,
    stripMetadata: metadata == null, metadataSegments: metadata != null ? JpegMetadataCodec.ToMarkerSegments(metadata) : null);

  /// <summary>Drops segments <see cref="JpegMetadataCodec"/> understands (EXIF/XMP-flavoured APP1,
  /// Photoshop APP13, COM) from a decoded marker list, keeping everything else — the counterpart half
  /// of applying a <see cref="ImageMetadata"/> override during lossless transcode.</summary>
  private static List<JpegMarkerSegment> _StripRecognizedMetadataSegments(List<JpegMarkerSegment> segments) {
    var result = new List<JpegMarkerSegment>();
    foreach (var seg in segments) {
      if (seg.Marker == JpegMarker.COM) continue;
      if (seg.Marker == JpegMarker.APP1 && (_StartsWith(seg.Data, "Exif\0\0"u8) || _StartsWith(seg.Data, "http://ns.adobe.com/xap/1.0/\0"u8))) continue;
      if (seg.Marker == JpegMarker.APP0 + 13 && _StartsWith(seg.Data, "Photoshop 3.0\0"u8)) continue;
      result.Add(seg);
    }
    return result;
  }

  private static bool _StartsWith(byte[] data, ReadOnlySpan<byte> prefix)
    => data.Length >= prefix.Length && data.AsSpan(0, prefix.Length).SequenceEqual(prefix);
}
