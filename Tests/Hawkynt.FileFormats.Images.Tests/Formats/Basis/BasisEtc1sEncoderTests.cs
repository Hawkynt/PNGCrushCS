using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;

namespace FileFormat.Basis.Tests;

[TestFixture]
public sealed class BasisEtc1sEncoderTests {

  /// <summary>A smooth synthetic picture: gradients, a disc and a hard-edged bar, with a radial alpha ramp.</summary>
  internal static byte[] SyntheticPicture(int width, int height, int shift = 0) {
    var rgba = new byte[width * height * 4];
    for (var y = 0; y < height; ++y)
      for (var x = 0; x < width; ++x) {
        var o = (y * width + x) * 4;
        rgba[o] = (byte)(x * 255 / Math.Max(1, width - 1));
        rgba[o + 1] = (byte)(y * 255 / Math.Max(1, height - 1));
        rgba[o + 2] = (byte)((x + y + shift) * 5 % 256);
        double dx = x - width * 0.6, dy = y - height * 0.4;
        if (dx * dx + dy * dy < width * height * 0.04) {
          rgba[o] = 230;
          rgba[o + 1] = 40;
          rgba[o + 2] = 70;
        }

        if (x >= width / 5 && x < width / 5 + 3) {
          rgba[o] = 20;
          rgba[o + 1] = 20;
          rgba[o + 2] = 200;
        }

        double ax = x - width / 2.0, ay = y - height / 2.0;
        rgba[o + 3] = (byte)Math.Clamp(255 - (ax * ax + ay * ay) * 1.5, 0, 255);
      }

    return rgba;
  }

  internal static byte[] NoisePicture(int width, int height, int seed) {
    var rgba = new byte[width * height * 4];
    new Random(seed).NextBytes(rgba);
    return rgba;
  }

  /// <summary>Decodes all slices of an encoding, colour slice before alpha slice, one picture per (width, height, frame).</summary>
  internal static List<byte[]> DecodeAll(BasisEtc1sEncoded encoded, IReadOnlyList<BasisEtc1sSliceSource> sources, bool isVideo) {
    var codec = BasisEtc1sCodec.Decode(encoded.EndpointCodebook, encoded.EndpointCount, encoded.SelectorCodebook, encoded.SelectorCount, encoded.Tables);
    var states = new Dictionary<(int, int, bool), BasisEtc1sFrameState>();
    var pictures = new List<byte[]>();
    byte[]? current = null;
    for (var i = 0; i < sources.Count; ++i) {
      var s = sources[i];
      int bx = (s.Width + 3) / 4, by = (s.Height + 3) / 4;
      if (!s.AlphaSlice)
        pictures.Add(current = new byte[bx * by * 64]);

      BasisEtc1sFrameState? state = null;
      if (isVideo && !states.TryGetValue((s.Width, s.Height, s.AlphaSlice), out state))
        states[(s.Width, s.Height, s.AlphaSlice)] = state = new();

      codec.DecodeSlice(encoded.Slices[i], bx, by, current!, s.AlphaSlice, state);
    }

    return pictures.Select((p, i) => {
      var s = sources.Where(x => !x.AlphaSlice).ElementAt(i);
      return Etc1sBasisTestFile.Crop(p, (s.Width + 3) / 4 * 4, s.Width, s.Height);
    }).ToList();
  }

  private static double _MeanAbsError(byte[] source, byte[] decoded, int firstChannel, int channels) {
    long total = 0, count = 0;
    for (var p = 0; p < source.Length / 4; ++p)
      for (var c = firstChannel; c < firstChannel + channels; ++c) {
        total += Math.Abs(source[p * 4 + c] - decoded[p * 4 + c]);
        ++count;
      }

    return (double)total / count;
  }

  private static void _AssertSameEncoding(BasisEtc1sEncoded a, BasisEtc1sEncoded b) {
    Assert.That(a.EndpointCount, Is.EqualTo(b.EndpointCount));
    Assert.That(a.SelectorCount, Is.EqualTo(b.SelectorCount));
    Assert.That(a.EndpointCodebook, Is.EqualTo(b.EndpointCodebook));
    Assert.That(a.SelectorCodebook, Is.EqualTo(b.SelectorCodebook));
    Assert.That(a.Tables, Is.EqualTo(b.Tables));
    Assert.That(a.Slices, Is.EqualTo(b.Slices));
  }

