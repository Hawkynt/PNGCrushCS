using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using FileFormat.Avi;
using FileFormat.Core;
using Hawkynt.FileFormats.Video;

namespace FileFormat.Codecs.Tests;

/// <summary>
/// Toponoky (LCKK). The pinned hashes and the committed packets were produced by the vendor's own
/// <c>toponoky.dll</c> "1.0 beta" (VideoSoft.org, 2006-12-19), run under Wine through a minimal VfW
/// host, encoding and decoding the synthetic pictures <see cref="_Picture"/> builds; nothing CI can
/// run produces them, so they are committed as captured. Decoded hashes are over the vendor's output
/// DIB read out as top-down RGB, the layout the decoder returns.
/// </summary>
[TestFixture]
public sealed class ToponokyVideoCodecTests {

  private static readonly CodecTag _Tag = CodecTag.FromCharacters("LCKK");

  // ============================================================================================
  // The vendor's packets
  // ============================================================================================

  [TestCase("flat", 16, 8, 1, 0, false, "eb8ba00703977fac182eaa9ecf1481376c8182c996605d7acad78cb62bd60f02")]
  [TestCase("noise", 16, 8, 2, 0, false, "599cc9f4e9568c8b57bb81348ed520ca2d8c89dd8a983ca5fea79980a092c6ae")]
  [TestCase("noise", 3, 1, 10, 0, false, "8312f7eac31a771f7db2ca3a1c65f158092ec04ed7ca74bbdc6111087d32725b")]
  [TestCase("noise", 1, 9, 17, 0, false, "77a9b3d5b20b84e8bce7397d6b38b2b5d7d523fb6fab73bf16346cc7d9eb9d1d")]
  [TestCase("hramp", 33, 17, 4, 0, false, "7a3a47b006e2e9970ecb02b99a73b3bf56d7062ce3d27e12320ca2ce9b939618")]
  [TestCase("amp4", 31, 13, 23, 0, false, "0ed985a3f4bb7951c3424d8ccfc58cc4e4f2a919b786a801f55e107cea214042")]
  [TestCase("amp90", 27, 19, 26, 0, false, "49d5c90fc59fa690826a56cc608bcc4936ef59adbef7fd70fa507072d2c9b4c0")]
  [TestCase("amp2", 7, 200, 28, 0, false, "eb82c45ec53668b778460c9401d6558fd0754eec4e01ae7683d55a7279fce784")]
  [TestCase("noise", 100, 80, 27, 0, false, "97c8b396759f4207bd857303676ec0c2ad9bb2bd9009b7bfffe78ca63c817c19")]
  [TestCase("smooth", 32, 24, 20, 2, false, "7f604736f6d73b0ab1e89b2acb7c727bc8ed36df79a63ad95512547b615174eb")]
  [TestCase("smooth", 320, 240, 19, 0, false, "19d0fd0ac18482f25d67a0557f3c4989ecdd20f51ebea21dd89ea5017c0e6ca5")]
  [Category("Unit")]
  public void FastLosslessEncoderWritesTheVendorsBytes(string kind, int width, int height, int seed, int frame, bool padFill, string vendorSha256) {
    var picture = _Picture(kind, width, height, seed + 1000 * frame, padFill);
    var encoder = ToponokyVideoEncoder.Create(_Stream(width, height));

    Assert.That(encoder.TryEncode(picture, 0, out var packet), Is.True);
    Assert.That(packet.IsKeyFrame, Is.True);
    Assert.That(Convert.ToHexStringLower(SHA256.HashData(packet.Data.Span)), Is.EqualTo(vendorSha256));

    var decoder = ToponokyVideoDecoder.Create(encoder.DescribeStream());
    Assert.That(decoder.TryDecode(packet, out var decoded), Is.True);
    Assert.That(decoded.PixelData, Is.EqualTo(picture.PixelData));
  }

