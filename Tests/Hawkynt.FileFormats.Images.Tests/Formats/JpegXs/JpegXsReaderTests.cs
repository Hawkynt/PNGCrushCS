using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using FileFormat.Bmp;
using FileFormat.Core;
using FileFormat.Jpeg;
using FileFormat.Png;
using Hawkynt.FileFormats.Images;
using NUnit.Framework;

namespace FileFormat.JpegXs.Tests;

[TestFixture]
public sealed class JpegXsReaderTests {

  private static byte[] _Fixture(string name) => File.ReadAllBytes(Path.Combine(TestContext.CurrentContext.TestDirectory, "JpegXsFixtures", name));

  /// <summary>One hash over all samples: 16 bits, little-endian, plane after plane, a sensor picture as its mosaic.</summary>
  private static string _Hash(JpegXsFile file) {
    using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
    if (file.ColorModel == JpegXsColorModel.Bayer)
      hash.AppendData(JpegXsFile.ToRawImage(file).PixelData);
    else
      foreach (var plane in file.Planes) {
        var bytes = new byte[2 * plane.Length];
        for (var i = 0; i < plane.Length; ++i)
          BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(2 * i), plane[i]);
        hash.AppendData(bytes);
      }

    return Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant();
  }

  // Codestreams of the two other encoders from a drawn picture; the hashes are of what the reference
  // decoder of ISO/IEC 21122-5 (version 3.0.2) makes of them.
  [TestCase("iso-main422-10", 96, 50, PixelFormat.Yuv422P10, "5252af12ea082356b60fbc9b3b97662e893d8c9ac65b2d5e2af470572cfa404b")]
  [TestCase("iso-high420-8", 66, 36, PixelFormat.Yuv420P8, "7389c8f04acdc4a856b53b86278ebbc3145ad699f5524593aed93d842d97c3b6")]
  [TestCase("iso-high444-rct-12", 75, 41, PixelFormat.Rgb48, "ec3757eaf408ca1261d9b9a8565174c1ed6b18245fd4c07ac9f905dfdcca634e")]
  [TestCase("iso-long-headers-444-8", 64, 40, PixelFormat.Yuv444P8, "b6b67d132f5b35e42271e4fd20d652af9c88d7132f848eba6d51fb7044ba97f9")]
  [TestCase("iso-columns-422-10", 280, 32, PixelFormat.Yuv422P10, "ae5a3bfc81bda79c78193a1620ef97604c0e15f564f89d5d4ae9282681757432")]
  [TestCase("iso-lossless-gray-12", 33, 17, PixelFormat.Gray16, "63e25d8bff1358a752693d15fb7f4b67c17ce1c799745eee6549e7f4feb922fd")]
  [TestCase("iso-bayer-bggr", 64, 48, PixelFormat.Cfa16, "d7837fa4f310fe4e72acbd54ca739a587d8a4f62ce6926967408c2cb488532fa")]
  [TestCase("iso-bayer-grbg", 64, 48, PixelFormat.Cfa16, "68c22cd364c2121c4c738e375ceb932265b8e4b0d6ab69ae1719a624c16ebfd2")]
  [TestCase("iso-bayer-rggb", 64, 48, PixelFormat.Cfa16, "817822c3fd4c3cce765fcee4a56bb385b7bbd7d19b3c87fee00ee7f9d0be1d79")]
  [TestCase("iso-bayer-gbrg", 64, 48, PixelFormat.Cfa16, "53a8127b9c3ef3e4061e151861a9ed80cdb096a7a15af84a1201c9684037a54a")]
  [TestCase("iso-high4444-8", 40, 24, PixelFormat.Rgba32, "e55e0f7904a4ef972346fc29a41daa16c0a9bdc9b5aad56a4325bcb561f0a4b3")]
  [TestCase("iso-lossless-noise-16", 40, 24, PixelFormat.Gray16, "2aa3f370dbdae8146836300ac69d551c1dca64dc90e004c566ba1144e6b2f690", Description = "bit-plane counts of five bits")]
  [TestCase("svt-422-10", 96, 50, PixelFormat.Yuv422P10, "8cd818ebbd7c9076b2864bb05d1d4743e088e070f5d6026a38e90d7ce5ab18f1")]
  [TestCase("svt-lossless-rgb-8", 64, 40, PixelFormat.Rgb24, "fdffa3b799e5a293f462b46f32ab275d4496ba9ed4d7b05103aab008f0e00eaf")]
  [Category("Unit")]
  public void ACodestream_HasTheSamplesOfTheReferenceDecoder(string name, int width, int height, PixelFormat format, string hash) {
    var data = _Fixture(name + ".jxsc");

    var file = JpegXsReader.FromBytes(data);
    var image = JpegXsFile.ToRawImage(file);
    var info = JpegXsReader.ReadImageInfo(data.AsSpan(0, 200))!.Value;

    Assert.Multiple(() => {
      Assert.That(_Hash(file), Is.EqualTo(hash));
      Assert.That((image.Width, image.Height, image.Format), Is.EqualTo((width, height, format)));
      Assert.That((info.Width, info.Height), Is.EqualTo((width, height)));
      Assert.That(FormatRegistry.DetectFromBytes(data), Is.EqualTo(ImageFormat.JpegXs));
    });
  }

  [TestCase("iso-bayer-bggr", RawCfaPattern.Bggr)]
  [TestCase("iso-bayer-grbg", RawCfaPattern.Grbg)]
  [TestCase("iso-bayer-rggb", RawCfaPattern.Rggb)]
  [TestCase("iso-bayer-gbrg", RawCfaPattern.Gbrg)]
  [Category("Unit")]
  public void ASensorPicture_NamesItsArrangement(string name, RawCfaPattern pattern)
    => Assert.That(JpegXsFile.ToRawImage(JpegXsReader.FromBytes(_Fixture(name + ".jxsc"))).CfaInfo, Is.EqualTo(new RawCfaInfo(pattern, 12)));

  /// <summary>The 85 streams of ISO/IEC 21122-4, which may not be passed on, where the folder with them is named.</summary>
  [Test]
  [Category("Integration")]
  public void TheConformanceStreams_HaveTheSamplesOfTheReferenceDecoder() {
    if (Environment.GetEnvironmentVariable("JPEGXS_CORPUS") is not { Length: > 0 } folder)
      Assert.Ignore("JPEGXS_CORPUS names no folder with the streams of ISO/IEC 21122-4.");
    else
      Assert.Multiple(() => {
        foreach (var line in File.ReadLines(Path.Combine(TestContext.CurrentContext.TestDirectory, "JpegXsFixtures", "conformance.tsv"))) {
          var parts = line.Split('\t');
          Assert.That(_Hash(JpegXsReader.FromFile(new(Path.Combine(folder, parts[0] + ".jxs")))), Is.EqualTo(parts[1]), parts[0]);
        }
      });
  }

  private static byte[] _Box(string type, params byte[][] parts) {
    var body = parts.SelectMany(part => part).ToArray();
    var result = new byte[8 + body.Length];
    BinaryPrimitives.WriteInt32BigEndian(result, result.Length);
    for (var i = 0; i < 4; ++i)
      result[4 + i] = (byte)type[i];
    body.CopyTo(result, 8);
    return result;
  }

  /// <summary>Boxes in the order and with the contents of the conformance stream that has some.</summary>
  private static byte[] _File(byte[] codestream, string headerType = "jp2h", int matrix = 0, params byte[][] more) => [
    0, 0, 0, 12, (byte)'J', (byte)'X', (byte)'S', (byte)' ', 0x0D, 0x0A, 0x87, 0x0A,
    .. _Box("ftyp", [.. "jxs "u8, 0, 0, 0, 0, .. "jxs "u8]),
    .. _Box(headerType, _Box("ihdr", [0, 0, 0, 40, 0, 0, 0, 64, 0, 3, 7, 12, 0, 0]), _Box("colr", [5, 0, 0, 0, 1, 0, 13, 0, (byte)matrix, 0])),
    .. _Box("jpvs", _Box("jpvi", [0, 0, 0, 0x50, 1, 0, 0, 0x3C, 0x80, 0x72, 0, 0, 0, 0]), _Box("jxpl", [0x3A, 0x40, 0x10, 4]), _Box("bmdm", new byte[6]), _Box("jptp", new byte[6])),
    .. more.SelectMany(box => box),
    .. _Box("jp2c", codestream),
  ];

  [TestCase("jp2h")]
  [TestCase("jxsh")]
  [Category("Unit")]
  public void AFile_HasThePictureOfItsCodestream_AndTheColoursOfItsBoxes(string headerType) {
    var codestream = _Fixture("svt-lossless-rgb-8.jxsc");
    var data = _File(codestream, headerType);

    var file = JpegXsReader.FromBytes(data);

    Assert.Multiple(() => {
      Assert.That(_Hash(file), Is.EqualTo(_Hash(JpegXsReader.FromBytes(codestream))));
      Assert.That(file.ColorInfo, Is.EqualTo(RawImageColorInfo.FromCodePoints(1, 13, 0, false)));
      Assert.That(FormatRegistry.DetectFromBytes(data), Is.EqualTo(ImageFormat.JpegXs));
      Assert.That(JpegXsReader.ReadImageInfo(data.AsSpan(0, 90)), Is.EqualTo(new ImageInfo(64, 40, 0, null, "JPEG XS")));
      Assert.That(JpegXsReader.ReadImageInfo(data)!.Value.ColorMode, Is.EqualTo("Rgb"));
    });
  }

  [Test]
  [Category("Unit")]
  public void AFile_HandsOutItsMetadataAndOtherBoxes() {
    // Given a file with an Exif block, an XMP packet and a box of XML.
    byte[] exif = [(byte)'I', (byte)'I', 42, 0, 8, 0, 0, 0, 1, 0, 0x12, 1, 3, 0, 1, 0, 0, 0, 6, 0, 0, 0, 0, 0, 0, 0];
    byte[] xmpUuid = [0xBE, 0x7A, 0xCF, 0xCB, 0x97, 0xA9, 0x42, 0xE8, 0x9C, 0x71, 0x99, 0x94, 0x91, 0xE3, 0xAF, 0xAC];
    var data = _File(_Fixture("svt-lossless-rgb-8.jxsc"), more: [_Box("Exif", exif), _Box("uuid", xmpUuid, "<x:xmpmeta/>"u8.ToArray()), _Box("xml ", "<a/>"u8.ToArray())]);

    var file = JpegXsReader.FromBytes(data);
    var picture = JpegXsFile.ToRawImage(file);

    Assert.Multiple(() => {
      Assert.That(file.Exif, Is.EqualTo(exif));
      Assert.That(ExifCodec.Write(picture.Metadata!.Exif!), Is.EqualTo(ExifCodec.Write(ExifCodec.TryParse(exif)!)));
      Assert.That(picture.Metadata.XmpPacket, Is.EqualTo("<x:xmpmeta/>"u8.ToArray()));
      Assert.That(file.OtherBoxes!.Single().Type, Is.EqualTo("xml "));
      Assert.That(file.OtherBoxes!.Single().Data, Is.EqualTo("<a/>"u8.ToArray()));
    });
  }

  [TestCase(1, false)]
  [TestCase(2, true)]
  [Category("Unit")]
  public void AlphaTheColoursWereMultipliedBy_IsDividedOut(int channelType, bool premultiplied) {
    var codestream = _Fixture("iso-high4444-8.jxsc");
    var channels = _Box("jp2h", _Box("cdef", [0, 1, 0, 3, 0, (byte)channelType, 0, 0]));

    var file = JpegXsReader.FromBytes(_File(codestream, more: [channels]));
    var pixels = JpegXsFile.ToRawImage(file).PixelData;

    Assert.That(file.IsPremultiplied, Is.EqualTo(premultiplied));
    for (var i = 0; i < file.Planes[0].Length; ++i) {
      int red = file.Planes[0][i], alpha = file.Planes[3][i];
      Assert.That(pixels[4 * i + 3], Is.EqualTo(alpha));
      Assert.That(pixels[4 * i], Is.EqualTo(premultiplied && alpha != 0 ? Math.Min(255, (red * 255 + alpha / 2) / alpha) : red));
    }
  }

  /// <summary>The coding of JPEG XS is covered by patents of a licensing pool, so nothing here may offer to write it.</summary>
  [Test]
  [Category("Unit")]
  public void TheFormat_IsReadOnly() {
    var entry = FormatRegistry.GetEntry(ImageFormat.JpegXs)!;
    Assert.Multiple(() => {
      Assert.That(entry.SupportsWrite, Is.False);
      Assert.That(FormatRegistry.SupportedWriteFormats, Does.Not.Contain(entry));
      Assert.That(entry.VerifiedBy, Is.Empty);
    });
  }

  [Test]
  [Category("Unit")]
  public void ComponentsWithoutATransform_AreWhatTheBoxesSay() {
    // Given 4:4:4 components that were coded without a colour transform.
    var codestream = _Fixture("iso-long-headers-444-8.jxsc");

    // Then only a file that says so makes them red, green and blue.
    Assert.Multiple(() => {
      Assert.That(JpegXsReader.FromBytes(codestream).ColorModel, Is.EqualTo(JpegXsColorModel.YCbCr));
      Assert.That(JpegXsReader.FromBytes(_File(codestream, matrix: 1)).ColorModel, Is.EqualTo(JpegXsColorModel.YCbCr));
      Assert.That(JpegXsReader.FromBytes(_File(codestream, matrix: 0)).ColorModel, Is.EqualTo(JpegXsColorModel.Rgb));
    });
  }

  [Test]
  [Category("Unit")]
  public void DamagedBoxes_AreRefused() {
    var codestream = _Fixture("svt-lossless-rgb-8.jxsc");
    var file = _File(codestream);
    var noBrand = (byte[])file.Clone();
    noBrand[28] = (byte)'x';
    var longBox = (byte[])file.Clone();
    longBox[33] = 1;
    Assert.Multiple(() => {
      Assert.Throws<InvalidDataException>(() => JpegXsReader.FromBytes(noBrand));
      Assert.Throws<InvalidDataException>(() => JpegXsReader.FromBytes(longBox));
      Assert.Throws<InvalidDataException>(() => JpegXsReader.FromBytes(file[..150]), "no codestream");
      Assert.Throws<InvalidDataException>(() => JpegXsReader.FromBytes(file[..12]), "signature alone");
    });
  }

  /// <summary>Offset of the picture header's first field in a stream with a CAP marker of the given length.</summary>
  private static int _PictureHeader(byte[] data) => data.AsSpan().IndexOf((ReadOnlySpan<byte>)[0xFF, 0x12, 0, 26]) + 4;

  [Test]
  [Category("Unit")]
  public void ACutOffCodestream_IsRefusedWhereverItEnds([Values("iso-high420-8", "iso-bayer-grbg")] string name) {
    var data = _Fixture(name + ".jxsc");
    Assert.Multiple(() => {
      for (var length = 0; length < data.Length; length += length < 200 ? 1 : 37)
        Assert.Throws<InvalidDataException>(() => JpegXsReader.FromBytes(data[..length]), $"{length} bytes");
      Assert.Throws<InvalidDataException>(() => JpegXsReader.FromBytes(data[..^1]));
    });
  }

  [Test]
  [Category("Unit")]
  public void ASizeTheDataCannotHold_IsRefusedBeforeAnythingIsAllocated() {
    var data = _Fixture("iso-main422-10.jxsc");
    data.AsSpan(_PictureHeader(data) + 8, 4).Fill(0xFE);

    var before = GC.GetAllocatedBytesForCurrentThread();
    var failure = Assert.Throws<InvalidDataException>(() => JpegXsReader.FromBytes(data));

    Assert.Multiple(() => {
      Assert.That(failure!.Message, Does.Contain("65278x65278"));
      Assert.That(GC.GetAllocatedBytesForCurrentThread() - before, Is.LessThan(1 << 20));
    });
  }

  [Test]
  [Category("Unit")]
  public void APictureThatNeedsAnotherOne_IsRefusedByName() {
    var data = _Fixture("iso-high420-8.jxsc");
    byte[] temporal = [0xFF, 0x10, 0xFF, 0x50, 0, 4, 0, 0x40, .. data.AsSpan(data.AsSpan().IndexOf((ReadOnlySpan<byte>)[0xFF, 0x12]))];

    var failure = Assert.Throws<NotSupportedException>(() => JpegXsReader.FromBytes(temporal));

    Assert.Multiple(() => {
      Assert.That(failure!.Message, Does.Contain("TDC"));
      Assert.That(JpegXsReader.ReadImageInfo(temporal), Is.Null);
    });
  }

  [TestCase(16, 0, Description = "no components")]
  [TestCase(16, 9, Description = "nine components")]
  [TestCase(17, 8, Description = "another group size")]
  [TestCase(19, 17, Description = "coefficients of 17 bits")]
  [TestCase(20, 0x83, Description = "three raw count bits")]
  [TestCase(21, 0x02, Description = "an unknown colour transform")]
  [TestCase(22, 0x02, Description = "no horizontal level")]
  [TestCase(22, 0x12, Description = "more vertical levels than horizontal ones")]
  [TestCase(23, 0x20, Description = "a reserved quantiser")]
  [Category("Unit")]
  public void AReservedValueInTheHeader_IsRefused(int offset, int value) {
    var data = _Fixture("iso-main422-10.jxsc");
    data[_PictureHeader(data) + offset] = (byte)value;
    Assert.Throws<InvalidDataException>(() => JpegXsReader.FromBytes(data));
  }

  [Test]
  [Category("Unit")]
  public void DamagedCodestreams_AreReadOrRefused_AndQuickly() {
    var random = new Random(536);
    var sources = new[] { "iso-high420-8", "iso-bayer-bggr", "iso-lossless-gray-12", "svt-lossless-rgb-8", "iso-lossless-noise-16" }.Select(name => _Fixture(name + ".jxsc")).ToArray();
    var watch = Stopwatch.StartNew();
    for (var i = 0; i < 2000; ++i) {
      var data = (byte[])sources[i % sources.Length].Clone();
      for (var k = random.Next(1, 6); k > 0; --k)
        data[random.Next(random.Next(2) == 0 ? 120 : data.Length)] = (byte)random.Next(256);
      try {
        var file = JpegXsReader.FromBytes(data);
        Assert.That(JpegXsFile.ToRawImage(file).HasEnoughPixelData, Is.True);
      } catch (Exception failure) when (failure is InvalidDataException or NotSupportedException) {
        // Refused by name.
      }
    }

    Assert.That(watch.Elapsed, Is.LessThan(TimeSpan.FromMinutes(1)));
  }

  private static IEnumerable<TestCaseData> _OtherPictures() {
    var picture = new RawImage { Width = 8, Height = 8, Format = PixelFormat.Rgb24, PixelData = new byte[192] };
    yield return new TestCaseData(PngWriter.ToBytes(PngFile.FromRawImage(picture)), ImageFormat.Png).SetArgDisplayNames("Png");
    yield return new TestCaseData(BmpWriter.ToBytes(BmpFile.FromRawImage(picture)), ImageFormat.Bmp).SetArgDisplayNames("Bmp");
    yield return new TestCaseData(JpegWriter.ToBytes(JpegFile.FromRawImage(picture)), ImageFormat.Jpeg).SetArgDisplayNames("Jpeg");
  }

  [TestCaseSource(nameof(_OtherPictures))]
  [Category("Unit")]
  public void AnotherPictureUnderThisName_IsNotTakenForOne(byte[] data, ImageFormat format) {
    Assert.Multiple(() => {
      Assert.That(JpegXsReader.MatchesHeader(data), Is.False);
      Assert.Throws<InvalidDataException>(() => JpegXsReader.FromBytes(data));
      foreach (var extension in new[] { ".jxs", ".jxsc" }) {
        var file = new FileInfo(Path.Combine(TestContext.CurrentContext.WorkDirectory, $"renamed-{format}{extension}"));
        File.WriteAllBytes(file.FullName, data);
        try {
          Assert.That(FormatRegistry.DetectFromFile(file), Is.EqualTo(format), extension);
        } finally {
          file.Delete();
        }
      }
    });
  }

  [Test]
  [Category("Unit")]
  public void ThreeWaysIn_GiveTheSame() {
    var data = _Fixture("svt-422-10.jxsc");
    var file = new FileInfo(Path.Combine(TestContext.CurrentContext.TestDirectory, "JpegXsFixtures", "svt-422-10.jxsc"));
    using var stream = new MemoryStream(data);
    var expected = _Hash(JpegXsReader.FromBytes(data));
    Assert.Multiple(() => {
      Assert.That(_Hash(JpegXsReader.FromFile(file)), Is.EqualTo(expected));
      Assert.That(_Hash(JpegXsReader.FromStream(stream)), Is.EqualTo(expected));
      Assert.That(_Hash(JpegXsReader.FromSpan(data)), Is.EqualTo(expected));
      Assert.Throws<FileNotFoundException>(() => JpegXsReader.FromFile(new("missing.jxs")));
    });
  }
}
