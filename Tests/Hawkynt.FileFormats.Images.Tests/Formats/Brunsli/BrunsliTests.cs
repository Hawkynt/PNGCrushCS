using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using FileFormat.Core;
using FileFormat.Jpeg;
using Hawkynt.FileFormats.Images;

namespace FileFormat.Brunsli.Tests;

[TestFixture]
public sealed class BrunsliTests {

  private static IEnumerable<TestCaseData> OracleFiles() {
    yield return new TestCaseData(BrunsliFixtures.TestOrigJpeg, BrunsliFixtures.TestOrigBrunsli).SetName("{m}(baseline)");
    yield return new TestCaseData(BrunsliFixtures.TestImgIntJpeg, BrunsliFixtures.TestImgIntBrunsli).SetName("{m}(restart markers)");
    yield return new TestCaseData(BrunsliFixtures.TestImgPJpeg, BrunsliFixtures.TestImgPBrunsli).SetName("{m}(progressive)");
    yield return new TestCaseData(BrunsliFixtures.TestImgAriJpeg, BrunsliFixtures.TestImgAriFallback).SetName("{m}(stored arithmetic JPEG)");
  }

  [TestCaseSource(nameof(OracleFiles))]
  [Category("Unit")]
  public void ReadingRebuildsTheJpegTheReferenceDecoderRebuilds(byte[] jpeg, byte[] brunsli)
    => Assert.That(BrunsliReader.ToJpeg(brunsli), Is.EqualTo(jpeg));

  [TestCaseSource(nameof(OracleFiles))]
  [Category("Unit")]
  public void PackingProducesTheReferenceEncodersBytes(byte[] jpeg, byte[] brunsli)
    => Assert.That(BrunsliWriter.Pack(jpeg), Is.EqualTo(brunsli));

  [Test]
  [Category("Unit")]
  public void AnArithmeticJpegIsStoredWhole() {
    Assert.That(BrunsliWriter.TryPack(BrunsliFixtures.TestImgAriJpeg), Is.Null);
    var file = BrunsliReader.FromBytes(BrunsliFixtures.TestImgAriFallback);
    Assert.That(file.IsFallback, Is.True);
    Assert.That(file.JpegBytes, Is.EqualTo(BrunsliFixtures.TestImgAriJpeg));
  }

  [Test]
  [Category("Unit")]
  public void AFallbackStreamOfAModelledJpegCarriesItsHeader() {
    var wrapped = BrunsliWriter.Wrap(BrunsliFixtures.TestOrigJpeg);
    // BrunsliEncodeJpegBypass made these 21 bytes in front of testorig.jpg.
    var prefix = Convert.FromHexString("0A0442D2D54E120A08E30110950118062011" + "4A8A2D");
    Assert.That(wrapped.AsSpan(0, prefix.Length).ToArray(), Is.EqualTo(prefix));
    Assert.That(wrapped.AsSpan(prefix.Length).ToArray(), Is.EqualTo(BrunsliFixtures.TestOrigJpeg));

    var file = BrunsliReader.FromBytes(wrapped);
    Assert.That(file.IsFallback, Is.True);
    Assert.That((file.Width, file.Height), Is.EqualTo((227, 149)));
  }

  [Test]
  [Category("Unit")]
  public void TheHeaderGivesTheSize() {
    var info = BrunsliFile.ReadImageInfo(BrunsliFixtures.TestOrigBrunsli);
    Assert.That(info, Is.Not.Null);
    Assert.That((info!.Value.Width, info.Value.Height, info.Value.BitsPerPixel), Is.EqualTo((227, 149, 24)));
    Assert.That(info.Value.Compression, Is.EqualTo("Brunsli"));
    Assert.That(BrunsliFile.ReadImageInfo(BrunsliFixtures.TestImgAriFallback)!.Value.Compression, Is.EqualTo("Brunsli (stored JPEG)"));
    Assert.That(BrunsliFile.ReadImageInfo(BrunsliFixtures.TestOrigJpeg), Is.Null);
  }