  [Test]
  [Category("Unit")]
  public void RoundTrip_Rgb_StaysWithinErrorBoundAndIsDeterministic() {
    const int width = 61, height = 37;
    var source = SyntheticPicture(width, height);
    BasisEtc1sSliceSource[] slices = [new(source, width, height, false)];

    var encoded = BasisEtc1sEncoder.Encode(slices, false);
    _AssertSameEncoding(encoded, BasisEtc1sEncoder.Encode(slices, false));

    // ETC1S varies only the luminance inside a block, so the hard colour edges cost; basisu 2.50 at its defaults
    // reaches a mean absolute error of 9.9 on this picture, this encoder about 8.0.
    var decoded = DecodeAll(encoded, slices, false)[0];
    Assert.That(_MeanAbsError(source, decoded, 0, 3), Is.LessThan(9.0));
    Assert.That(Enumerable.Range(0, width * height).All(p => decoded[p * 4 + 3] == 255), Is.True);
  }

  [Test]
  [Category("Unit")]
  public void RoundTrip_AlphaSlice_EncodesAlphaAsGrey() {
    const int width = 29, height = 19;
    var source = SyntheticPicture(width, height, 3);
    BasisEtc1sSliceSource[] slices = [new(source, width, height, false), new(source, width, height, true)];

    var encoded = BasisEtc1sEncoder.Encode(slices, false);
    var decoded = DecodeAll(encoded, slices, false)[0];

    // basisu 2.50 at its defaults: 13.8 on RGB and 4.7 on alpha for this picture; this encoder about 12.2 on RGB.
    Assert.That(_MeanAbsError(source, decoded, 0, 3), Is.LessThan(13.5));
    Assert.That(_MeanAbsError(source, decoded, 3, 1), Is.LessThan(5.0));
  }

  [Test]
  [Category("Unit")]
  public void RoundTrip_Video_PFramesReplenishUnchangedBlocks() {
    const int width = 32, height = 24;
    var frames = new List<BasisEtc1sSliceSource>();
    var background = SyntheticPicture(width, height);
    for (var f = 0; f < 4; ++f) {
      var frame = (byte[])background.Clone();
      for (var y = 4; y < 12; ++y)
        for (var x = 2 + f * 6; x < 10 + f * 6; ++x) {
          var o = (y * width + x) * 4;
          frame[o] = (byte)(40 + f * 50);
          frame[o + 1] = 220;
          frame[o + 2] = (byte)(250 - f * 40);
        }

      frames.Add(new(frame, width, height, false));
    }

    var encoded = BasisEtc1sEncoder.Encode(frames, true);
    _AssertSameEncoding(encoded, BasisEtc1sEncoder.Encode(frames, true));

    // The moving square touches a fraction of the blocks; the rest is replenished at a fraction of a bit each.
    for (var f = 1; f < 4; ++f)
      Assert.That(encoded.Slices[f].Length, Is.LessThan(encoded.Slices[0].Length / 2), $"frame {f}");

    var decoded = DecodeAll(encoded, frames, true);
    for (var f = 0; f < 4; ++f)
      Assert.That(_MeanAbsError(frames[f].Rgba, decoded[f], 0, 3), Is.LessThan(19.0), $"frame {f}");

    // The P-frames cannot be read without their predecessor.
    var codec = BasisEtc1sCodec.Decode(encoded.EndpointCodebook, encoded.EndpointCount, encoded.SelectorCodebook, encoded.SelectorCount, encoded.Tables);
    Assert.Throws<System.IO.InvalidDataException>(() => codec.DecodeSlice(encoded.Slices[2], 8, 6, new byte[8 * 6 * 64], false, new BasisEtc1sFrameState()));
  }

  [Test]
  [Category("Unit")]
  public void Video_IdenticalFrames_DecodeIdentically() {
    // Every P-frame block is replenished; the I-frame must not use predictor 2, which video reads as replenishment.
    const int width = 16, height = 16;
    var picture = SyntheticPicture(width, height);
    BasisEtc1sSliceSource[] frames = [new(picture, width, height, false), new(picture, width, height, false)];

    var encoded = BasisEtc1sEncoder.Encode(frames, true);
    var decoded = DecodeAll(encoded, frames, true);
    Assert.That(decoded[1], Is.EqualTo(decoded[0]));
  }