  [TestCase("flat", 16, 8, 1, 0, false, "0e5fdd9db5cc8e899ce2429e346b1f76272deebf59d574b6bfb34edd9e0e022a")]
  [TestCase("noise", 16, 8, 2, 0, false, "c240484b0e80a35a7aebf45c4f7198b184aefe565179f716b1724728ce06304d")]
  [TestCase("noise", 3, 1, 10, 0, false, "daa512f256de9a42b12a7f04c6e0913a87a5f959ae29309ca8ba5e0afd275274")]
  [TestCase("hramp", 33, 17, 4, 0, false, "d388a198ec9b9ad01f6cfd08a26040cf253ef61ca65e9aa03b66a63af4007d73")]
  [TestCase("amp4", 31, 13, 23, 0, false, "3783df7708c66b294cc9732e2eff87c3f6c6d9a12df8b64dd6e350b5a413eee8")]
  [TestCase("amp90", 27, 19, 26, 0, false, "d8899c1ac0059436ec0c3f64fe5fff64d60019a5463da2a581cc821d8373c6d9")]
  [TestCase("amp2", 7, 200, 28, 0, false, "21332d8d97495f06321e81076caac24839629021b2cc652945bd4ded29987991")]
  [TestCase("smooth", 15, 7, 16, 0, true, "890e9905ea00b4c6a49363b03502ef90064f2d9b72d78693790421c44ae471c3")]
  [TestCase("noise", 100, 80, 27, 0, false, "3e26119e6baeec05bce47f41096195a1da34845f2c9b5d43bb933a94e1d4b73a")]
  [TestCase("smooth", 32, 24, 20, 2, false, "9095774390df547c9e943156792d11da87372668b4e0f810ed65c48e4440a55c")]
  [TestCase("smooth", 320, 240, 19, 0, false, "cc46a643e6ab6172712094306b5956b65cde1aa7e1290f06ccbd68fe1b8c90ba")]
  [Category("Unit")]
  public void SlowLosslessEncoderWritesTheVendorsBytes(string kind, int width, int height, int seed, int frame, bool padFill, string vendorSha256) {
    var picture = _Picture(kind, width, height, seed + 1000 * frame, padFill);
    var encoder = ToponokyVideoEncoder.Create(_Stream(width, height, [0, 0, 0, 1, 1]));
    var format = encoder.DescribeStream().CodecPrivateData.Span;
    Assert.That(BinaryPrimitives.ReadUInt32LittleEndian(format[46..]), Is.EqualTo(0), "slow");

    Assert.That(encoder.TryEncode(picture, 0, out var packet), Is.True);
    Assert.That(Convert.ToHexStringLower(SHA256.HashData(packet.Data.Span)), Is.EqualTo(vendorSha256));

    var decoder = ToponokyVideoDecoder.Create(encoder.DescribeStream());
    Assert.That(decoder.TryDecode(packet, out var decoded), Is.True);
    Assert.That(decoded.PixelData, Is.EqualTo(picture.PixelData));
  }

  [Test]
  [Category("Unit")]
  public void SlowLosslessEncoderReproducesTheCommittedVendorPackets() {
    foreach (var entry in _VENDOR_PACKETS.Cast<object[]>().Where(e => ((string)e[0]).StartsWith("slow", StringComparison.Ordinal))) {
      var (width, height) = ((int)entry[3], (int)entry[4]);
      var picture = _Picture((string)entry[2], width, height, (int)entry[5], (bool)entry[6]);
      var encoder = ToponokyVideoEncoder.Create(_Stream(width, height, (int[])entry[1]));
      Assert.That(encoder.TryEncode(picture, 0, out var packet), Is.True);
      Assert.That(packet.Data.ToArray(), Is.EqualTo(Convert.FromBase64String((string)entry[7])), (string)entry[0]);
    }
  }

