using System;
using System.Collections.Generic;
using System.IO;

namespace FileFormat.Jpeg;

/// <summary>Writes lossless JPEG (ITU-T T.81 Annex H, process 14, SOF3) from samples of 2 to 16 bits.</summary>
/// <remarks>
/// <para>
/// Converted from libjpeg-turbo 3.2's <c>jclossls.c</c> (prediction and the point transform) and
/// <c>jclhuff.c</c> (coding the differences) under the IJG licence (see THIRD-PARTY-NOTICE.IJG.txt).
/// The file is laid out as <c>cjpeg -lossless</c> lays it out: a grey picture is one component, a
/// colour one three components named R, G and B with an Adobe segment saying they are untransformed —
/// stored as they are, so the file gives back the very samples it was made from. All components are
/// full size and share one scan and one Huffman table, built from the differences' own statistics.
/// </para>
/// <para>
/// A difference is taken modulo 65536 and coded as T.81 H.1.2.2 has it: its size category SSSS,
/// 0 to 16, by Huffman code, then SSSS bits of value; category 16 is 32768 alone and has no bits.
/// </para>
/// </remarks>
internal static class JpegLosslessEncoder {

  /// <summary>The Adobe segment cjpeg writes for an untransformed RGB file: version 100, no flags, transform 0.</summary>
  private static readonly byte[] _AdobeRgb = [(byte)'A', (byte)'d', (byte)'o', (byte)'b', (byte)'e', 0x00, 0x64, 0x00, 0x00, 0x00, 0x00, 0x00];

  /// <summary>Encodes a picture.</summary>
  /// <param name="samples">Channel-interleaved samples, <paramref name="channels"/> a pixel, each below 2^<paramref name="precision"/>.</param>
  /// <param name="width">Pixels across, 1 to 65535.</param>
  /// <param name="height">Pixels down, 1 to 65535.</param>
  /// <param name="channels">1 for grey, 3 for RGB.</param>
  /// <param name="precision">Bits a sample, 2 to 16.</param>
  /// <param name="predictor">The predictor, 1 to 7 (T.81 Table H.1).</param>
  /// <param name="pointTransform">Low bits dropped before coding, 0 to <paramref name="precision"/> - 1; anything but 0 loses them.</param>
  /// <param name="segments">APPn and COM segments to carry, written after the Adobe segment.</param>
  /// <exception cref="ArgumentException">A parameter is out of its range, or a sample does not fit the precision.</exception>
  public static byte[] Encode(
    ReadOnlySpan<ushort> samples,
    int width,
    int height,
    int channels,
    int precision,
    int predictor,
    int pointTransform,
    IEnumerable<JpegMarkerSegment>? segments = null
  ) {
    if (width is < 1 or > 65535 || height is < 1 or > 65535)
      throw new ArgumentException($"A JPEG is 1 to 65535 pixels a side, not {width} x {height}.");
    if (channels is not (1 or 3))
      throw new ArgumentException($"Lossless JPEG is written with one or three channels, not {channels}.", nameof(channels));
    if (precision is < 2 or > 16)
      throw new ArgumentOutOfRangeException(nameof(precision), precision, "Lossless JPEG precision is 2 to 16 bits.");
    if (predictor is < 1 or > 7)
      throw new ArgumentOutOfRangeException(nameof(predictor), predictor, "Lossless JPEG predictors are 1 to 7.");
    if (pointTransform < 0 || pointTransform >= precision)
      throw new ArgumentOutOfRangeException(nameof(pointTransform), pointTransform, "The point transform is 0 to one less than the precision.");
    if (samples.Length != (long)width * height * channels)
      throw new ArgumentException($"{samples.Length} samples is not {width} x {height} x {channels}.", nameof(samples));

    var maximum = (1 << precision) - 1;
    foreach (var sample in samples)
      if (sample > maximum)
        throw new ArgumentException($"Sample {sample} does not fit in {precision} bits.", nameof(samples));

    var differences = _Differences(samples, width, height, channels, precision, predictor, pointTransform);

    var frequencies = new long[17];
    foreach (var difference in differences)
      ++frequencies[_Category(difference).Size];

    var table = JpegHuffmanTable.FromFrequencies(frequencies, 16);

    using var stream = new MemoryStream();
    JpegMarkerWriter.WriteSoi(stream);
    if (channels == 3)
      JpegMarkerWriter.WriteMarkerSegment(stream, new() { Marker = JpegMarker.APP14, Data = _AdobeRgb });
    if (segments != null)
      foreach (var segment in segments)
        JpegMarkerWriter.WriteMarkerSegment(stream, segment);

    var components = new JpegComponentInfo[channels];
    for (var c = 0; c < channels; ++c)
      components[c] = new() { Id = channels == 3 ? (byte)"RGB"[c] : (byte)1, HSamplingFactor = 1, VSamplingFactor = 1, QuantTableId = 0 };

    var frame = new JpegFrameHeader { Precision = (byte)precision, Width = width, Height = height, Components = components, SofMarker = JpegMarker.SOF3 };
    JpegMarkerWriter.WriteSof(stream, JpegMarker.SOF3, frame);
    JpegMarkerWriter.WriteDht(stream, 0, 0, table);

    var scanComponents = new (byte ComponentId, byte DcTableId, byte AcTableId)[channels];
    for (var c = 0; c < channels; ++c)
      scanComponents[c] = (components[c].Id, 0, 0);

    JpegMarkerWriter.WriteSos(stream, new() {
      Components = scanComponents,
      SpectralStart = (byte)predictor,
      SpectralEnd = 0,
      SuccessiveApproxHigh = 0,
      SuccessiveApproxLow = (byte)pointTransform
    });

    var writer = new JpegBitWriter(stream);
    foreach (var difference in differences) {
      var (size, bits) = _Category(difference);
      writer.WriteHuffmanCode(table.EhufCo[size], table.EhufSi[size]);
      if (size is > 0 and < 16)
        writer.WriteBits(bits, size);
    }

    writer.FlushBits();
    JpegMarkerWriter.WriteEoi(stream);
    return stream.ToArray();
  }