  [Test]
  [Category("Unit")]
  public void PixelsAreThoseOfTheJpeg() {
    var image = BrunsliFile.ToRawImage(BrunsliReader.FromBytes(BrunsliFixtures.TestImgPBrunsli));
    var expected = JpegFile.ToRawImage(JpegReader.FromSpan(BrunsliFixtures.TestImgPJpeg));
    Assert.That((image.Width, image.Height, image.Format), Is.EqualTo((expected.Width, expected.Height, expected.Format)));
    Assert.That(image.PixelData, Is.EqualTo(expected.PixelData));
  }

  private static RawImage _Gradient(int width, int height) {
    var data = new byte[width * height * 3];
    for (var y = 0; y < height; ++y)
      for (var x = 0; x < width; ++x) {
        var at = (y * width + x) * 3;
        data[at] = (byte)(x * 255 / (width - 1));
        data[at + 1] = (byte)(y * 255 / (height - 1));
        data[at + 2] = (byte)((x ^ y) * 4);
      }

    return new() { Width = width, Height = height, Format = PixelFormat.Rgb24, PixelData = data };
  }

  [Test]
  [Category("Unit")]
  public void APictureRoundTripsThroughOurJpegWriter() {
    var file = BrunsliFile.FromRawImage(_Gradient(61, 37));
    var packed = BrunsliWriter.ToBytes(file);
    Assert.That(packed.AsSpan(0, 6).ToArray(), Is.EqualTo(new byte[] { 0x0A, 0x04, 0x42, 0xD2, 0xD5, 0x4E }));
    var read = BrunsliReader.FromBytes(packed);
    Assert.That(read.IsFallback, Is.False);
    Assert.That(read.JpegBytes, Is.EqualTo(file.JpegBytes));
    Assert.That((read.Width, read.Height), Is.EqualTo((61, 37)));

    var image = BrunsliFile.ToRawImage(read);
    Assert.That((image.Width, image.Height), Is.EqualTo((61, 37)));
  }

  /// <summary>Our JPEG writer's output for <see cref="_Gradient"/>(160, 96), packed: cbrunsli made the same file.</summary>
  /// <remarks>
  /// Captured by running cbrunsli and dbrunsli (google/brunsli c18b9625) on the JPEG this test builds:
  /// cbrunsli wrote a file with this SHA-256, and dbrunsli restored it to the JPEG byte for byte.
  /// The tools cannot run in CI, so the hashes stand in for them.
  /// </remarks>
  [Test]
  [Category("Unit")]
  public void PackingOurOwnJpegMatchesTheReferenceEncoder() {
    var jpeg = BrunsliFile.FromRawImage(_Gradient(160, 96)).JpegBytes;
    var packed = BrunsliWriter.Pack(jpeg);
    Assert.That(Convert.ToHexString(SHA256.HashData(jpeg)), Is.EqualTo(_OWN_JPEG_SHA256), "our JPEG writer changed; recapture");
    Assert.That(Convert.ToHexString(SHA256.HashData(packed)), Is.EqualTo(_OWN_BRUNSLI_SHA256));
  }

  private const string _OWN_JPEG_SHA256 = "292B9EB1AA48D7D3A54BC1453DCBC794F796FF3F9FAA35C3E31BBA770D967270";
  private const string _OWN_BRUNSLI_SHA256 = "A2B48019D060AF9C6D867C21F2D4A7DC677BB9B6440EF2FD81D9CBB376FAA984";

  [Test]
  [Category("Unit")]
  public void ItIsDetectedBySignatureAndDoesNotTakeOtherFiles() {
    Assert.That(FormatRegistry.DetectFromBytes(BrunsliFixtures.TestOrigBrunsli), Is.EqualTo(ImageFormat.Brunsli));
    Assert.That(FormatRegistry.DetectFromBytes(BrunsliFixtures.TestImgAriFallback), Is.EqualTo(ImageFormat.Brunsli));
    Assert.That(FormatRegistry.DetectFromBytes(BrunsliFixtures.TestOrigJpeg), Is.EqualTo(ImageFormat.Jpeg));

    var other = BrunsliFixtures.TestOrigBrunsli;
    other[2] ^= 0x20;
    Assert.That(FormatRegistry.DetectFromBytes(other), Is.Not.EqualTo(ImageFormat.Brunsli));
  }