  [Test]
  [Category("Unit")]
  public void LossyTargetConfigurationIsWrittenFastLossless() {
    var encoder = ToponokyVideoEncoder.Create(_Stream(16, 8, [1, 1, 0, 1, 3]));
    var format = encoder.DescribeStream().CodecPrivateData.Span;
    Assert.That(BinaryPrimitives.ReadUInt32LittleEndian(format[42..]), Is.EqualTo(0), "lossless");
    Assert.That(BinaryPrimitives.ReadUInt32LittleEndian(format[46..]), Is.EqualTo(1), "fast");
  }

  [Test]
  [Category("Unit")]
  public void StreamFormatIsTheVendorsTwoHundredAndTwoBytes() {
    var format = ToponokyVideoEncoder.Create(_Stream(33, 17)).DescribeStream().CodecPrivateData.ToArray();

    Assert.Multiple(() => {
      Assert.That(format, Has.Length.EqualTo(202));
      Assert.That(Convert.ToHexStringLower(SHA256.HashData(format)), Is.EqualTo("2e1b4f3535bec474a1bc686f33a8321cb6052c5c9a7f4b3da54724c0ddc9776f"));
      Assert.That(BinaryPrimitives.ReadUInt32LittleEndian(format.AsSpan(42)), Is.EqualTo(0), "lossless");
      Assert.That(BinaryPrimitives.ReadUInt32LittleEndian(format.AsSpan(46)), Is.EqualTo(1), "fast");
    });
  }

