using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using FileFormat.Core;
using NUnit.Framework;

namespace FileFormat.JpegXs.Tests;

[TestFixture]
public sealed class JpegXsWriterTests {

  private static JpegXsFile _Picture(JpegXsColorModel model, int width, int height, int depth, int sx = 1, int sy = 1, bool alpha = false, bool noise = false, RawCfaPattern pattern = RawCfaPattern.Rggb) {
    var random = new Random(width * 31 + height);
    var bayer = model == JpegXsColorModel.Bayer;
    var components = new JpegXsComponent[model == JpegXsColorModel.Gray ? 1 : bayer || alpha ? 4 : 3];
    var planes = new ushort[components.Length][];
    for (var c = 0; c < components.Length; ++c) {
      var chroma = c is 1 or 2;
      components[c] = chroma ? new(depth, sx, sy) : new(depth);
      var across = width / (bayer ? 2 : 1) / (chroma ? sx : 1);
      planes[c] = new ushort[across * (height / (bayer ? 2 : 1) / (chroma ? sy : 1))];
      for (var i = 0; i < planes[c].Length; ++i)
        planes[c][i] = noise
          ? (ushort)(random.Next(4) == 0 ? random.Next(2) * ((1 << depth) - 1) : random.Next(1 << depth))
          : (ushort)(((1 << depth) - 1) * (0.5 + 0.5 * Math.Sin((i % across * (c + 1) + i / across * 2) * 0.07)));
    }

    return new() { Width = width, Height = height, ColorModel = model, Components = components, Planes = planes, BayerPattern = bayer ? pattern : null };
  }

  private static void _AssertSame(JpegXsFile actual, JpegXsFile expected, string? message = null) {
    Assert.That((actual.Width, actual.Height, actual.ColorModel, actual.BayerPattern),
      Is.EqualTo((expected.Width, expected.Height, expected.ColorModel, expected.BayerPattern)), message);
    Assert.That(actual.Components, Is.EqualTo(expected.Components), message);
    for (var i = 0; i < expected.Planes.Length; ++i)
      Assert.That(actual.Planes[i].AsSpan().SequenceEqual(expected.Planes[i]), Is.True, $"{message} plane {i}");
  }

  [Test]
  [Category("Unit")]
  public void EveryLayout_ComesBackAsItWas([Values(8, 9, 10, 12, 14, 16)] int depth, [Values] bool noise) => Assert.Multiple(() => {
    foreach (var (width, height) in new[] { (2, 1), (7, 1), (2, 2), (3, 2), (5, 9), (4, 4), (16, 16), (17, 33), (64, 3), (130, 66) }) {
      var name = $"{width}x{height}";
      JpegXsFile[] pictures = [
        _Picture(JpegXsColorModel.Gray, width, height, depth, noise: noise),
        _Picture(JpegXsColorModel.Rgb, width, height, depth, noise: noise),
        _Picture(JpegXsColorModel.Rgb, width, height, depth, alpha: true, noise: noise),
        _Picture(JpegXsColorModel.YCbCr, width, height, depth, noise: noise),
        .. width % 2 == 0 && width > 3 ? new[] {
          _Picture(JpegXsColorModel.YCbCr, width, height, depth, 2, noise: noise),
          _Picture(JpegXsColorModel.YCbCr, width, height, depth, 2, alpha: true, noise: noise),
        } : [],
        .. width % 2 == 0 && width > 3 && height % 2 == 0 && height > 3 ? new[] { _Picture(JpegXsColorModel.YCbCr, width, height, depth, 2, 2, noise: noise) } : [],
        .. Enum.GetValues<RawCfaPattern>().Select(pattern => _Picture(JpegXsColorModel.Bayer, 2 * width, 2 * height, depth, noise: noise, pattern: pattern)),
      ];
      foreach (var picture in pictures) {
        var data = JpegXsWriter.ToBytes(picture);
        _AssertSame(JpegXsReader.FromBytes(data), picture, name + " " + picture.ColorModel);
        var info = JpegXsReader.ReadImageInfo(data)!.Value;
        Assert.That((info.Width, info.Height), Is.EqualTo((picture.Width, picture.Height)), name);
      }
    }
  });

  [TestCase(JpegXsWriter.MaxDimension, 2)]
  [TestCase(2, JpegXsWriter.MaxDimension)]
  [Category("Unit")]
  public void TheLongestSides_ComeBackAsTheyWere(int width, int height) {
    var picture = _Picture(JpegXsColorModel.Rgb, width, height, 8, noise: true);
    _AssertSame(JpegXsReader.FromBytes(JpegXsWriter.ToBytes(picture)), picture);
  }

  /// <summary>Four planes of 16-bit noise just below the width that gets long headers overflow the short ones.</summary>
  [Test]
  [Category("Unit")]
  public void AWidePictureOfNoise_FitsItsPacketHeaders() {
    var picture = _Picture(JpegXsColorModel.Rgb, 8187, 8, 16, alpha: true, noise: true);
    _AssertSame(JpegXsReader.FromBytes(JpegXsWriter.ToBytes(picture)), picture);
  }

