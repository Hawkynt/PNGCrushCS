using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using FileFormat.Core;
using FileFormat.Heif;
using NUnit.Framework;

namespace FileFormat.Heif.Tests;

/// <summary>HEIF items and image sequences coded with H.266.</summary>
/// <remarks>
/// <c>Fixtures/make-vvc.sh</c> makes the files; each <c>.rgb</c> is the picture libheif 1.23.7 shows with VVdeC. The
/// two spread halved chroma differently, which the slow colours of the pictures keep within a few levels; the file
/// from libheif's corpus has steeper ones.
/// </remarks>
[TestFixture]
public sealed class VvcItemTests {

  private static byte[] _Fixture(string name) {
    var path = Path.Combine(TestContext.CurrentContext.TestDirectory, "Fixtures", "Heif", name);
    Assert.That(File.Exists(path), Is.True, $"Test fixture missing: {path}");
    return File.ReadAllBytes(path);
  }

  private static int _WorstDifference(ReadOnlySpan<byte> actual, ReadOnlySpan<byte> expected) {
    Assert.That(actual.Length, Is.EqualTo(expected.Length));
    var worst = 0;
    for (var i = 0; i < actual.Length; ++i)
      worst = Math.Max(worst, Math.Abs(actual[i] - expected[i]));
    return worst;
  }

  [TestCase("vvc_odd", 50, 38, 4, TestName = "{m}(padded to whole blocks and cut by a clean aperture)")]
  [TestCase("vvc_grid", 64, 64, 4, TestName = "{m}(grid of tiles)")]
  [TestCase("vvc_grey", 50, 38, 0, TestName = "{m}(monochrome)")]
  [TestCase("vvc_deep", 50, 38, 9, TestName = "{m}(10 bits 4:2:0)")]
  [TestCase("vvc_444", 48, 32, 1, TestName = "{m}(10 bits 4:4:4)")]
  [TestCase("vvc_rgb", 32, 24, 0, TestName = "{m}(lossless RGB)")]
  [TestCase("vvc_corpus", 32, 32, 11, TestName = "{m}(from libheif's corpus)")]
  [Category("Conformance")]
  public void GivenAnItem_WhenRead_ThenItShowsWhatLibheifShows(string name, int width, int height, int tolerance) {
    var file = HeifReader.FromBytes(_Fixture(name + ".heif"));

    Assert.Multiple(() => {
      Assert.That((file.Width, file.Height), Is.EqualTo((width, height)));
      Assert.That(file.Compression, Is.EqualTo(HeifCompression.Vvc));
      Assert.That(HeifFile.ImageCount(file), Is.EqualTo(1));
      Assert.That(_WorstDifference(file.PixelData, _Fixture(name + ".rgb")), Is.LessThanOrEqualTo(tolerance));
    });
  }

  [Test]
  [Category("Conformance")]
  public void GivenASequence_WhenRead_ThenItsFramesAreWhatLibheifShows() {
    var file = HeifReader.FromBytes(_Fixture("vvc_seq.heif"));
    var expected = _Fixture("vvc_seq.rgb");

    Assert.That(file.SequenceRefusal, Is.Null);
    Assert.That(file.Frames, Has.Count.EqualTo(5));
    Assert.That(file.Frames.Select(f => (f.Width, f.Height, f.DurationMilliseconds)), Is.All.EqualTo((48, 32, 100)));
    const int size = 48 * 32 * 3;
    for (var i = 0; i < 5; ++i)
      Assert.That(_WorstDifference(file.Frames[i].PixelData, expected.AsSpan(i * size, size)), Is.LessThanOrEqualTo(6), $"frame {i}");
  }

  [TestCase("vvc_odd")]
  [TestCase("vvc_grid")]
  [TestCase("vvc_deep")]
  [TestCase("vvc_seq")]
  public void GivenAFile_WhenOnlyItsHeaderIsRead_ThenSizeCodecAndCountAreThoseOfTheDecodedFile(string name) {
    var bytes = _Fixture(name + ".heif");
    var file = HeifReader.FromBytes(bytes);
    var info = HeifReader.ReadImageInfo(bytes);

    Assert.That(info, Is.Not.Null);
    Assert.That(
      (info!.Value.Width, info.Value.Height, info.Value.Compression, info.Value.FrameCount),
      Is.EqualTo((file.Width, file.Height, "VVC", HeifFile.ImageCount(file))));
  }