  /// <summary>
  /// One small vendor packet per other mode: (mode, picture, packet, SHA-256 of the vendor's decode).
  /// Lossy modes are (lossy, speed, resample, luma step, chroma step) records as the vendor writes them
  /// for quality 0 (1, 3), 1 (3, 5), 2 (5, 7) and the out-of-range 3 (1, 1).
  /// </summary>
  private static readonly object[] _VENDOR_PACKETS = [
    new object[] { "slow lossless 6x5", new[] { 0, 0, 0, 1, 1 }, "smooth", 6, 5, 14, false,
      "AAEAAAAAAAAAAAAAAAAAAAAAAAAAAAAAOBwAAAAAdHB5HmhgCABj4MK0AVHTFkBQvAWAvAEASNcAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAABzGLIMA0cG5ivtJjKLvG0Au4IIrKUF4OgBAKGeAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAMCBgQF9ZMOHn5+eqEDAY4DbALRATKMfGQDkoPPBx624AAABMAAAAAA==",
      "ec7a3328dac3b0eb9c7ac00d61e32375085dc98c2d52c311b20dbba824998930" },
    new object[] { "slow lossless 15x7", new[] { 0, 0, 0, 1, 1 }, "smooth", 15, 7, 16, true,
      "AAAAAAAAAAAAAAAAAAADAAAAAAAAAAAAgRwAACuIFaRu4Wq3EBDs3EAhlA4RhpIKvolNhUAhZDBCBCk0GDGE80GQoFkl72oBque08w4QBS+ywpS64u1YRTstRkcgAKEhAAAAAAAAAAAgAAAAAAAAAAAAACBVVVUVgqSgQUsZzyjA3R0fcMn2jKpJYwqP//jyG+pxLkMJlJUwVF+QIJ7GtQDXudSxZq1ZN/6NimteYHg6NUBo6gu4knLlAxzuCrApAEBVDQAAQAAAAAAAgAAAAAAAAAAAAAAAAAAAAL+srw8AsLCAUBCAoKCAIBAgoC+QBkAwkI4FbJWNGRLWIpMTalyAmLESsHtb1AkgaavJU5UmRzaiwtWoASuFLHALkiEkRd0VKAgIkLIM4kWa1HrG34GmZQUAAIBSAAAAAA==",
      "c804e404975217ba0e71055f2936da64b5e67b4c3ee866ff3f9785460a4a09ad" },
    new object[] { "lossy q0 15x7", new[] { 1, 1, 0, 1, 3 }, "smooth", 15, 7, 16, true,
      "V5yDFqhm0cNp8gLMKo07IgZ6aBCVqsqOYD9IdAJzewkywEoMowjqgjzAkznhyfDgRVos11OoEEjPrPCQ4wC7ATNJhJMhZkhISsGF1z2ll6nSM2PAE6QATNyjvoKdo56lJBqo1jWyksh1fr2s1epAA3ybkvGCrEhgbGgCbim2gP/cJEDAY62PkhFIupcGlFcDFG98IIQDEvgSWhKZ+xG5oVgnHJAtDQlfSMoAcBCuBg04BXAPMGCo22FoURb+PACUAAAA4AAAAAA=",
      "24c2ad5ae0a3fea472d9c4264005d11b419c341acaa65e371f3bd27bf043c260" },
    new object[] { "lossy q1 7x7", new[] { 1, 1, 0, 3, 5 }, "noise", 7, 7, 15, false,
      "NxSyDF0OLq+WoZUUcxKqSGXNe1zj9g4qilR57/kEVyVoLCX/ZK0Ks/9/yAqCxkThIIH9fWIAglIr7ORMMz57A0oULDMypYCtuSbkZzEGqmrQSn5LBeYakMRD3CkHqnjnE4URvPJCQvEEEcYAINTgJ4zWQPMA1w1Qc4D4ToSlaIRqN3wKveJRCkg+6QUAAAAA",
      "1414f0423a2a10679ed40aa79d7eac88fb3cbefe79d4b23bab4b2d04e335171f" },
    new object[] { "lossy q2 15x7", new[] { 1, 1, 0, 5, 7 }, "smooth", 15, 7, 16, true,
      "X3GCBHakxAoI9HAGqtcBF90LwDZrAQroLGfbEEgB1g59JQkQws8AXiQ3CQUikLakQARggTXYV3AEBtwNcGuTyLOwDgoAZzaJWfiSwzo4wPX8YFz1xcEBE0ROOXyTyAQFHRRgPRHAPGFfk1AAZNi9Cu02IGAAgNNcAAAAAA==",
      "7fb379d057a90f38c237843c07924e9c25b893ffc6cf519276fc4a20ab0737c5" },
    new object[] { "lossy q3 5x3", new[] { 1, 1, 0, 1, 1 }, "noise", 5, 3, 13, false,
      "97L9HllUlJDrkJXd9FCn1/Qn/H6QQiHMyRnQG+UyiFELVVSAglcd7yvqREYy6xpiQaOxqHNRGQ3uc1RyR65SiaKnJ6KuoUg3AA3qsgAAAAA=",
      "afddc882543f8aa847d6c2dd78b23f54659e607c44330871a33dd427fb4d88c4" },
    new object[] { "lossy q0 resampled 15x7", new[] { 1, 1, 1, 1, 3 }, "smooth", 15, 7, 16, true,
      "FRyCFld4JIwCVZUKoarFAFN4AAg552hvMu3AH7QdMED/HNHkXOlRSDkAQKIpGmSaV5uE1RQUGTV9iDhApVAVNRm2YTgFEmiycbqSQuBI+6wJIFkEkwBKULkRgMkkGAAAAPDVrgJAIqsEwISu0gogWQAOAJkAAAAA",
      "4de47148a8dbf0214a9e3318068fe51f5434f50ca86011bd58679dc8b44008fa" },
    new object[] { "lossy q1 resampled 7x7", new[] { 1, 1, 1, 3, 5 }, "noise", 7, 7, 15, false,
      "G3IwDAspVfJtQ6oRZ+gDh5YiSQi9zTPUX1IA/UOUqJGehq0sepCUIIQhVLYCcZCiDezthe3aidSZLRCCYAZycINmllTVhK/eUSagWUQmUPmcQLZc+hMk42TZVYEj1oKzQDr5CMAxw6oAAAAA",
      "9944a673ba2f42cf4b2b6828e566d3485baf71909c3fb8bdee73d9ff38dc20be" },
    new object[] { "lossy q2 resampled 6x5", new[] { 1, 1, 1, 5, 7 }, "smooth", 6, 5, 14, false,
      "bAFiBCsQoMgBACAftAKgWGICEaAAEUAEAAAAVAgFACkAAAAAAAAAAA==",
      "ab871608657c6cb83adf85a6a6e21ac3c09c807b5dce4b63857ad60be89e1c33" },
  ];

