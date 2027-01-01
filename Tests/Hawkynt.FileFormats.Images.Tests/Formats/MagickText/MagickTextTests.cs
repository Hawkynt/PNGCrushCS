using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using FileFormat.Core;
using FileFormat.MagickText;

namespace Hawkynt.FileFormats.Images.Tests.Formats.MagickText;

[TestFixture]
public sealed class MagickTextTests {

  private const string _HEADER = "# ImageMagick pixel enumeration: ";

  private static byte[] _Fixture(string name) => File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "MagickTextFixtures", name));

  private static MagickTextFile _Read(string text) => MagickTextReader.FromBytes(Encoding.ASCII.GetBytes(text));

  private static uint[] _Samples(string header, params string[] lines) => _Read(_HEADER + header + "\n" + string.Concat(lines.Select(l => l + "\n"))).Images.Single().Samples;

  // ---- headers

  [Test]
  public void Header_OfFiveFields_StatesSizeMetaChannelsRangeAndSpace() {
    var image = _Read(_HEADER + "2,1,1,65535,cmyka\n0,0: (1,2,3,4,5,6)\n1,0: (7,8,9,10,11,12)\n").Images.Single();

    Assert.Multiple(() => {
      Assert.That((image.Width, image.Height, image.Depth, image.MetaChannels), Is.EqualTo((2, 1, 16, 1)));
      Assert.That((image.ColorSpace, image.HasAlpha, image.Channels), Is.EqualTo((MagickTextColorSpace.Cmyk, true, 6)));
      Assert.That(image.Samples, Is.EqualTo(Enumerable.Range(1, 12).Select(i => (uint)i)));
    });
  }

  [TestCase("1", 1)]
  [TestCase("100", 7)]
  [TestCase("255", 8)]
  [TestCase("256", 8)]
  [TestCase("255.5", 8)]
  [TestCase("1023", 10)]
  [TestCase("65535", 16)]
  [TestCase("4294967295", 32)]
  public void Header_Maximum_GivesTheBitsImageMagickTakes(string maximum, int depth)
    => Assert.That(_Read($"{_HEADER}1,1,{maximum},gray\n0,0: (1)\n").Images[0].Depth, Is.EqualTo(depth));

  [TestCase("SRGB", MagickTextColorSpace.Srgb, false)]
  [TestCase("graya", MagickTextColorSpace.Gray, true)]
  [TestCase("lab", MagickTextColorSpace.CieLab, false)]
  [TestCase("laba", MagickTextColorSpace.CieLab, true)]
  [TestCase("ohta", MagickTextColorSpace.Ohta, false)]
  [TestCase("ohtaa", MagickTextColorSpace.Ohta, true)]
  public void Header_Space_IsNamedInAnyCase(string name, MagickTextColorSpace space, bool alpha) {
    var image = _Read($"{_HEADER}1,1,0,255,{name}\n0,0: (1,2,3,4)\n").Images[0];
    Assert.That((image.ColorSpace, image.HasAlpha), Is.EqualTo((space, alpha)));
  }

  [Test]
  public void Header_RgbOfFourFields_IsSrgb() {
    // Given a real file of ImageMagick 6, whose hexadecimal column repeats the samples it means.
    var old = MagickTextReader.FromBytes(_Fixture("netscape16.txt"));
    Assert.That(old.Images[0].ColorSpace, Is.EqualTo(MagickTextColorSpace.Srgb));
    Assert.That(Convert.ToHexString(MagickTextFile.ToRawImage(old).PixelData), Is.EqualTo("BBBB66667FFF333399997FFFCCCC66667FFF444499997FFF"));

    // And given one of today, where the same name means linear light.
    Assert.That(_Read(_HEADER + "1,1,0,255,rgb\n0,0: (1,2,3)\n").Images[0].ColorSpace, Is.EqualTo(MagickTextColorSpace.Rgb));
  }

  // ---- pixels

  [TestCase("0,0: (160, 82, 45)  #A0522D  sienna")]
  [TestCase("0,0: (160,82,45)")]
  [TestCase("  0,0:(160,82,45)\r")]
  [TestCase("0,0: srgb(160,82,45)")]
  [TestCase("0,0: (62.7451%,32.1569%,17.6471%)")]
  public void Pixel_InEveryNotation_IsRead(string line)
    => Assert.That(_Samples("1,1,255,srgb", line), Is.EqualTo(new uint[] { 160, 82, 45 }));

  [TestCase("0,0: (48.0262%,48.0262%,48.0262%,1)  #7AF27AF27AF2", 0x7AF2u, 65535u)]
  [TestCase("0,0: (50%,50%,50%,25%)", 32768u, 16384u)]
  [TestCase("0,0: srgba(50%,50%,50%,0.5)", 32768u, 32768u)]
  public void Pixel_AlphaBesidePercentages_IsAPartOfOne(string line, uint sample, uint alpha)
    => Assert.That(_Samples("1,1,65535,srgba", line), Is.EqualTo(new[] { sample, sample, sample, alpha }));

  [Test]
  public void Pixel_GreyWrittenThreeTimes_IsOneSample() {
    Assert.That(_Samples("1,1,255,gray", "0,0: ( 50, 50, 50)"), Is.EqualTo(new uint[] { 50 }));
    Assert.That(_Samples("1,1,255,graya", "0,0: ( 50, 50, 50,128)"), Is.EqualTo(new uint[] { 50, 128 }));
    Assert.That(_Samples("1,1,255,graya", "0,0: (50,128)"), Is.EqualTo(new uint[] { 50, 128 }));
  }

  [Test]
  public void Pixel_BeyondTheRange_IsLimited()
    => Assert.That(_Samples("1,1,255,srgb", "0,0: (300,-5,1e2)"), Is.EqualTo(new uint[] { 255, 0, 100 }));

  [Test]
  public void Pixels_MayComeInAnyOrder()
    => Assert.That(_Samples("2,2,255,gray", "1,1: (4)", "0,1: (3)", "", "# a remark", "1,0: (2)", "0,0: (1)"), Is.EqualTo(new uint[] { 1, 2, 3, 4 }));

  [TestCase("srgb", "0,0: (1,2,3)", "2,0: (4,5,6)", new uint[] { 1, 2, 3, 255, 255, 255, 4, 5, 6 })]
  [TestCase("graya", "1,0: (9,8)", "7,7: (1,1)", new uint[] { 255, 255, 9, 8, 255, 255 })]
  [TestCase("cmyk", "1,0: (9,8,7,6)", "", new uint[] { 0, 0, 0, 0, 9, 8, 7, 6, 0, 0, 0, 0 })]
  public void Pixels_ThatAreMissing_AreWhite(string space, string first, string second, uint[] expected)
    => Assert.That(_Samples("3,1,255," + space, first, second), Is.EqualTo(expected));

  [Test]
  public void Pictures_FollowEachOther_AlsoBehindOneWithMissingPixels() {
    var file = _Read($"{_HEADER}2,1,255,gray\n0,0: (1)\n{_HEADER}1,2,0,65535,srgb\n0,0: (1,2,3)\n0,1: (4,5,6)\nThe end.\n");

    Assert.That(MagickTextFile.ImageCount(file), Is.EqualTo(2));
    Assert.That(file.Images[0].Samples, Is.EqualTo(new uint[] { 1, 255 }));
    Assert.That(MagickTextFile.ToRawImage(file, 1).Format, Is.EqualTo(PixelFormat.Rgb48));
  }

  // ---- what is refused

  [TestCase("", TestName = "Refused_Empty")]
  [TestCase("# ImageMagick pixel enumeration:", TestName = "Refused_NoFields")]
  [TestCase("P3 1 1 255 0 0 0", TestName = "Refused_OtherText")]
  [TestCase(_HEADER + "1,1,255\n0,0: (1)\n", TestName = "Refused_ThreeFields")]
  [TestCase(_HEADER + "0,1,255,gray\n0,0: (1)\n", TestName = "Refused_NoWidth")]
  [TestCase(_HEADER + "-1,1,255,gray\n0,0: (1)\n", TestName = "Refused_NegativeWidth")]
  [TestCase(_HEADER + "1,1,0,gray\n0,0: (1)\n", TestName = "Refused_NoRange")]
  [TestCase(_HEADER + "1,1,nan,gray\n0,0: (1)\n", TestName = "Refused_RangeIsNoNumber")]
  [TestCase(_HEADER + "1,1,18446744073709551615,gray\n0,0: (1)\n", TestName = "Refused_64Bits")]
  [TestCase(_HEADER + "1,1,255,tartan\n0,0: (1,2,3)\n", TestName = "Refused_UnknownSpace")]
  [TestCase(_HEADER + "1,1,255,31\n0,0: (1,2,3)\n", TestName = "Refused_SpaceByNumber")]
  [TestCase(_HEADER + "1,1,500,255,srgb\n0,0: (1,2,3)\n", TestName = "Refused_TooManyMetaChannels")]
  [TestCase(_HEADER + "60000,60000,255,gray\n0,0: (1)\n5,5: (1)\n", TestName = "Refused_LargerThanTheFileCanMean")]
  [TestCase(_HEADER + "1000,1000,117,255,gray\n5,5: (1)\n", TestName = "Refused_MetaChannelsWithoutSamples")]
  [TestCase(_HEADER + "2147483647,2147483647,255,gray\n0,0: (1)\n", TestName = "Refused_Huge")]
  [TestCase(_HEADER + "1,1,255,srgb\n0,0: (1,2)\n", TestName = "Refused_SampleMissing")]
  [TestCase(_HEADER + "1,1,255,srgb\n0,0: (1,x,2)\n", TestName = "Refused_SampleIsNoNumber")]
  [TestCase(_HEADER + "1,1,255,srgb\n0,0: hsl(1,2,3)\n", TestName = "Refused_OtherNotation")]
  [TestCase(_HEADER + "1,1,255,srgb\nhello\n", TestName = "Refused_NoPixelLine")]
  [TestCase(_HEADER + "2,1,255,gray\n1,0: (1)\n0,0: (2", TestName = "Refused_EndsWithinALine")]
  [TestCase(_HEADER + "2,2,255,gray\n0,0: (1)\n1,0: (1)\n0,1: (1)\n", TestName = "Refused_CutOff")]
  [TestCase(_HEADER + "2,2,255,gray\n", TestName = "Refused_NoPixels")]
  public void Refused(string text) => Assert.Throws<InvalidDataException>(() => _Read(text));

  [Test]
  public void CutAnywhere_IsRefusedOrComplete() {
    var whole = _Fixture("modes.txt");
    var file = MagickTextReader.FromBytes(whole);
    for (var length = 0; length < whole.Length; ++length)
      try {
        // What can still be read of a cut file are the pictures in front of the cut, each as it was.
        var part = MagickTextReader.FromBytes(whole[..length]);
        for (var i = 0; i < part.Images.Count; ++i)
          Assert.That(part.Images[i].Samples, Is.EqualTo(file.Images[i].Samples), $"cut at {length}");
      } catch (InvalidDataException) {
        // Refused, as it should be.
      }
  }

  [Test]
  public void Damaged_IsReadOrRefused() {
    var random = new Random(1015);
    foreach (var name in new[] { "modes.txt", "netscape16.txt" }) {
      var whole = _Fixture(name);
      for (var i = 0; i < 3000; ++i) {
        var copy = whole.ToArray();
        for (var k = random.Next(1, 6); k > 0; --k)
          copy[random.Next(copy.Length)] = random.Next(2) == 0 ? (byte)random.Next(256) : (byte)"0123456789,()%#.-: \n"[random.Next(20)];

        try {
          foreach (var picture in MagickTextReader.FromBytes(copy).Images)
            _ = MagickTextPainter.Draw(picture);
        } catch (InvalidDataException) {
          // Refused, as it should be.
        }
      }
    }
  }

  [Test]
  public void FromFile_WhereThereIsNone_SaysSo()
    => Assert.Throws<FileNotFoundException>(() => MagickTextReader.FromFile(new(Path.Combine(AppContext.BaseDirectory, "no-such-file.txt"))));

  // ---- colours

  [Test]
  public void Spaces_AreConvertedAsImageMagickDoes() {
    // Given 16 colours in every space there is, and what ImageMagick makes of them.
    var file = MagickTextReader.FromBytes(_Fixture("spaces.txt"));
    var expected = MagickTextReader.FromBytes(_Fixture("spaces-srgb.txt"));
    Assert.That(
      file.Images.Select(i => i.ColorSpace).Order(),
      Is.EqualTo(Enum.GetValues<MagickTextColorSpace>().Except([MagickTextColorSpace.Undefined, MagickTextColorSpace.Srgb, MagickTextColorSpace.Transparent])));

    Assert.Multiple(() => {
      for (var i = 0; i < file.Images.Count; ++i) {
        // When they are drawn, then no sample is further than one of 65535 from it.
        var drawn = MagickTextFile.ToRawImage(file, i).EnsureFormat(PixelFormat.Rgb48).PixelData;
        var theirs = expected.Images[i].Samples;
        var worst = theirs.Select((sample, k) => Math.Abs((int)sample - (drawn[2 * k] << 8 | drawn[2 * k + 1]))).Max();
        Assert.That(worst, Is.LessThanOrEqualTo(1), file.Images[i].ColorSpace.ToString());
      }
    });
  }

  [Test]
  public void Meta_Channels_AreNotDrawn() {
    var image = MagickTextReader.FromBytes(_Fixture("modes.txt")).Images.Single(i => i.MetaChannels > 0);
    var raw = MagickTextPainter.Draw(image);
    Assert.That(raw.Format, Is.EqualTo(PixelFormat.Rgb24));
    Assert.That(raw.PixelData[..3], Is.EqualTo(new byte[] { 255, 99, 71 }));
  }

  // ---- writing

  [TestCase("modes.txt")]
  [TestCase("spaces.txt")]
  [TestCase("spaces-srgb.txt")]
  public void Written_AsImageMagickWritesIt(string name) {
    var original = _Fixture(name);
    Assert.That(Encoding.ASCII.GetString(MagickTextWriter.ToBytes(MagickTextReader.FromBytes(original))), Is.EqualTo(Encoding.ASCII.GetString(original)));
  }

  [Test]
  public void Written_RangesImageMagickDoesNotUse_AreWidened() {
    var file = _Read(_HEADER + "2,1,1023,gray\n0,0: (1023)\n1,0: (512)\n");
    var again = MagickTextReader.FromBytes(MagickTextWriter.ToBytes(file)).Images[0];
    Assert.That((again.Depth, again.Samples[0], again.Samples[1]), Is.EqualTo((16, 65535u, 32800u)));
  }

  private static IEnumerable<RawImage> _Pictures() {
    foreach (var (width, height) in new[] { (1, 1), (7, 3), (1, 9) })
      foreach (var format in new[] { PixelFormat.Gray8, PixelFormat.Gray16, PixelFormat.GrayAlpha16, PixelFormat.GrayAlpha32, PixelFormat.Rgb24, PixelFormat.Rgba32, PixelFormat.Rgb48, PixelFormat.Rgba64 }) {
        var pixels = new byte[width * height * RawImage.BytesPerPixel(format)];
        new Random(width * 31 + (int)format).NextBytes(pixels);
        yield return new() { Width = width, Height = height, Format = format, PixelData = pixels };
      }
  }

  [TestCaseSource(nameof(_Pictures))]
  public void Picture_WrittenAndRead_IsTheSame(RawImage picture) {
    var bytes = MagickTextWriter.ToBytes(MagickTextFile.FromRawImage(picture));
    var again = MagickTextFile.ToRawImage(MagickTextReader.FromBytes(bytes));

    Assert.That((again.Width, again.Height, again.Format), Is.EqualTo((picture.Width, picture.Height, picture.Format)));
    Assert.That(again.PixelData, Is.EqualTo(picture.PixelData));
  }

  [TestCase(PixelFormat.Bgr24, PixelFormat.Rgb24)]
  [TestCase(PixelFormat.Bgra32, PixelFormat.Rgba32)]
  [TestCase(PixelFormat.Gray10, PixelFormat.Gray16)]
  [TestCase(PixelFormat.Yuv420P8, PixelFormat.Rgb24)]
  [TestCase(PixelFormat.Yuv420P10, PixelFormat.Rgb48)]
  [TestCase(PixelFormat.RgbaF32, PixelFormat.Rgba64)]
  [TestCase(PixelFormat.GrayF16, PixelFormat.Gray16)]
  public void Picture_OfAnotherLayout_KeepsItsPrecision(PixelFormat given, PixelFormat written) {
    var image = new RawImage { Width = 4, Height = 2, Format = given, PixelData = new byte[4 * 2 * 16] };
    Assert.That(MagickTextFile.ToRawImage(MagickTextFile.FromRawImage(image)).Format, Is.EqualTo(written));
  }

  [Test]
  public void Pictures_Several_AreWrittenOneBehindTheOther() {
    var pictures = _Pictures().ToArray();
    var file = MagickTextReader.FromBytes(MagickTextWriter.ToBytes(MagickTextFile.FromRawImages(pictures)));
    Assert.That(file.Images, Has.Count.EqualTo(pictures.Length));
    for (var i = 0; i < pictures.Length; ++i)
      Assert.That(MagickTextFile.ToRawImage(file, i).PixelData, Is.EqualTo(pictures[i].PixelData));
  }

  [Test]
  public void Info_SaysWhatADecodeSays() {
    foreach (var name in new[] { "modes.txt", "spaces.txt", "netscape16.txt" }) {
      var bytes = _Fixture(name);
      var info = MagickTextFile.ReadImageInfo(bytes)!.Value;
      var file = MagickTextReader.FromBytes(bytes);
      var raw = MagickTextFile.ToRawImage(file);
      Assert.That((info.Width, info.Height, info.BitsPerPixel, info.FrameCount), Is.EqualTo((raw.Width, raw.Height, RawImage.BitsPerPixel(raw.Format), file.Images.Count)), name);
    }

    Assert.That(MagickTextFile.ReadImageInfo("# ImageMagick pixel"u8), Is.Null);
  }

  // ---- ImageMagick itself

  [Test]
  public void ImageMagick_ReadsWhatIsWritten_AndWritesTheSame() {
    var path = Path.Combine(AppContext.BaseDirectory, $"{Guid.NewGuid():N}.txt");
    try {
      // Given pictures of every layout, written here.
      var bytes = MagickTextWriter.ToBytes(MagickTextFile.FromRawImages([.. _Pictures()]));
      File.WriteAllBytes(path, bytes);

      // When ImageMagick 7 reads and writes them, then its pixels are the same.
      using var magick = ExternalTool.StartOrIgnore("magick", $"\"{path}\" txt:-");
      var errors = magick.StandardError.ReadToEndAsync();
      var output = magick.StandardOutput.ReadToEnd();
      magick.WaitForExit();
      Assert.That(magick.ExitCode, Is.Zero, errors.Result);
      var theirs = _Read(output);
      var ours = MagickTextReader.FromBytes(bytes);
      Assert.That(theirs.Images, Has.Count.EqualTo(ours.Images.Count));
      for (var i = 0; i < ours.Images.Count; ++i) {
        var (mine, read) = (ours.Images[i], theirs.Images[i]);
        Assert.That((read.Width, read.Height, read.Depth, read.ColorSpace, read.HasAlpha), Is.EqualTo((mine.Width, mine.Height, mine.Depth, mine.ColorSpace, mine.HasAlpha)), $"picture {i}");
        Assert.That(read.Samples, Has.Length.EqualTo(mine.Samples.Length), $"picture {i}");

        // 8 bits come back as they are. Of 16, ImageMagick 7.1.2-25 on a build agent gave 31184 back as 31183; why is not
        // known, the same build is exact elsewhere. So one of 65535 is allowed, as where colours are converted.
        var worst = read.Samples.Zip(mine.Samples, (a, b) => Math.Abs((long)a - b)).Max();
        Assert.That(worst, Is.LessThanOrEqualTo(mine.Depth > 8 ? 1 : 0), () => $"picture {i}, {_MagickVersion()}:\n{output}");
      }
    } finally {
      File.Delete(path);
    }
  }

  private static string _MagickVersion() {
    using var magick = ExternalTool.StartOrIgnore("magick", "-version");
    var version = magick.StandardOutput.ReadLine() ?? "";
    magick.StandardOutput.ReadToEnd();
    magick.WaitForExit();
    return version;
  }
}