  [TestCase(1, 28)]
  [TestCase(3, 38)]
  [TestCase(6, 48)]
  [Category("Unit")]
  public void ASizeToKeepTo_IsKept(double bitsPerPixel, double decibels) {
    var picture = _Picture(JpegXsColorModel.YCbCr, 640, 360, 10, 2);

    var data = JpegXsWriter.ToBytes(picture with { BitsPerPixel = bitsPerPixel });
    var back = JpegXsReader.FromBytes(data);

    var error = picture.Planes.Zip(back.Planes, (a, b) => a.Zip(b, (x, y) => Math.Pow(x - y, 2)).Sum()).Sum() / picture.Planes.Sum(plane => plane.Length);
    Assert.Multiple(() => {
      Assert.That(data.Length, Is.LessThanOrEqualTo(bitsPerPixel * 640 * 360 / 8));
      Assert.That(10 * Math.Log10(1023 * 1023 / Math.Max(error, 1e-9)), Is.GreaterThan(decibels));
    });
  }

  [Test]
  [Category("Unit")]
  public void ACodestreamThatSaysEverything_IsWrittenBare() {
    var bare = JpegXsWriter.ToBytes(_Picture(JpegXsColorModel.Rgb, 16, 16, 8));
    var boxed = JpegXsWriter.ToBytes(_Picture(JpegXsColorModel.Rgb, 16, 16, 8, alpha: true));
    Assert.Multiple(() => {
      Assert.That(bare.AsSpan(0, 4).SequenceEqual((ReadOnlySpan<byte>)[0xFF, 0x10, 0xFF, 0x50]), Is.True);
      Assert.That(boxed.AsSpan(4, 4).SequenceEqual("JXS "u8), Is.True);
    });
  }

  [Test]
  [Category("Unit")]
  public void WhatAPictureSaysAboutItself_IsKept() {
    var exif = new byte[] { (byte)'I', (byte)'I', 42, 0, 8, 0, 0, 0, 1, 0, 0x12, 1, 3, 0, 1, 0, 0, 0, 6, 0, 0, 0, 0, 0, 0, 0 };
    var image = new RawImage {
      Width = 6, Height = 5, Format = PixelFormat.Rgba32, PixelData = [.. Enumerable.Range(0, 120).Select(i => (byte)(i * 7))],
      ColorInfo = RawImageColorInfo.FromCodePoints(9, 16, 0, true),
      Metadata = new() { Exif = ExifCodec.TryParse(exif), XmpPacket = "<x:xmpmeta/>"u8.ToArray() },
    };
    var file = JpegXsFile.FromRawImage(image) with { Comments = [(1, "drawn"u8.ToArray())], OtherBoxes = [("xml ", "<a/>"u8.ToArray())] };

    var back = JpegXsReader.FromBytes(JpegXsWriter.ToBytes(JpegXsReader.FromBytes(JpegXsWriter.ToBytes(file))));
    var picture = JpegXsFile.ToRawImage(back);

    Assert.Multiple(() => {
      Assert.That(picture.PixelData, Is.EqualTo(image.PixelData));
      Assert.That(picture.ColorInfo, Is.EqualTo(image.ColorInfo));
      Assert.That(ExifCodec.Write(picture.Metadata!.Exif!), Is.EqualTo(ExifCodec.Write(image.Metadata.Exif!)));
      Assert.That(picture.Metadata.XmpPacket, Is.EqualTo(image.Metadata.XmpPacket));
      Assert.That(back.Comments!.Single().Data, Is.EqualTo("drawn"u8.ToArray()));
      Assert.That(back.OtherBoxes!.Single().Data, Is.EqualTo("<a/>"u8.ToArray()));
    });
  }

  [TestCase(PixelFormat.Gray8, PixelFormat.Gray8)]
  [TestCase(PixelFormat.Gray16, PixelFormat.Gray16)]
  [TestCase(PixelFormat.Bgr24, PixelFormat.Rgb24)]
  [TestCase(PixelFormat.Bgra32, PixelFormat.Rgba32)]
  [TestCase(PixelFormat.Rgb48, PixelFormat.Rgb48)]
  [TestCase(PixelFormat.Rgba64, PixelFormat.Rgba64)]
  [TestCase(PixelFormat.Yuv420P8, PixelFormat.Yuv420P8)]
  [TestCase(PixelFormat.Yuv422P10, PixelFormat.Yuv422P10)]
  [TestCase(PixelFormat.Yuv444P16, PixelFormat.Yuv444P16)]
  [Category("Unit")]
  public void APicture_KeepsItsColours(PixelFormat format, PixelFormat expected) {
    var source = new RawImage { Width = 14, Height = 6, Format = PixelFormat.Rgba32, PixelData = [.. Enumerable.Range(0, 336).Select(i => (byte)(i * 37))] };
    var image = FastRawImageConverter.Convert(source, format);

    var back = JpegXsFile.ToRawImage(JpegXsReader.FromBytes(JpegXsWriter.ToBytes(JpegXsFile.FromRawImage(image))));

    Assert.Multiple(() => {
      Assert.That(back.Format, Is.EqualTo(expected));
      Assert.That(back.ToRgba32(), Is.EqualTo(image.ToRgba32()));
    });
  }