  [TestCaseSource(nameof(_VENDOR_PACKETS))]
  [Category("Unit")]
  public void DecoderReproducesTheVendorsDecode(string mode, int[] configuration, string kind, int width, int height, int seed, bool padFill,
    string packet, string vendorDecodeSha256) {
    var decoder = ToponokyVideoDecoder.Create(_Stream(width, height, configuration));

    Assert.That(decoder.TryDecode(new(0, Convert.FromBase64String(packet)), out var frame), Is.True);
    Assert.Multiple(() => {
      Assert.That(frame.Format, Is.EqualTo(PixelFormat.Rgb24));
      Assert.That(Convert.ToHexStringLower(SHA256.HashData(frame.PixelData)), Is.EqualTo(vendorDecodeSha256), mode);
      if (configuration[0] == 0)
        Assert.That(frame.PixelData, Is.EqualTo(_Picture(kind, width, height, seed, padFill).PixelData), "lossless");
    });
  }

  /// <summary>
  /// The vendor's slow lossless packet for a 3x5 picture, too small for a single 4x4 block. Its
  /// encoder writes an empty predictor table; its decoder skips that table and shows garbage. This
  /// decoder reads the table and returns the source picture.
  /// </summary>
  [Test]
  [Category("Unit")]
  public void SlowLosslessWithoutBlocksDecodesWhatTheStreamSays() {
    const string vendorPacket =
      "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAoiIAAGOK+YUQB4/HO5/P4SKRgAI24n3vcvC3NgAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAANVVAABnbhjzpwHLz878PMzt+LzQBGif2PQd9PQAAMDYAAAAAAAAAAAAAAAAAAAAAAAAAAAGAAAAeWmMjnNoKEV/gywAt3wvfF3o9JR0dcnaAN+sHQAAAAA=";
    var decoder = ToponokyVideoDecoder.Create(_Stream(3, 5, [0, 0, 0, 1, 1]));

    Assert.That(decoder.TryDecode(new(0, Convert.FromBase64String(vendorPacket)), out var frame), Is.True);
    Assert.That(frame.PixelData, Is.EqualTo(_Picture("noise", 3, 5, 12, false).PixelData));
  }

  [Test]
  [Category("Unit")]
  public void LossyWithoutResamplingShearsOddWidthsAsTheVendorDoes() {
    // 7x7: rows are 21 bytes padded to 24, and the path writes its 49 triplets as one run, so the
    // last 7 x 3 bytes of the bottom-up DIB, pixels 1 to 6 of the top picture row, stay zero.
    var decoder = ToponokyVideoDecoder.Create(_Stream(7, 7, [1, 1, 0, 3, 5]));
    var packet = Convert.FromBase64String((string)((object[])_VENDOR_PACKETS[3])[7]);

    Assert.That(decoder.TryDecode(new(0, packet), out var frame), Is.True);
    Assert.That(frame.PixelData.AsSpan(3, 18).ToArray(), Is.EqualTo(new byte[18]), "unwritten tail");
  }