  [Test]
  [Category("Unit")]
  public void ForeignDataIsRefused() {
    Assert.Throws<InvalidDataException>(() => BrunsliReader.FromBytes(BrunsliFixtures.TestOrigJpeg));
    Assert.Throws<InvalidDataException>(() => BrunsliReader.FromBytes([]));
    Assert.Throws<InvalidDataException>(() => BrunsliReader.FromBytes([0x0A, 0x04, 0x42, 0xD2, 0xD5, 0x4E]));
  }

  [Test]
  [Category("Unit")]
  public void EveryTruncationIsRefused() {
    foreach (var source in new[] { BrunsliFixtures.TestOrigBrunsli, BrunsliFixtures.TestImgPBrunsli, BrunsliFixtures.TestImgAriFallback })
      for (var length = 0; length < source.Length; length += length < 64 ? 1 : 37) {
        var cut = source.AsSpan(0, length).ToArray();
        Assert.Throws<InvalidDataException>(() => BrunsliReader.FromBytes(cut), $"length {length}");
      }
  }

  /// <summary>Replaces the header section of <paramref name="source"/>.</summary>
  private static byte[] _WithHeader(byte[] source, int width, int height, int versionAndComponents, int subsampling) {
    var header = new List<byte>();
    void Value(int tag, long value) {
      header.Add((byte)(tag << 3));
      do {
        header.Add((byte)((int)(value & 0x7F) + (value >= 128 ? 0x80 : 0)));
        value >>= 7;
      } while (value > 0);
    }

    Value(1, width);
    Value(2, height);
    Value(3, versionAndComponents);
    Value(4, subsampling);
    var output = new List<byte>(source.AsSpan(0, 6).ToArray()) { 0x12, (byte)header.Count };
    output.AddRange(header);
    output.AddRange(source.AsSpan(8 + source[7]).ToArray());
    return output.ToArray();
  }

  [TestCase(65535, 65535, 0x0A, 0x000000, TestName = "{m}(65535 square, three components)")]
  [TestCase(65535, 65535, 0x0A, 0x111111, TestName = "{m}(65535 square, 2x2 sampling)")]
  [TestCase(8192, 4096, 0x0A, 0x000000, TestName = "{m}(more blocks than the DC section can code)")]
  [TestCase(4096, 4096, 0x08, 0x00, TestName = "{m}(one component)")]
  [Category("Unit")]
  public void AbsurdSizesAreRefusedBeforeAllocating(int width, int height, int versionAndComponents, int subsampling) {
    var data = _WithHeader(BrunsliFixtures.TestOrigBrunsli, width, height, versionAndComponents, subsampling);
    var before = GC.GetAllocatedBytesForCurrentThread();
    Assert.Throws<InvalidDataException>(() => BrunsliReader.FromBytes(data));
    Assert.That(GC.GetAllocatedBytesForCurrentThread() - before, Is.LessThan(16L << 20));
  }

  [Test]
  [Category("Unit")]
  public void CorruptedStreamsFailCleanly() {
    var random = new Random(542);
    foreach (var source in new[] { BrunsliFixtures.TestOrigBrunsli, BrunsliFixtures.TestImgIntBrunsli, BrunsliFixtures.TestImgPBrunsli })
      for (var round = 0; round < 150; ++round) {
        var data = (byte[])source.Clone();
        var flips = 1 + random.Next(4);
        for (var i = 0; i < flips; ++i) {
          var at = random.Next(6, data.Length);
          data[at] ^= (byte)(1 << random.Next(8));
        }

        var before = GC.GetAllocatedBytesForCurrentThread();
        try {
          BrunsliReader.FromBytes(data);
        } catch (InvalidDataException) {
        }

        Assert.That(GC.GetAllocatedBytesForCurrentThread() - before, Is.LessThan(64L << 20), $"round {round}");
      }
  }
}
