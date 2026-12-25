using System;
using System.IO;
using System.Linq;
using FileFormat.Core;
using FileFormat.Jpeg;
using Hawkynt.FileFormats.Images;
using Hawkynt.FileFormats.Images.Tests;

namespace FileFormat.Stj.Tests;

[TestFixture]
public sealed class StjTests {

  private static RawImage _Picture(int width, int height, int seed) {
    var pixels = new byte[width * height * 3];
    for (var y = 0; y < height; ++y)
      for (var x = 0; x < width; ++x) {
        var at = (y * width + x) * 3;
        pixels[at] = (byte)(x * 255 / Math.Max(1, width - 1));
        pixels[at + 1] = (byte)(y * 255 / Math.Max(1, height - 1));
        pixels[at + 2] = (byte)seed;
      }

    return new() { Width = width, Height = height, Format = PixelFormat.Rgb24, PixelData = pixels };
  }

  private static double _MeanError(RawImage a, RawImage b) {
    Assert.That((a.Width, a.Height), Is.EqualTo((b.Width, b.Height)));
    return a.PixelData.Zip(b.PixelData, (p, q) => Math.Abs(p - q)).Average();
  }

  [Test]
  [Category("Unit")]
  public void Writer_PutsApp5AfterApp0() {
    var bytes = StjWriter.ToBytes(StjFile.FromRawImage(_Picture(32, 16, 40)));
    Assert.Multiple(() => {
      Assert.That(bytes[..4], Is.EqualTo(new byte[] { 0xFF, 0xD8, 0xFF, 0xE0 }));
      var at = 4 + (bytes[4] << 8 | bytes[5]);
      Assert.That(bytes[at..(at + 10)], Is.EqualTo(new byte[] { 0xFF, 0xE5, 0x00, 0x08, 0x33, 0x44, 0x70, 0x69, 0x63, 0x00 }));
      Assert.That(StjFile.MatchesSignature(bytes), Is.True);
      Assert.That(FormatRegistry.DetectFromBytes(bytes), Is.EqualTo(ImageFormat.Stj));
    });
  }

  [Test]
  [Category("Unit")]
  public void StereoPair_RoundTrip_PagesAreTheViews() {
    var left = _Picture(24, 16, 30);
    var right = _Picture(24, 16, 220);
    var file = StjReader.FromBytes(StjWriter.ToBytes(StjFile.FromStereoPair(left, right)));
    Assert.Multiple(() => {
      Assert.That((file.Width, file.Height), Is.EqualTo((48, 16)));
      Assert.That(StjFile.ImageCount(file), Is.EqualTo(3));
      Assert.That(_MeanError(StjFile.ToRawImage(file, 1), left), Is.LessThan(3));
      Assert.That(_MeanError(StjFile.ToRawImage(file, 2), right), Is.LessThan(3));
      Assert.That(StjFile.ToRawImage(file, 0).Width, Is.EqualTo(48));
    });
  }

  [Test]
  [Category("Unit")]
  public void Halves_OddWidth_MiddleColumnGoesRight() {
    var composite = _Picture(5, 2, 0);
    Assert.That(StjFile.Half(composite, true).Width, Is.EqualTo(2));
    var right = StjFile.Half(composite, false);
    Assert.That(right.Width, Is.EqualTo(3));
    Assert.That(right.PixelData[..3], Is.EqualTo(composite.PixelData[6..9]));
  }

  [Test]
  [Category("Unit")]
  public void ReadImageInfo_MatchesDecode() {
    var bytes = StjWriter.ToBytes(StjFile.FromRawImage(_Picture(40, 20, 9)));
    var info = StjFile.ReadImageInfo(bytes);
    Assert.That(info, Is.Not.Null);
    Assert.That((info!.Value.Width, info.Value.Height, info.Value.FrameCount), Is.EqualTo((40, 20, 3)));
  }