  [Test]
  [Category("Unit")]
  public void RadixPackingTableMatchesTheSpecification() {
    // Every alphabet with more than one symbol per group, as M:k/b; all others have k = 1 and
    // b = ceil(log2 M).
    const string listing =
      "3:17/27 5:3/7 6:5/13 7:11/31 9:5/16 10:3/10 11:2/7 12:5/18 13:7/26 14:6/23 17:7/29 18:5/21 19:4/17 20:3/13 21:5/22 "
      + "22:2/9 23:7/32 24:5/23 25:3/14 26:4/19 27:5/24 28:6/29 33:6/31 34:6/31 35:6/31 36:5/26 37:4/21 38:4/21 39:3/16 "
      + "40:3/16 41:5/27 42:5/27 43:2/11 44:2/11 45:2/11 46:5/28 47:5/28 48:5/28 49:3/17 50:3/17 51:4/23 52:4/23 53:4/23 "
      + "54:5/29 55:5/29 65-73:5/31 74-76:4/25 77-80:3/19 81-84:5/32 85-90:2/13 91-101:3/20 102-107:4/27 129-152:4/29 "
      + "153-161:3/22 162-181:2/15 182-203:3/23 204-215:4/31 257-322:3/25 323-362:2/17 363-406:3/26";
    var expected = Enumerable.Range(0, 513).Select(m => (1, ToponokyResidualCoder.Bits(m))).ToArray();
    foreach (var entry in listing.Split(' ')) {
      var parts = entry.Split(':', '/');
      var range = parts[0].Split('-').Select(int.Parse).ToArray();
      for (var m = range[0]; m <= range[^1]; ++m)
        expected[m] = (int.Parse(parts[1]), int.Parse(parts[2]));
    }

    for (var m = 2; m <= 512; ++m)
      Assert.That(ToponokyResidualCoder.RadixGroup(m), Is.EqualTo(expected[m]), $"alphabet {m}");
  }

  // ============================================================================================
  // Round trips
  // ============================================================================================

  [TestCase(3, 1)]
  [TestCase(1, 3)]
  [TestCase(2, 2)]
  [TestCase(7, 3)]
  [TestCase(13, 11)]
  [TestCase(1920, 1080)]
  [Category("Unit")]
  public void FastLosslessRoundTripsExactly(int width, int height) {
    var picture = _Picture("noise", width, height, width + height, false);
    var encoder = ToponokyVideoEncoder.Create(_Stream(width, height));
    var decoder = ToponokyVideoDecoder.Create(encoder.DescribeStream());

    Assert.That(encoder.TryEncode(picture, 0, out var packet), Is.True);
    Assert.That(decoder.TryDecode(packet, out var frame), Is.True);
    Assert.That(frame.PixelData, Is.EqualTo(picture.PixelData));
  }

  [Test]
  [Category("Unit")]
  public void ExtremeColoursRoundTrip() {
    var picture = _Picture("extreme", 24, 10, 9, false);
    var encoder = ToponokyVideoEncoder.Create(_Stream(24, 10));
    var decoder = ToponokyVideoDecoder.Create(encoder.DescribeStream());

    encoder.TryEncode(picture, 0, out var packet);
    decoder.TryDecode(packet, out var frame);
    Assert.That(frame.PixelData, Is.EqualTo(picture.PixelData));
  }

  [Test]
  [Category("Unit")]
  public void FramesAreCodedIndependently() {
    var encoder = ToponokyVideoEncoder.Create(_Stream(16, 8));
    var first = _Picture("noise", 16, 8, 1, false);
    var second = _Picture("smooth", 16, 8, 99, false);

    encoder.TryEncode(first, 0, out var a);
    encoder.TryEncode(second, 1, out var b);
    ToponokyVideoEncoder.Create(_Stream(16, 8)).TryEncode(second, 1, out var c);

    Assert.That(b.Data.ToArray(), Is.EqualTo(c.Data.ToArray()));
    Assert.That(a.Data.ToArray(), Is.Not.EqualTo(b.Data.ToArray()));
  }

  [Test]
  [Category("Unit")]
  public void AviRoundTripThroughTheRegistry() {
    var encoder = ToponokyVideoEncoder.Create(_Stream(13, 6));
    var picture = _Picture("noise", 13, 6, 21, false);
    encoder.TryEncode(picture, 0, out var packet);

    var avi = VideoIO.Mux<AviWriter>([encoder.DescribeStream()], [packet]);
    var stream = VideoFormatRegistry.ReadStreams(avi).Single();
    var decoder = VideoFormatRegistry.CreateDecoder(stream);
    var read = VideoFormatRegistry.ReadPackets(avi).Single();

    Assert.Multiple(() => {
      Assert.That(stream.Codec, Is.EqualTo(_Tag));
      Assert.That(stream.CodecPrivateData.ToArray(), Is.EqualTo(encoder.DescribeStream().CodecPrivateData.ToArray()));
      Assert.That(VideoFormatRegistry.CanEncode(stream), Is.True);
      Assert.That(decoder.TryDecode(read, out var frame), Is.True);
      Assert.That(frame.PixelData, Is.EqualTo(picture.PixelData));
    });
  }