  /// <summary>Nokia's files state the coded size in ispe and ignore the conformance window of the stream.</summary>
  [Test]
  public void GivenASizeThatIgnoresTheConformanceWindow_WhenRead_ThenTheWholeCodedPictureIsShown() {
    var bytes = _Fixture("vvc_deep.heif");
    var inside = HeifReader.FromBytes(bytes);
    var ispe = bytes.AsSpan().IndexOf("ispe"u8);
    BinaryPrimitives.WriteInt32BigEndian(bytes.AsSpan(ispe + 8), 56);
    BinaryPrimitives.WriteInt32BigEndian(bytes.AsSpan(ispe + 12), 40);

    var whole = HeifReader.FromBytes(bytes);

    Assert.That((whole.Width, whole.Height), Is.EqualTo((56, 40)));
    // The last column and row inside the window spread their chroma from outside it now.
    for (var y = 0; y < 37; ++y)
      Assert.That(
        whole.PixelData.AsSpan(y * 56 * 3, 49 * 3).SequenceEqual(inside.PixelData.AsSpan(y * 50 * 3, 49 * 3)), Is.True, $"row {y}");
  }

  [Test]
  public void GivenASizeThatIsNeither_WhenRead_ThenItIsRefused() {
    var bytes = _Fixture("vvc_deep.heif");
    BinaryPrimitives.WriteInt32BigEndian(bytes.AsSpan(bytes.AsSpan().IndexOf("ispe"u8) + 8), 52);
    Assert.Throws<InvalidDataException>(() => HeifReader.FromBytes(bytes));
  }

  [Test]
  public void GivenASizeBeyondEveryPicture_WhenRead_ThenItIsRefused() {
    var bytes = _Fixture("vvc_deep.heif");
    BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(bytes.AsSpan().IndexOf("ispe"u8) + 8), 0xFFFFFFFF);
    Assert.Throws<InvalidDataException>(() => HeifReader.FromBytes(bytes));
  }

  [TestCase("vvcC", "xxxx", TestName = "{m}(no configuration)")]
  [TestCase("vvc1", "vvs1", TestName = "{m}(subpicture item)")]
  public void GivenAnItemThatIsNotSupported_WhenRead_ThenItIsRefusedByName(string from, string to) {
    var bytes = _Fixture("vvc_deep.heif");
    if (to == "vvs1")
      bytes[bytes.AsSpan().IndexOf("vvcC"u8)] = (byte)'x';
    to.Select(c => (byte)c).ToArray().CopyTo(bytes, bytes.AsSpan().IndexOf(from.Select(c => (byte)c).ToArray()));

    var error = Assert.Throws<NotSupportedException>(() => HeifReader.FromBytes(bytes));
    Assert.That(error!.Message, Does.Contain(to == "vvs1" ? "vvs1" : "vvcC"));
  }

  [Test]
  public void GivenACutFile_WhenRead_ThenItIsRefused() {
    var bytes = _Fixture("vvc_deep.heif");
    for (var length = 0; length < bytes.Length; length += 7)
      Assert.That(
        () => HeifReader.FromBytes(bytes[..length]),
        Throws.InstanceOf<InvalidDataException>().Or.InstanceOf<NotSupportedException>(), $"{length} bytes");
  }

  [TestCase("vvc_deep")]
  [TestCase("vvc_seq")]
  public void GivenADamagedFile_WhenRead_ThenItIsDecodedOrRefused(string name) {
    var original = _Fixture(name + ".heif");
    for (var at = 0; at < original.Length; at += 3) {
      var bytes = (byte[])original.Clone();
      bytes[at] ^= 0x55;
      try {
        HeifReader.FromBytes(bytes);
      } catch (Exception error) when (error is InvalidDataException or NotSupportedException) {
        // Refused, as it should be.
      }
    }
  }

  [Test]
  public void GivenAnH266File_WhenWrittenAgain_ThenItIsAnH265File() {
    var file = HeifReader.FromBytes(_Fixture("vvc_grey.heif"));
    var back = HeifReader.FromBytes(HeifWriter.ToBytes(file));

    Assert.Multiple(() => {
      Assert.That((back.Brand, back.Compression), Is.EqualTo(("heic", HeifCompression.Hevc)));
      Assert.That((back.Width, back.Height), Is.EqualTo((file.Width, file.Height)));
      Assert.That(_WorstDifference(back.PixelData, file.PixelData), Is.LessThanOrEqualTo(2));
    });
  }
}