  [Test]
  [Category("Unit")]
  public void Encode_TooManyUniqueEntries_ClustersCodebooksDownToTheLimit() {
    const int width = 96, height = 64, limit = 128;
    var source = SyntheticPicture(width, height);
    var noise = NoisePicture(width, height, 7);
    for (var i = 0; i < source.Length; ++i)
      source[i] = (byte)Math.Clamp(source[i] + (noise[i] - 128) / 8, 0, 255);
    BasisEtc1sSliceSource[] slices = [new(source, width, height, false)];

    var unlimited = BasisEtc1sEncoder.Encode(slices, false);
    Assert.That(unlimited.EndpointCount, Is.GreaterThan(limit));
    Assert.That(unlimited.SelectorCount, Is.GreaterThan(limit));

    var clustered = BasisEtc1sEncoder.Encode(slices, false, limit);
    _AssertSameEncoding(clustered, BasisEtc1sEncoder.Encode(slices, false, limit));
    Assert.That(clustered.EndpointCount, Is.LessThanOrEqualTo(limit));
    Assert.That(clustered.SelectorCount, Is.LessThanOrEqualTo(limit));

    var decoded = DecodeAll(clustered, slices, false)[0];
    // 128 entries for 384 noisy blocks is a harsh limit; the error lands at about 32.5.
    Assert.That(_MeanAbsError(source, decoded, 0, 3), Is.LessThan(36.0));
  }

  [Test]
  [Category("Unit")]
  public void Encode_SinglePixelAndUniformPictures_RoundTrip() {
    BasisEtc1sSliceSource[] slices = [
      new([10, 200, 30, 255], 1, 1, false),
      new(Enumerable.Repeat((byte)128, 5 * 3 * 4).ToArray(), 5, 3, false),
    ];

    var encoded = BasisEtc1sEncoder.Encode(slices, false);
    var decoded = DecodeAll(encoded, slices, false);
    Assert.That(_MeanAbsError(slices[0].Rgba, decoded[0], 0, 3), Is.LessThan(2.0));
    Assert.That(_MeanAbsError(slices[1].Rgba, decoded[1], 0, 3), Is.LessThan(3.0));
  }

  [Test]
  [Category("Unit")]
  public void Encode_InvalidSlices_Throw() {
    Assert.Throws<ArgumentException>(() => BasisEtc1sEncoder.Encode([], false));
    Assert.Throws<ArgumentException>(() => BasisEtc1sEncoder.Encode([new(new byte[15], 2, 2, false)], false));
    Assert.Throws<ArgumentException>(() => BasisEtc1sEncoder.Encode([new([], 0, 1, false)], false));
  }

  [Test]
  [Category("Unit")]
  public void HuffmanTable_EmittedAndReadBack_KeepsCodeSizesAndSymbols() {
    // Fibonacci frequencies force long codes and the length limiting, as basisu's own huffman_test does.
    var frequencies = new uint[300];
    uint a = 1, b = 1;
    for (var i = 0; i < 25; ++i) {
      frequencies[i * 7] = a;
      (a, b) = (b, a + b);
    }

    var table = BasisEtc1sHuffmanEncodingTable.Create(frequencies, 16);
    Assert.That(table.CodeSizes.Max(), Is.LessThanOrEqualTo(16));

    var writer = new BasisEtc1sBitWriter();
    writer.EmitHuffmanTable(table);
    var symbols = Enumerable.Range(0, 25).Select(i => i * 7).Concat([0, 168, 7, 0]).ToArray();
    foreach (var s in symbols)
      writer.PutCode(s, table);
    writer.PutVlc(123456, 4);
    writer.PutBits(0x2A, 6);
    var bytes = writer.Finish();

    var reader = new BasisEtc1sBitReader(bytes);
    var decoded = reader.ReadHuffmanTable();
    Assert.That(decoded.SymbolCount, Is.EqualTo(table.TotalUsedCodes));
    foreach (var s in symbols)
      Assert.That(reader.DecodeHuffman(decoded), Is.EqualTo(s));
    Assert.That(reader.DecodeVlc(4), Is.EqualTo(123456u));
    Assert.That(reader.GetBits(6), Is.EqualTo(0x2Au));
  }
}