  // ============================================================================================
  // Refusals
  // ============================================================================================

  [TestCase(1, 1)]
  [TestCase(2, 1)]
  [TestCase(1, 2)]
  [Category("Unit")]
  public void PlanesOfTwoSamplesOrFewerAreRefusedByName(int width, int height) {
    Assert.That(Assert.Throws<NotSupportedException>(() => ToponokyVideoEncoder.Create(_Stream(width, height)))!.Message, Does.Contain("Toponoky"));
    Assert.Throws<NotSupportedException>(() => ToponokyVideoDecoder.Create(_Stream(width, height)));
  }

  [Test]
  [Category("Unit")]
  public void ResampledChromaOfTwoSamplesIsRefused()
    => Assert.Throws<NotSupportedException>(() => ToponokyVideoDecoder.Create(_Stream(3, 1, [1, 1, 1, 1, 3])));

  [Test]
  [Category("Unit")]
  public void SlowLosslessOnePixelWideIsRefused()
    => Assert.Throws<NotSupportedException>(() => ToponokyVideoDecoder.Create(_Stream(1, 9, [0, 0, 0, 1, 1])));

  [TestCase(100000, 100000)]
  [TestCase(8192, 4096)]
  [Category("Unit")]
  public void AbsurdGeometryIsRefusedBeforeAllocating(int width, int height) {
    Assert.Throws<NotSupportedException>(() => ToponokyVideoDecoder.Create(_Stream(width, height)));
    Assert.Throws<NotSupportedException>(() => ToponokyVideoEncoder.Create(_Stream(width, height)));
  }

  [Test]
  [Category("Unit")]
  public void EmptyGeometryIsRefused()
    => Assert.Throws<InvalidDataException>(() => ToponokyVideoDecoder.Create(_Stream(0, 4)));

  [Test]
  [Category("Unit")]
  public void StreamWithoutTheConfigurationIsRefused() {
    var full = _Stream(16, 8);
    var bare = new MediaStreamInfo {
      Index = 0, Kind = full.Kind, Codec = full.Codec, Width = full.Width, Height = full.Height, BitsPerPixel = 24, CodecPrivateData = new byte[40],
    };
    Assert.That(Assert.Throws<InvalidDataException>(() => ToponokyVideoDecoder.Create(bare))!.Message, Does.Contain("LCKK"));
  }

  [TestCase(2, 1, 0, 1, 1)]
  [TestCase(1, 0, 0, 1, 3)]
  [TestCase(1, 1, 0, 0, 3)]
  [TestCase(1, 1, 2, 1, 3)]
  [Category("Unit")]
  public void ConfigurationsWithoutAVendorCoderAreRefused(int lossy, int speed, int resample, int luma, int chroma)
    => Assert.Throws<NotSupportedException>(() => ToponokyVideoDecoder.Create(_Stream(16, 8, [lossy, speed, resample, luma, chroma])));

  [Test]
  [Category("Unit")]
  public void EncoderRefusesLossyColourConversion() {
    var encoder = ToponokyVideoEncoder.Create(_Stream(2, 2));
    var deep = new RawImage { Width = 2, Height = 2, Format = PixelFormat.Rgb48, PixelData = new byte[24] };
    Assert.Throws<NotSupportedException>(() => encoder.TryEncode(deep, 0, out _));
  }

