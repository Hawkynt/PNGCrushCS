using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using FileFormat.Core;
using Hawkynt.FileFormats.Images.Tests;

namespace FileFormat.Mpc.Tests;

/// <summary>Magick Persistent Cache: an ImageMagick header file and its raw pixel cache beside it.</summary>
/// <remarks>
/// The fixtures were written by ImageMagick 7.1.2-38 Q16 HDRI from small synthetic pictures; each
/// <c>.rgba16</c> is what the same build returns for the pair as sixteen-bit big-endian RGBA.
/// </remarks>
[TestFixture]
public sealed class MpcTests {

  private static string _Path(string name) => Path.Combine(TestContext.CurrentContext.TestDirectory, "MpcFixtures", name);

  private static MpcFile _Read(string name) => MpcReader.FromFile(new FileInfo(_Path(name + ".mpc")));

  private static void _AssertMatchesMagick(RawImage raw, string expectedName) {
    var expected = File.ReadAllBytes(_Path(expectedName));
    var actual = RawImageConverter.Convert(raw, PixelFormat.Rgba64).PixelData;
    Assert.That(actual, Has.Length.EqualTo(expected.Length));
    for (var i = 0; i < expected.Length; i += 2)
      Assert.That(BinaryPrimitives.ReadUInt16BigEndian(actual.AsSpan(i)), Is.EqualTo(BinaryPrimitives.ReadUInt16BigEndian(expected.AsSpan(i))).Within(1), $"sample {i / 2}");
  }

  [TestCase("rgb")]
  [TestCase("gray")]
  [TestCase("pal")]
  [TestCase("d8")]
  [TestCase("two")]
  [Category("Unit")]
  public void ReadsWhatImageMagickWrites(string name)
    => _AssertMatchesMagick(MpcFile.ToRawImage(_Read(name)), name + ".rgba16");

  [Test]
  [Category("Unit")]
  public void ReadsEveryImageOfAList() {
    var file = _Read("two");

    Assert.That(MpcFile.ImageCount(file), Is.EqualTo(2));
    _AssertMatchesMagick(MpcFile.ToRawImage(file, 1), "two.1.rgba16");
  }

  [Test]
  [Category("Unit")]
  public void ReadsTheHeader() {
    var file = _Read("rgb");

    Assert.That(file.Profile, Is.EqualTo(MpcProfile.Default));
    var image = file.Images[0];
    Assert.That((image.Width, image.Height, image.Depth, image.Channels, image.HasAlpha), Is.EqualTo((4, 3, 16, 4, true)));
    Assert.That(image.Colorspace, Is.EqualTo("sRGB"));
    Assert.That(image.Properties.Any(p => p.Key == "date:create"), Is.True);
  }

  [Test]
  [Category("Unit")]
  public void ReadsAPseudoClassColourMap() {
    var image = _Read("pal").Images[0];

    Assert.That(image.IsPseudoClass, Is.True);
    Assert.That(image.ColorMap, Has.Length.EqualTo(3));
    Assert.That(image.ColorMap![0], Is.EqualTo(0x7F7F).Within(0.5));
  }

  [TestCase(16, true, 10, 762599890u)]
  [Category("Unit")]
  public void TheSignatureIsTheBuildsCrc(int depth, bool hdri, int iface, uint signature) {
    var profile = new MpcProfile(depth, hdri, iface);

    Assert.That(profile.Signature, Is.EqualTo(signature));
    Assert.That(MpcProfile.Identify(signature), Is.EqualTo(profile));
  }

  [Test]
  [Category("Unit")]
  public void RoundTripsRgba() {
    var rgba = new byte[4 * 3 * 4];
    for (var i = 0; i < rgba.Length; ++i)
      rgba[i] = (byte)(i * 21);
    var file = MpcFile.FromRawImage(new RawImage { Width = 4, Height = 3, Format = PixelFormat.Rgba32, PixelData = rgba });
    var back = MpcReader.FromSpan(MpcWriter.ToBytes(file), MpcWriter.CacheBytes(file));

    Assert.That(RawImageConverter.Convert(MpcFile.ToRawImage(back), PixelFormat.Rgba32).PixelData, Is.EqualTo(rgba));
  }

  [Test]
  [Category("Unit")]
  public void ListsAreAlignedToPages() {
    var one = MpcFile.FromRawImage(new RawImage { Width = 3, Height = 2, Format = PixelFormat.Rgb24, PixelData = new byte[18] }).Images[0];
    var file = new MpcFile { Profile = MpcProfile.Default, Images = [one, one with { Width = 2, Height = 3 }] };
    var cache = MpcWriter.CacheBytes(file);

    // Image one is 6 pixels of 3 float channels, 72 bytes, so image two starts on the next page.
    Assert.That(cache, Has.Length.EqualTo(MpcReader.PageSize + 72));
    var back = MpcReader.FromSpan(MpcWriter.ToBytes(file), cache);
    Assert.That(MpcFile.ImageCount(back), Is.EqualTo(2));
    Assert.That(back.Images[1].Height, Is.EqualTo(3));
  }