  /// <summary>Every sample's difference from its prediction, in the order the scan codes them (pixel by pixel, channel by channel).</summary>
  private static int[] _Differences(ReadOnlySpan<ushort> samples, int width, int height, int channels, int precision, int predictor, int pointTransform) {
    var differences = new int[samples.Length];
    var initial = 1 << (precision - pointTransform - 1);
    var stride = width * channels;
    for (var y = 0; y < height; ++y)
      for (var x = 0; x < width; ++x)
        for (var c = 0; c < channels; ++c) {
          var at = y * stride + x * channels + c;
          var sample = samples[at] >> pointTransform;
          int prediction;
          if (y == 0)
            prediction = x == 0 ? initial : samples[at - channels] >> pointTransform;
          else if (x == 0)
            prediction = samples[at - stride] >> pointTransform;
          else {
            var ra = samples[at - channels] >> pointTransform;
            var rb = samples[at - stride] >> pointTransform;
            var rc = samples[at - stride - channels] >> pointTransform;
            prediction = predictor switch {
              1 => ra,
              2 => rb,
              3 => rc,
              4 => ra + rb - rc,
              5 => ra + ((rb - rc) >> 1),
              6 => rb + ((ra - rc) >> 1),
              _ => (ra + rb) >> 1
            };
          }

          differences[at] = sample - prediction;
        }

    return differences;
  }

  /// <summary>A difference's size category and the bits that follow it, taken modulo 65536 as libjpeg does.</summary>
  private static (int Size, int Bits) _Category(int difference) {
    int magnitude, bits;
    if ((difference & 0x8000) != 0) {
      magnitude = -difference & 0x7FFF;
      if (magnitude == 0)
        return (16, 0); // 32768: the category alone
      bits = ~magnitude;
    } else {
      magnitude = difference & 0x7FFF;
      bits = magnitude;
    }

    var size = magnitude == 0 ? 0 : 32 - int.LeadingZeroCount(magnitude);
    return (size, bits & ((1 << size) - 1));
  }
}