  [Test]
  [Category("Unit")]
  public void DamagedPacketsNeverFailOutsideTheContract() {
    var random = new Random(5);
    foreach (object[] vector in _VENDOR_PACKETS) {
      var configuration = (int[])vector[1];
      var (width, height) = ((int)vector[3], (int)vector[4]);
      var good = Convert.FromBase64String((string)vector[7]);
      var decoder = ToponokyVideoDecoder.Create(_Stream(width, height, configuration));
      for (var trial = 0; trial < 150; ++trial) {
        var damaged = (byte[])good.Clone();
        if (trial % 3 == 0)
          damaged = damaged[..random.Next(0, damaged.Length)];
        else
          for (var flips = 1 + trial % 4; flips > 0; --flips)
            damaged[random.Next(damaged.Length)] ^= (byte)(1 << random.Next(8));

        try {
          decoder.TryDecode(new(0, damaged), out var frame);
          Assert.That(frame.PixelData, Has.Length.EqualTo(width * height * 3));
        } catch (InvalidDataException) {
          // The documented refusal.
        }
      }
    }
  }

  // ============================================================================================
  // Helpers
  // ============================================================================================

  private static MediaStreamInfo _Stream(int width, int height, int[]? configuration = null) {
    var format = new byte[202];
    var record = configuration ?? [0, 1, 0, 1, 1];
    for (var i = 0; i < 5; ++i)
      BinaryPrimitives.WriteUInt32LittleEndian(format.AsSpan(42 + 4 * i), (uint)record[i]);

    return new() {
      Index = 0,
      Kind = MediaStreamKind.Video,
      Codec = _Tag,
      Handler = _Tag,
      Width = width,
      Height = height,
      BitsPerPixel = 24,
      CodecPrivateData = format,
      TimeBase = new Rational(1, 25),
      FrameRate = new Rational(25, 1),
    };
  }

  /// <summary>
  /// The pictures the vendor DLL was given, built as bottom-up BGR DIBs with rows padded to four
  /// bytes and returned as top-down RGB. Bytes come from a 32-bit linear congruential generator
  /// (x = x * 1103515245 + 12345, byte = bits 16-23), drawn only by the kinds that use it and, with
  /// <paramref name="padFill"/>, for each row's padding after its pixels. Frame n of a clip uses
  /// seed + 1000n.
  /// </summary>
  private static RawImage _Picture(string kind, int width, int height, int seed, bool padFill) {
    var state = (uint)seed;
    int Next() {
      state = state * 1103515245u + 12345u;
      return (int)((state >> 16) & 0xFF);
    }

    var stride = (3 * width + 3) & ~3;
    var dib = new byte[stride * height];
    for (var y = 0; y < height; ++y) {
      for (var x = 0; x < width; ++x)
        for (var c = 0; c < 3; ++c) {
          var value = kind switch {
            "flat" => new[] { 0x80, 0x40, 0xC0 }[c],
            "hramp" => x * 7 + c * 40,
            "noise" => Next(),
            "smooth" => x * 2 + y * 3 + c * 50 + Next() % 9 - 4,
            "extreme" => ((x + y + c) & 1) != 0 ? 255 : 0,
            _ when kind.StartsWith("amp", StringComparison.Ordinal) => _Amplitude(int.Parse(kind[3..]), x, y, c, Next()),
            _ => throw new ArgumentException(kind),
          };
          dib[y * stride + 3 * x + c] = (byte)value;
        }

      if (padFill)
        for (var p = 3 * width; p < stride; ++p)
          dib[y * stride + p] = (byte)Next();
    }

    var rgb = new byte[width * height * 3];
    for (var y = 0; y < height; ++y)
      for (var x = 0; x < width; ++x) {
        var source = (height - 1 - y) * stride + 3 * x;
        var target = (y * width + x) * 3;
        rgb[target] = dib[source + 2];
        rgb[target + 1] = dib[source + 1];
        rgb[target + 2] = dib[source];
      }

    return new() { Width = width, Height = height, Format = PixelFormat.Rgb24, PixelData = rgb };
  }

  private static int _Amplitude(int amplitude, int x, int y, int c, int next)
    => 128 + (x * 9 + y * 4) % 61 - 30 + next % (2 * amplitude + 1) - amplitude + c * 20;
}