  [Test]
  [Category("Unit")]
  public void TheHeaderAloneIsRefused()
    => Assert.That(() => MpcReader.FromSpan(File.ReadAllBytes(_Path("rgb.mpc"))), Throws.InstanceOf<InvalidDataException>());

  [Test]
  [Category("Unit")]
  public void AShortCacheIsRefused() {
    var header = File.ReadAllBytes(_Path("rgb.mpc"));
    var cache = File.ReadAllBytes(_Path("rgb.cache"));
    Assert.That(() => MpcReader.FromSpan(header, cache.AsSpan(0, cache.Length - 1)), Throws.InstanceOf<InvalidDataException>());
  }

  [TestCase("magick-signature=762599890", "magick-signature=12345", TestName = "ForeignSignature")]
  [TestCase("columns=4", "columns=400000000", TestName = "AbsurdWidth")]
  [TestCase("number-channels=4", "number-channels=7", TestName = "ChannelCountThatDoesNotFit")]
  [TestCase("colorspace=sRGB", "colorspace=Lab", TestName = "ColourSpaceNotRead")]
  [TestCase("class=DirectClass", "class=Nonsense", TestName = "UnknownClass")]
  [Category("Unit")]
  public void MalformedHeadersAreRefused(string from, string to) {
    var header = Encoding.Latin1.GetString(File.ReadAllBytes(_Path("rgb.mpc"))).Replace(from, to);
    var cache = File.ReadAllBytes(_Path("rgb.cache"));
    Assert.That(() => MpcReader.FromSpan(Encoding.Latin1.GetBytes(header), cache), Throws.InstanceOf<InvalidDataException>());
  }

  [Test]
  [Category("Unit")]
  public void IsDetectedBySignature()
    => Assert.That(Hawkynt.FileFormats.Images.FormatRegistry.DetectFromBytes(File.ReadAllBytes(_Path("rgb.mpc"))),
      Is.EqualTo(Hawkynt.FileFormats.Images.ImageFormat.Mpc));

  [Test]
  [Category("Integration")]
  public void ImageMagickReadsWhatThisWrites() {
    var rgba = new byte[5 * 4 * 4];
    for (var i = 0; i < rgba.Length; ++i)
      rgba[i] = (byte)(i * 13 + 7);
    var directory = Directory.CreateTempSubdirectory("mpc");
    try {
      var file = _ForTheInstalledBuild(MpcFile.FromRawImage(new RawImage { Width = 5, Height = 4, Format = PixelFormat.Rgba32, PixelData = rgba }), directory);
      var header = Path.Combine(directory.FullName, "ours.mpc");
      File.WriteAllBytes(header, MpcWriter.ToBytes(file));
      File.WriteAllBytes(Path.ChangeExtension(header, MpcReader.CacheExtension), MpcWriter.CacheBytes(file));
      var output = Path.Combine(directory.FullName, "ours.rgba");
      using (var process = ExternalTool.StartOrIgnore("magick", $"\"{header}\" -depth 8 rgba:\"{output}\"")) {
        process.WaitForExit();
        Assert.That(process.ExitCode, Is.EqualTo(0), process.StandardError.ReadToEnd());
      }

      Assert.That(File.ReadAllBytes(output), Is.EqualTo(rgba));
    } finally {
      directory.Delete(true);
    }
  }

  /// <summary>Restates <paramref name="file"/> for the ImageMagick build on this machine.</summary>
  /// <remarks>
  /// A pixel cache is read only by the build that wrote it, so the build is asked to write a cache
  /// of its own first and its <c>magick-signature</c> names the profile. A build this library does
  /// not write leaves the test inconclusive.
  /// </remarks>
  private static MpcFile _ForTheInstalledBuild(MpcFile file, DirectoryInfo directory) {
    var probe = Path.Combine(directory.FullName, "probe.mpc");
    using (var process = ExternalTool.StartOrIgnore("magick", $"-size 1x1 xc:red \"{probe}\"")) {
      process.WaitForExit();
      Assert.That(process.ExitCode, Is.EqualTo(0), process.StandardError.ReadToEnd());
    }

    var header = Encoding.Latin1.GetString(File.ReadAllBytes(probe));
    var match = System.Text.RegularExpressions.Regex.Match(header, @"magick-signature=(\d+)");
    Assert.That(match.Success, "ImageMagick wrote an MPC header without a magick-signature.");
    var profile = MpcProfile.Identify(uint.Parse(match.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture));
    if (profile is null)
      Assert.Inconclusive($"The installed ImageMagick writes MPC signature {match.Groups[1].Value}, a build this library does not write.");

    var build = profile!.Value;

    var scale = (float)(build.QuantumRange / file.Profile.QuantumRange);
    var images = new List<MpcImage>();
    foreach (var image in file.Images) {
      var samples = new float[image.Samples.Length];
      for (var i = 0; i < samples.Length; ++i)
        samples[i] = image.Samples[i] * scale;
      images.Add(image with { Samples = samples });
    }

    return file with { Profile = build, Images = images };
  }
}