  [Test]
  [Category("Unit")]
  public void PlainJpeg_IsNotClaimed() {
    var rgb = _Picture(16, 16, 1);
    var jpeg = JpegWriter.LossyEncode(rgb.PixelData, 16, 16, 90, JpegMode.Baseline, JpegSubsampling.Chroma444, false, false, null);
    Assert.Multiple(() => {
      Assert.That(StjFile.MatchesSignature(jpeg), Is.Null);
      Assert.That(FormatRegistry.DetectFromBytes(jpeg), Is.EqualTo(ImageFormat.Jpeg));
      Assert.Throws<InvalidDataException>(() => StjReader.FromBytes(jpeg));
    });
  }

  [Test]
  [Category("Unit")]
  public void MarkerAfterFrameHeader_IsNotClaimed() {
    var rgb = _Picture(16, 16, 1);
    var jpeg = JpegWriter.LossyEncode(rgb.PixelData, 16, 16, 90, JpegMode.Baseline, JpegSubsampling.Chroma444, false, false, null);
    var sof = Enumerable.Range(2, jpeg.Length - 3).First(i => jpeg[i] == 0xFF && jpeg[i + 1] == 0xC0);
    byte[] segment = [0xFF, 0xE5, 0x00, 0x08, 0x33, 0x44, 0x70, 0x69, 0x63, 0x00];
    var late = jpeg[..(sof + 2 + (jpeg[sof + 2] << 8 | jpeg[sof + 3]))];
    late = [.. late, .. segment, .. jpeg[late.Length..]];
    Assert.That(StjFile.MatchesSignature(late), Is.Null);
  }

  [Test]
  [Category("Unit")]
  public void Truncated_Throws() {
    var bytes = StjWriter.ToBytes(StjFile.FromRawImage(_Picture(32, 16, 40)));
    Assert.Multiple(() => {
      Assert.Throws<InvalidDataException>(() => StjReader.FromBytes(bytes[..24]));
      Assert.Catch<Exception>(() => StjReader.FromBytes(bytes[..(bytes.Length / 2)]));
    });
  }

  /// <summary>
  /// dexvert's STJ samples (3600x2664, read from STJ_SAMPLES; not committed): detected by content, three
  /// pages, and the decode matches libjpeg's djpeg within JPEG decoder rounding.
  /// </summary>
  [TestCase("04.STJ")]
  [TestCase("088.STJ")]
  [Category("Conformance")]
  public void RealFiles_MatchDjpeg(string name) {
    var folder = Environment.GetEnvironmentVariable("STJ_SAMPLES");
    var path = folder == null ? null : Path.Combine(folder, name);
    if (path == null || !File.Exists(path))
      Assert.Ignore($"Set STJ_SAMPLES to a folder holding {name}.");

    var data = File.ReadAllBytes(path!);
    Assert.That(FormatRegistry.DetectFromBytes(data), Is.EqualTo(ImageFormat.Stj));
    var file = StjReader.FromBytes(data);
    Assert.That((file.Width, file.Height), Is.EqualTo((3600, 2664)));
    Assert.That(StjFile.ToRawImage(file, 1).Width, Is.EqualTo(1800));

    var ppm = Path.Combine(Path.GetTempPath(), $"stj-{Guid.NewGuid():N}.ppm");
    try {
      using (var djpeg = ExternalTool.StartOrIgnore("djpeg", $"-pnm -outfile \"{ppm}\" \"{path}\"")) {
        djpeg.WaitForExit();
        if (djpeg.ExitCode != 0)
          Assert.Inconclusive("djpeg could not decode the sample.");
      }

      var theirs = File.ReadAllBytes(ppm);
      var header = $"P6\n3600 2664\n255\n".Length;
      var ours = StjFile.ToRawImage(file, 0).PixelData;
      var mean = ours.Zip(theirs.Skip(header), (p, q) => Math.Abs(p - q)).Average();
      Assert.That(mean, Is.LessThan(1.0));
    } finally {
      File.Delete(ppm);
    }
  }
}