  /// <summary>The format rounds the size of halved planes down, so an odd picture gets full ones.</summary>
  [Test]
  [Category("Unit")]
  public void AnOddPictureWithHalvedColours_LosesNoColumn() {
    var image = new RawImage {
      Width = 5, Height = 3, Format = PixelFormat.Yuv420P8, PixelData = [.. Enumerable.Range(0, 15 + 12).Select(i => (byte)(i * 9))], ColorInfo = RawImageColorInfo.Bt709Limited,
    };

    var back = JpegXsFile.ToRawImage(JpegXsReader.FromBytes(JpegXsWriter.ToBytes(JpegXsFile.FromRawImage(image))));

    Assert.Multiple(() => {
      Assert.That(back.Format, Is.EqualTo(PixelFormat.Yuv444P8));
      Assert.That(back.ToRgba32(), Is.EqualTo(image.ToRgba32()));
    });
  }

  [Test]
  [Category("Unit")]
  public void WhatTheFormatCannotHold_IsRefused() {
    var picture = _Picture(JpegXsColorModel.Gray, 8, 8, 10);
    var narrow = Assert.Throws<ArgumentException>(() => JpegXsWriter.ToBytes(_Picture(JpegXsColorModel.Gray, 1, 8, 8)));
    Assert.Multiple(() => {
      Assert.That(narrow!.Message, Does.Contain("1x8").And.Contain("two columns"));
      Assert.Throws<ArgumentException>(() => JpegXsWriter.ToBytes(_Picture(JpegXsColorModel.Gray, 65536, 2, 8)));
      Assert.Throws<ArgumentException>(() => JpegXsWriter.ToBytes(picture with { Planes = [[1]] }));
      Assert.Throws<ArgumentException>(() => JpegXsWriter.ToBytes(picture with { Components = [new(8)] }), "samples above 255");
      Assert.Throws<ArgumentException>(() => JpegXsWriter.ToBytes(default));
      Assert.Throws<ArgumentException>(() => JpegXsFile.FromRawImage(new() { Width = 3, Height = 2, Format = PixelFormat.Cfa16, PixelData = new byte[12], CfaInfo = new(RawCfaPattern.Rggb, 12) }));
    });
  }

  /// <summary>Lets the reference decoder read what is written here, where its path is given.</summary>
  [Test]
  [Category("Integration")]
  public void TheReferenceDecoder_ReadsTheSameSamples() {
    if (Environment.GetEnvironmentVariable("JPEGXS_DECODER") is not { Length: > 0 } decoder) {
      Assert.Ignore("JPEGXS_DECODER names no decoder of ISO/IEC 21122-5.");
      return;
    }

    var folder = Directory.CreateDirectory(Path.Combine(TestContext.CurrentContext.WorkDirectory, "jpegxs-reference"));
    try {
      Assert.Multiple(() => {
        foreach (var bitsPerPixel in new[] { 0d, 4 })
          foreach (var picture in new[] {
            _Picture(JpegXsColorModel.Gray, 37, 21, 16), _Picture(JpegXsColorModel.Rgb, 130, 66, 12), _Picture(JpegXsColorModel.YCbCr, 96, 50, 10, 2),
            _Picture(JpegXsColorModel.YCbCr, 66, 36, 9, 2, 2), _Picture(JpegXsColorModel.YCbCr, 65, 40, 14),
          }) {
            var data = JpegXsWriter.ToBytes(picture with { BitsPerPixel = bitsPerPixel });
            File.WriteAllBytes(Path.Combine(folder.FullName, "in.jxsc"), data);
            using var process = Process.Start(new ProcessStartInfo(decoder, ["in.jxsc", "out.pgx"]) { WorkingDirectory = folder.FullName, RedirectStandardOutput = true, RedirectStandardError = true })!;
            process.WaitForExit(30000);
            var own = JpegXsReader.FromBytes(data);
            for (var c = 0; c < own.Planes.Length; ++c) {
              var bytes = own.Planes[c].SelectMany(sample => new[] { (byte)(sample >> 8), (byte)sample }).ToArray();
              Assert.That(File.ReadAllBytes(Path.Combine(folder.FullName, $"out_{c}.raw")).AsSpan().SequenceEqual(bytes), Is.True, $"{picture.ColorModel} {bitsPerPixel} plane {c}");
            }
          }
      });
    } finally {
      folder.Delete(true);
    }
  }
}
