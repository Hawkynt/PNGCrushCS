using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using FileFormat.Core;
using Hawkynt.FileFormats.Images;
using Hawkynt.FileFormats.Images.Tests;
using NUnit.Framework;

namespace FileFormat.CameraRaw.Tests;

/// <summary>Fujifilm RAF sensor data: every encoding, decoded back to the samples it was built from and held to LibRaw.</summary>
[TestFixture]
public sealed class FujiRafTests {

  private const int _CompressedWidth = 840; // one whole stripe and a partial one
  private const int _CompressedHeight = 48;

  // ------------------------------------------------------------------ fixtures

  private static FujiRafBuilder.Tag[] _XTransMeta(int width, int height) => [
    FujiRafBuilder.FullSize(height, width),
    FujiRafBuilder.CropTopLeft(0, 0),
    FujiRafBuilder.CropSize(height, width),
    FujiRafBuilder.ImageSize(height, width),
    FujiRafBuilder.Layout(superCcd: false),
    FujiRafBuilder.XTransLayout(FujiRafBuilder.XTrans),
  ];

  private static FujiRafBuilder.Tag[] _BayerMeta(int width, int height) => [
    FujiRafBuilder.FullSize(height, width),
    FujiRafBuilder.CropTopLeft(0, 0),
    FujiRafBuilder.CropSize(height, width),
    FujiRafBuilder.ImageSize(height, width),
    FujiRafBuilder.Layout(superCcd: false),
  ];

  private static readonly byte[] _Rggb = [0, 1, 1, 2];

  /// <summary>A compressed RAF: X-Trans under an X-T3's name, Bayer under a GFX 50S's.</summary>
  private static (byte[] Raf, ushort[] Expected, ushort[] Original) _Compressed(bool xTrans, int bits, bool lossy, int seed, int width = _CompressedWidth, int height = _CompressedHeight) {
    var original = FujiRafBuilder.Samples(width, height, bits, seed);
    byte[]? qBases = null;
    if (lossy) {
      qBases = new byte[height / 6];
      for (var i = 0; i < qBases.Length; ++i)
        qBases[i] = (byte)(i % 4);
    }

    var (stream, decoded) = FujiCompressedEncoder.Encode(original, width, height, xTrans, xTrans ? FujiRafBuilder.XTrans : _Rggb, bits, qBases);
    var tiff = FujiRafBuilder.SensorTiff(width, height, 14, stream);
    var raf = FujiRafBuilder.Raf(xTrans ? "X-T3" : "GFX 50S", xTrans ? _XTransMeta(width, height) : _BayerMeta(width, height), tiff);
    return (raf, decoded, original);
  }

  private static byte[] _Packed12(bool xTrans, ushort[] samples, int width, int height)
    => FujiRafBuilder.Raf(
      xTrans ? "X-E1" : "FinePix F550EXR",
      xTrans ? _XTransMeta(width, height) : _BayerMeta(width, height),
      FujiRafBuilder.SensorTiff(width, height, 12, FujiRafBuilder.Packed12Swapped(samples, width, height), packedFlag: 0));

  /// <summary>An older SuperCCD body: the samples straight in the sensor area, the size in the metadata.</summary>
  private static byte[] _SuperCcd(ushort[] samples, int width, int height, bool bigEndian, (int Left, int Top, int Width, int Height) crop)
    => FujiRafBuilder.Raf(
      "FinePix S5Pro",
      [
        FujiRafBuilder.FullSize(height, width),
        FujiRafBuilder.CropTopLeft(crop.Top, crop.Left),
        FujiRafBuilder.CropSize(crop.Height, crop.Width),
        FujiRafBuilder.ImageSize(crop.Height, crop.Width),
        FujiRafBuilder.Layout(superCcd: true),
        FujiRafBuilder.WhiteBalance(600, 400, 700),
        FujiRafBuilder.Black(64, 66, 62),
      ],
      FujiRafBuilder.Unpacked16(samples, bigEndian),
      exifBigEndian: bigEndian);

  private static void _AssertSamples(CameraRawSensor sensor, ushort[] expected, int width, int height) {
    Assert.That((sensor.Width, sensor.Height), Is.EqualTo((width, height)));
    var first = Enumerable.Range(0, expected.Length).FirstOrDefault(i => sensor.Samples[i] != expected[i], -1);
    Assert.That(first, Is.EqualTo(-1), () => $"first difference at ({first % width}, {first / width}): {sensor.Samples[first]} where {expected[first]} was encoded");
  }

  private static void _AssertLibRawAgrees(byte[] raf) {
    var theirs = LibRawOracle.Unprocessed(raf, ".raf");
    if (theirs == null)
      Assert.Inconclusive("LibRaw did not decode the file");

    var ours = RafSensorDecoder.Decode(raf);
    Assert.That(LibRawOracle.FirstDifference(ours, theirs.Value), Is.Null);
  }

  // ------------------------------------------------------------------ compressed

  [Test]
  [Category("Unit")]
  [TestCase(true, 14)]
  [TestCase(true, 12)]
  [TestCase(false, 14)]
  [TestCase(false, 16)]
  public void Compressed_Lossless_DecodesToTheSamplesEncoded(bool xTrans, int bits) {
    var (raf, expected, original) = _Compressed(xTrans, bits, lossy: false, seed: bits);
    Assert.That(expected, Is.EqualTo(original), "a lossless stream reproduces every sample");

    var sensor = RafSensorDecoder.Decode(raf);
    _AssertSamples(sensor, original, _CompressedWidth, _CompressedHeight);
    Assert.Multiple(() => {
      Assert.That(sensor.Codec, Is.EqualTo("Fujifilm compressed (lossless)"));
      Assert.That(sensor.BitsPerSample, Is.EqualTo(bits));
      Assert.That((sensor.CfaWidth, sensor.CfaHeight), Is.EqualTo(xTrans ? (6, 6) : (2, 2)));
      Assert.That(sensor.CfaPattern, Is.EqualTo(xTrans ? FujiRafBuilder.XTrans : _Rggb));
    });
  }

  [Test]
  [Category("Unit")]
  [TestCase(true)]
  [TestCase(false)]
  public void Compressed_Lossy_DecodesToWhatTheQuantiserLeft(bool xTrans) {
    var (raf, expected, original) = _Compressed(xTrans, 14, lossy: true, seed: 5);
    var sensor = RafSensorDecoder.Decode(raf);
    _AssertSamples(sensor, expected, _CompressedWidth, _CompressedHeight);
    Assert.That(sensor.Codec, Is.EqualTo("Fujifilm compressed (lossy)"));

    // A q-base of at most 3 keeps every sample within 3 of what was there.
    var worst = Enumerable.Range(0, original.Length).Max(i => Math.Abs(sensor.Samples[i] - original[i]));
    Assert.That(worst, Is.LessThanOrEqualTo(3));
    Assert.That(sensor.Samples, Is.Not.EqualTo(original), "a lossy stream should have quantised something");
  }

  [Test]
  [Category("Conformance")]
  [TestCase(true, 14, false)]
  [TestCase(true, 12, false)]
  [TestCase(false, 14, false)]
  [TestCase(true, 14, true)]
  [TestCase(false, 14, true)]
  public void Compressed_AgreesWithLibRaw(bool xTrans, int bits, bool lossy)
    => _AssertLibRawAgrees(_Compressed(xTrans, bits, lossy, seed: 11).Raf);

  [Test]
  [Category("Unit")]
  public void Compressed_ReadHeader_StatesTheStreamGeometryWithoutDecoding() {
    var (raf, _, _) = _Compressed(true, 14, lossy: false, seed: 3);
    var header = RafSensorDecoder.ReadHeader(raf);
    Assert.Multiple(() => {
      Assert.That((header.Width, header.Height), Is.EqualTo((_CompressedWidth, _CompressedHeight)));
      Assert.That(header.Samples, Is.Empty);
      Assert.That(header.WhiteLevel, Is.EqualTo(16383));
    });
  }

  // ------------------------------------------------------------------ uncompressed

  [Test]
  [Category("Unit")]
  [TestCase(true)]
  [TestCase(false)]
  public void Packed12_DecodesToTheSamplesPacked(bool xTrans) {
    const int width = 102, height = 30;
    var samples = FujiRafBuilder.Samples(width, height, 12, 21);
    var sensor = RafSensorDecoder.Decode(_Packed12(xTrans, samples, width, height));
    _AssertSamples(sensor, samples, width, height);
    Assert.Multiple(() => {
      Assert.That(sensor.Codec, Is.EqualTo("Fujifilm packed 12-bit"));
      Assert.That(sensor.WhiteLevel, Is.EqualTo(4095));
    });
  }

  [Test]
  [Category("Conformance")]
  [TestCase(true)]
  [TestCase(false)]
  public void Packed12_AgreesWithLibRaw(bool xTrans) {
    const int width = 102, height = 30;
    _AssertLibRawAgrees(_Packed12(xTrans, FujiRafBuilder.Samples(width, height, 12, 22), width, height));
  }

  [Test]
  [Category("Unit")]
  public void Packed12_WithoutLayoutFlag_IsOneBitStreamARow() {
    const int width = 50, height = 24;
    var samples = FujiRafBuilder.Samples(width, height, 12, 23);
    var raf = FujiRafBuilder.Raf("FinePix F550EXR", _BayerMeta(width, height),
      FujiRafBuilder.SensorTiff(width, height, 12, FujiRafBuilder.PackedMsb(samples, width, height, 12)));
    _AssertSamples(RafSensorDecoder.Decode(raf), samples, width, height);
  }

  [Test]
  [Category("Unit")]
  public void Packed12_SwappedPairsWithAnOddWidth_AreRefused() {
    const int width = 101, height = 24;
    var raf = FujiRafBuilder.Raf("X-E1", _XTransMeta(width, height),
      FujiRafBuilder.SensorTiff(width, height, 12, new byte[width * height * 3 / 2 + 2], packedFlag: 0));
    Assert.Throws<InvalidDataException>(() => RafSensorDecoder.Decode(raf));
  }

  private static byte[] _Packed14(ushort[] samples, int width, int height)
    => FujiRafBuilder.Raf("X-T3", _XTransMeta(width, height), FujiRafBuilder.SensorTiff(width, height, 14, FujiRafBuilder.Packed14(samples, width, height)));

  [Test]
  [Category("Unit")]
  [TestCase(96)]  // whole 28-byte groups
  [TestCase(100)] // seven-byte groups, the row not a multiple of 28 bytes
  public void Packed14_DecodesToTheSamplesPacked(int width) {
    const int height = 24;
    var samples = FujiRafBuilder.Samples(width, height, 14, width);
    var sensor = RafSensorDecoder.Decode(_Packed14(samples, width, height));
    _AssertSamples(sensor, samples, width, height);
    Assert.That(sensor.Codec, Is.EqualTo("Fujifilm packed 14-bit"));
  }

  [Test]
  [Category("Conformance")]
  [TestCase(96)]
  [TestCase(100)]
  public void Packed14_AgreesWithLibRaw(int width)
    => _AssertLibRawAgrees(_Packed14(FujiRafBuilder.Samples(width, 24, 14, width + 1), width, 24));

  private static byte[] _Unpacked(ushort[] samples, int width, int height)
    => FujiRafBuilder.Raf("X-T2", _XTransMeta(width, height), FujiRafBuilder.SensorTiff(width, height, 14, FujiRafBuilder.Unpacked16(samples, bigEndian: false)));

  [Test]
  [Category("Unit")]
  public void Unpacked16_OddWidth_DecodesToTheSamplesStored() {
    const int width = 101, height = 25;
    var samples = FujiRafBuilder.Samples(width, height, 14, 31);
    var sensor = RafSensorDecoder.Decode(_Unpacked(samples, width, height));
    _AssertSamples(sensor, samples, width, height);
    Assert.That(sensor.Codec, Is.EqualTo("Fujifilm uncompressed 16-bit"));
  }

  [Test]
  [Category("Conformance")]
  public void Unpacked16_AgreesWithLibRaw()
    => _AssertLibRawAgrees(_Unpacked(FujiRafBuilder.Samples(101, 25, 14, 32), 101, 25));

  // ------------------------------------------------------------------ SuperCCD

  private const int _SuperWidth = 64, _SuperHeight = 40;
  private static readonly (int Left, int Top, int Width, int Height) _SuperCrop = (4, 2, 56, 36);

  [Test]
  [Category("Unit")]
  [TestCase(true)]
  [TestCase(false)]
  public void SuperCcd_DecodesInTheExifByteOrder(bool bigEndian) {
    var samples = FujiRafBuilder.Samples(_SuperWidth, _SuperHeight, 14, 41);
    var sensor = RafSensorDecoder.Decode(_SuperCcd(samples, _SuperWidth, _SuperHeight, bigEndian, _SuperCrop));
    _AssertSamples(sensor, samples, _SuperWidth, _SuperHeight);
  }

  [Test]
  [Category("Unit")]
  public void SuperCcd_Geometry_IsTheDiagonalLayoutLibRawUses() {
    var samples = FujiRafBuilder.Samples(_SuperWidth, _SuperHeight, 14, 42);
    var sensor = RafSensorDecoder.Decode(_SuperCcd(samples, _SuperWidth, _SuperHeight, true, _SuperCrop));
    Assert.Multiple(() => {
      Assert.That(sensor.Crop, Is.EqualTo(_SuperCrop));
      Assert.That(sensor.FujiLayoutWidth, Is.EqualTo(28), "layout 0 packs two samples per diagonal step: half the picture width");
      Assert.That((sensor.CfaWidth, sensor.CfaHeight), Is.EqualTo((4, 2)));
      Assert.That(sensor.WhiteLevel, Is.EqualTo(0x3E00));
      Assert.That(sensor.WhiteBalance, Is.EqualTo(new[] { 600f, 400f, 700f }));
    });

    // Every stored sample is the upright grid point LibRaw's raw2image puts it at, and the filter colour
    // there is the upright Bayer cell's (G B / R G for an even layout width).
    for (var row = 0; row < _SuperCrop.Height; ++row)
      for (var col = 0; col < _SuperCrop.Width; ++col) {
        var r = 28 - 1 + row - (col >> 1);
        var c = row + ((col + 1) >> 1);
        var upright = (r & 1, c & 1) switch { (0, 0) => 1, (0, 1) => 2, (1, 0) => 0, _ => 1 };
        Assert.That(sensor.ColorAt(_SuperCrop.Left + col, _SuperCrop.Top + row), Is.EqualTo(upright), $"colour at stored ({col}, {row})");
        var black = upright switch { 0 => 64, 2 => 62, _ => 66 };
        Assert.That(sensor.BlackAt(_SuperCrop.Left + col, _SuperCrop.Top + row), Is.EqualTo(black));
      }

    // The upright picture: 27/√½ wide, ((36 + 28 - 1) - 27)/√½ high.
    Assert.That(SensorRenderer.OutputSize(sensor), Is.EqualTo((38, 50)));
    var (width, height, rgb) = SensorRenderer.Render(sensor);
    Assert.That((width, height, rgb.Length), Is.EqualTo((38, 50, 38 * 50 * 3)));
  }

  [Test]
  [Category("Conformance")]
  [TestCase(true)]
  [TestCase(false)]
  public void SuperCcd_AgreesWithLibRaw(bool bigEndian)
    => _AssertLibRawAgrees(_SuperCcd(FujiRafBuilder.Samples(_SuperWidth, _SuperHeight, 14, 43), _SuperWidth, _SuperHeight, bigEndian, _SuperCrop));

  [Test]
  [Category("Conformance")]
  public void SuperCcd_RendersToTheSizeLibRawRotatesTo() {
    var samples = _Smooth(_SuperWidth, _SuperHeight, 14, superCcd: true);
    var raf = _SuperCcd(samples, _SuperWidth, _SuperHeight, true, _SuperCrop);
    var theirs = _DcrawEmu(raf, cameraBalance: true);
    if (theirs == null)
      Assert.Inconclusive("LibRaw did not develop the file");

    var file = CameraRawReader.FromBytes(raf);
    Assert.That((file.Width, file.Height), Is.EqualTo((theirs.Value.Width, theirs.Value.Height)));

    // And the picture lands where LibRaw's does: a scene that changes along the stored rows comes out
    // in the same diagonal bands. Compared in linear light, inside the diamond, away from its edges.
    double sum = 0;
    var count = 0;
    for (var y = 3; y < file.Height - 3; ++y)
      for (var x = 3; x < file.Width - 3; ++x) {
        var inside = true;
        for (var dy = -3; dy <= 3 && inside; ++dy)
          for (var dx = -3; dx <= 3 && inside; ++dx)
            inside = theirs.Value.Rgb[((y + dy) * file.Width + x + dx) * 3 + 1] > 0;
        if (!inside)
          continue;

        for (var c = 0; c < 3; ++c) {
          var at = (y * file.Width + x) * 3 + c;
          sum += Math.Abs(_FromSrgb(file.PixelData[at]) - theirs.Value.Rgb[at] / 65535.0);
          ++count;
        }
      }

    Assert.That(count, Is.GreaterThan(file.Width * file.Height / 4), "most of the picture lies inside the diamond");
    Assert.That(sum / count, Is.LessThan(0.03), "mean linear difference inside the diamond");
  }

  // ------------------------------------------------------------------ rendering

  /// <summary>A scene that changes slowly, so interpolation differences stay small and only a wrong layout shows.</summary>
  private static ushort[] _Smooth(int width, int height, int bits, bool superCcd = false, byte[]? pattern = null, int patternWidth = 0) {
    var max = (1 << bits) - 1;
    var samples = new ushort[width * height];
    for (var y = 0; y < height; ++y)
      for (var x = 0; x < width; ++x) {
        var colour = pattern == null ? 1 : pattern[(y % patternWidth) * patternWidth + x % patternWidth];
        var level = colour switch {
          0 => 0.55 + 0.25 * Math.Sin(x / 60.0),
          1 => 0.45 + 0.2 * Math.Cos(y / 17.0),
          _ => 0.30 + 0.15 * Math.Sin((x + y) / 80.0),
        };
        samples[y * width + x] = (ushort)Math.Round(level * max);
      }

    return samples;
  }

  /// <summary>LibRaw's development, linear, the camera's own primaries, 16 bits; no white balance, or the camera's.</summary>
  private static (int Width, int Height, ushort[] Rgb)? _DcrawEmu(byte[] raf, bool cameraBalance = false) {
    var directory = Path.Combine(Path.GetTempPath(), "dcraw-emu-" + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(directory);
    try {
      var input = Path.Combine(directory, "input.raf");
      var output = Path.Combine(directory, "output.tiff");
      File.WriteAllBytes(input, raf);
      var balance = cameraBalance ? "-w" : "-r 1 1 1 1";
      using var process = ExternalTool.StartOrIgnore("dcraw_emu", $"-q 3 -o 0 -4 -T {balance} -c 0 -t 0 -Z \"{output}\" \"{input}\"");
      process.StandardOutput.ReadToEnd();
      process.StandardError.ReadToEnd();
      process.WaitForExit();
      if (process.ExitCode != 0 || !File.Exists(output))
        return null;

      return _ReadRgb16Tiff(File.ReadAllBytes(output), 3);
    } finally {
      try { Directory.Delete(directory, recursive: true); } catch { /* best effort */ }
    }
  }

  private static (int Width, int Height, ushort[] Rgb) _ReadRgb16Tiff(byte[] tiff, int channels) {
    var little = tiff[0] == (byte)'I';
    ushort U16(int at) => little ? BinaryPrimitives.ReadUInt16LittleEndian(tiff.AsSpan(at)) : BinaryPrimitives.ReadUInt16BigEndian(tiff.AsSpan(at));
    uint U32(int at) => little ? BinaryPrimitives.ReadUInt32LittleEndian(tiff.AsSpan(at)) : BinaryPrimitives.ReadUInt32BigEndian(tiff.AsSpan(at));
    var ifd = (int)U32(4);
    int width = 0, height = 0, start = 0;
    for (var i = 0; i < U16(ifd); ++i) {
      var entry = ifd + 2 + i * 12;
      var type = U16(entry + 2);
      var value = type == 3 ? U16(entry + 8) : (int)U32(entry + 8);
      switch (U16(entry)) {
        case 256: width = value; break;
        case 257: height = value; break;
        case 273: start = value; break;
      }
    }

    var rgb = new ushort[width * height * channels];
    for (var i = 0; i < rgb.Length; ++i)
      rgb[i] = U16(start + i * 2);

    return (width, height, rgb);
  }

  private static double _FromSrgb(byte value) {
    var v = value / 255.0;
    return v <= 0.04045 ? v / 12.92 : Math.Pow((v + 0.055) / 1.055, 2.4);
  }

  [Test]
  [Category("Conformance")]
  public void XTrans_RendersCloseToLibRaw() {
    // A smooth scene in the X-Trans layout, compressed, then developed both ways without colour
    // management: our sRGB output is taken back to linear and set against LibRaw's linear 16 bits.
    // LibRaw's Markesteijn interpolation works in 512-pixel tiles and refuses anything smaller.
    const int width = 840, height = 516;
    var samples = _Smooth(width, height, 14, pattern: FujiRafBuilder.XTrans, patternWidth: 6);
    var (stream, _) = FujiCompressedEncoder.Encode(samples, width, height, true, FujiRafBuilder.XTrans, 14);
    var raf = FujiRafBuilder.Raf("X-T3", _XTransMeta(width, height), FujiRafBuilder.SensorTiff(width, height, 14, stream));

    var theirs = _DcrawEmu(raf);
    if (theirs == null)
      Assert.Inconclusive("LibRaw did not develop the file");

    var (ourWidth, ourHeight, rgb) = CameraRawReader.FromBytes(raf) is var file ? (file.Width, file.Height, file.PixelData) : default;
    Assert.That((ourWidth, ourHeight), Is.EqualTo((theirs.Value.Width, theirs.Value.Height)));

    // Away from the border, where each demosaic makes up its own edge handling.
    double sum = 0;
    var count = 0;
    var worst = 0.0;
    for (var y = 6; y < ourHeight - 6; ++y)
      for (var x = 6; x < ourWidth - 6; ++x)
        for (var c = 0; c < 3; ++c) {
          var at = (y * ourWidth + x) * 3 + c;
          var difference = Math.Abs(_FromSrgb(rgb[at]) - theirs.Value.Rgb[at] / 65535.0);
          sum += difference;
          worst = Math.Max(worst, difference);
          ++count;
        }

    // Interpolations differ (a 3×3 mean against Markesteijn's three passes) and our side is 8 bits,
    // but on this scene both land within a few percent; a 2×2 reading of the 6×6 cell misses by tens.
    Assert.That(sum / count, Is.LessThan(0.01), "mean linear difference");
    Assert.That(worst, Is.LessThan(0.05), "largest linear difference");
  }

  // ------------------------------------------------------------------ reader integration

  [Test]
  [Category("Unit")]
  public void ReadImageInfo_MatchesTheFullDecode() {
    foreach (var raf in new[] {
               _Compressed(true, 14, false, 61).Raf,
               _Packed12(false, FujiRafBuilder.Samples(102, 30, 12, 62), 102, 30),
               _SuperCcd(FujiRafBuilder.Samples(_SuperWidth, _SuperHeight, 14, 63), _SuperWidth, _SuperHeight, true, _SuperCrop),
             }) {
      var info = CameraRawFile.ReadImageInfo(raf);
      var file = CameraRawReader.FromBytes(raf);
      Assert.That(info, Is.Not.Null);
      Assert.Multiple(() => {
        Assert.That((info!.Value.Width, info.Value.Height), Is.EqualTo((file.Width, file.Height)));
        Assert.That(file.Manufacturer, Is.EqualTo(CameraRawManufacturer.Fujifilm));
        Assert.That(file.Sensor, Is.Not.Null);
        Assert.That(file.PixelData.Length, Is.EqualTo(file.Width * file.Height * 3));
      });
    }
  }

  [Test]
  [Category("Unit")]
  public void DetectFromBytes_RecognisesARaf() {
    var (raf, _, _) = _Compressed(true, 14, false, 71);
    Assert.That(FormatRegistry.DetectFromBytes(raf), Is.EqualTo(ImageFormat.CameraRaw));
  }

  [Test]
  [Category("Unit")]
  [TestCase(ImageFormat.Jpeg)]
  [TestCase(ImageFormat.Png)]
  [TestCase(ImageFormat.Bmp)]
  public void ForeignFileRenamedRaf_IsNotDrawnAsARaf(ImageFormat format) {
    var image = new RawImage { Width = 16, Height = 12, Format = PixelFormat.Rgb24, PixelData = Enumerable.Range(0, 16 * 12 * 3).Select(static i => (byte)(i * 7)).ToArray() };
    var bytes = FormatRegistry.Write(image, format) ?? throw new InvalidOperationException($"no {format} writer");
    Assert.Multiple(() => {
      Assert.That(RafSensorDecoder.Claims(bytes), Is.False);
      Assert.That(FormatRegistry.DetectFromBytes(bytes), Is.EqualTo(format));
      Assert.That(() => CameraRawReader.FromBytes(bytes), Throws.InstanceOf<InvalidDataException>().Or.InstanceOf<NotSupportedException>());
    });
  }

  // ------------------------------------------------------------------ refusals

  [Test]
  [Category("Unit")]
  public void Truncated_IsRefused() {
    var (raf, _, _) = _Compressed(true, 14, false, 81);
    foreach (var length in new[] { 60, 120, raf.Length / 2, raf.Length - 40 }) {
      var cut = raf[..length];
      Assert.That(RafSensorDecoder.Claims(cut), Is.True, $"cut at {length}: a damaged RAF is still claimed, so it is refused rather than previewed");
      Assert.Throws<InvalidDataException>(() => RafSensorDecoder.Decode(cut), $"cut at {length}");
    }

    var samples = FujiRafBuilder.Samples(102, 30, 12, 82);
    var packed = _Packed12(true, samples, 102, 30);
    Assert.Throws<InvalidDataException>(() => RafSensorDecoder.Decode(packed[..^10]));

    var super = _SuperCcd(FujiRafBuilder.Samples(_SuperWidth, _SuperHeight, 14, 83), _SuperWidth, _SuperHeight, true, _SuperCrop);
    Assert.Throws<InvalidDataException>(() => RafSensorDecoder.Decode(super[..^1]));
    Assert.Throws<InvalidDataException>(() => CameraRawReader.FromBytes(super[..^1]));
  }

  [Test]
  [Category("Unit")]
  public void CorruptCompressedStream_IsRefused() {
    const int width = 840, height = 48;
    var (stream, _) = FujiCompressedEncoder.Encode(FujiRafBuilder.Samples(width, height, 14, 91), width, height, true, FujiRafBuilder.XTrans, 14);

    // Every bit of the coded stripes zero: the unary prefix never ends.
    var zeroed = (byte[])stream.Clone();
    Array.Clear(zeroed, 32, zeroed.Length - 32);
    for (var i = 0; i < 2; ++i)
      BinaryPrimitives.WriteUInt32BigEndian(zeroed.AsSpan(16 + i * 4), BinaryPrimitives.ReadUInt32BigEndian(stream.AsSpan(16 + i * 4)));
    Assert.Throws<InvalidDataException>(() => RafSensorDecoder.Decode(FujiRafBuilder.Raf("X-T3", _XTransMeta(width, height), FujiRafBuilder.SensorTiff(width, height, 14, zeroed))));

    // A stripe that claims more bytes than the file has.
    var oversized = (byte[])stream.Clone();
    BinaryPrimitives.WriteUInt32BigEndian(oversized.AsSpan(16), 0x7FFFFFFF);
    Assert.Throws<InvalidDataException>(() => RafSensorDecoder.Decode(FujiRafBuilder.Raf("X-T3", _XTransMeta(width, height), FujiRafBuilder.SensorTiff(width, height, 14, oversized))));

    // A header whose geometry does not add up.
    var badHeader = (byte[])stream.Clone();
    BinaryPrimitives.WriteUInt16BigEndian(badHeader.AsSpan(14), 99);
    Assert.Throws<InvalidDataException>(() => RafSensorDecoder.Decode(FujiRafBuilder.Raf("X-T3", _XTransMeta(width, height), FujiRafBuilder.SensorTiff(width, height, 14, badHeader))));

    // X-Trans samples with a Bayer file around them.
    Assert.Throws<InvalidDataException>(() => RafSensorDecoder.Decode(FujiRafBuilder.Raf("X-T3", _BayerMeta(width, height), FujiRafBuilder.SensorTiff(width, height, 14, stream))));
  }

  [Test]
  [Category("Unit")]
  public void OversizedGeometry_IsRefusedBeforeAnythingIsAllocated() {
    var raf = FujiRafBuilder.Raf("X-E1", _XTransMeta(64, 64), FujiRafBuilder.SensorTiff(60000, 60000, 12, new byte[64], packedFlag: 0));
    Assert.Throws<InvalidDataException>(() => RafSensorDecoder.Decode(raf));
    Assert.Throws<InvalidDataException>(() => RafSensorDecoder.ReadHeader(raf));

    // A compressed header stating a full-size sensor over a few bytes of data.
    var header = new byte[64];
    BinaryPrimitives.WriteUInt16BigEndian(header, 0x4953);
    header[2] = 1;
    header[3] = 16;
    header[4] = 14;
    BinaryPrimitives.WriteUInt16BigEndian(header.AsSpan(5), 0x4002);
    BinaryPrimitives.WriteUInt16BigEndian(header.AsSpan(7), 0x3000);
    BinaryPrimitives.WriteUInt16BigEndian(header.AsSpan(9), 0x3000);
    BinaryPrimitives.WriteUInt16BigEndian(header.AsSpan(11), 0x300);
    header[13] = 0x10;
    BinaryPrimitives.WriteUInt16BigEndian(header.AsSpan(14), 0x4002 / 6);
    var compressed = FujiRafBuilder.Raf("X-T3", _XTransMeta(64, 64), FujiRafBuilder.SensorTiff(0x3000, 0x4002, 14, header));
    Assert.Throws<InvalidDataException>(() => RafSensorDecoder.Decode(compressed));
  }

  [Test]
  [Category("Unit")]
  public void UnknownEncoding_IsLeftToThePreview() {
    // A RAF whose headers hold but whose 14-bit samples are in no layout decoded here: not claimed,
    // so the reader falls back to the camera's own JPEG — which this one does not carry in a form
    // the preview path draws, so the reader still refuses it.
    const int width = 64, height = 24;
    var raf = FujiRafBuilder.Raf("X-T3", _XTransMeta(width, height), FujiRafBuilder.SensorTiff(width, height, 14, new byte[width * height]));
    Assert.That(RafSensorDecoder.Claims(raf), Is.False);
    Assert.That(CameraRawFile.ReadImageInfo(raf), Is.Null);
  }

  // ------------------------------------------------------------------ real files

  /// <summary>Every RAF in the corpus, decoded and held to LibRaw sample for sample.</summary>
  [Test]
  [Explicit]
  [Category("Regression")]
  public void Corpus_EveryRafAgreesWithLibRaw() {
    var files = LibRawOracle.CorpusFiles(".raf").ToArray();
    if (files.Length == 0)
      Assert.Ignore($"set {LibRawOracle.CorpusVariable} to a folder of RAF files");

    var failures = new System.Collections.Generic.List<string>();
    foreach (var path in files) {
      var name = Path.GetFileName(path);
      var theirs = LibRawOracle.UnprocessedFile(path);
      if (theirs == null) {
        TestContext.Out.WriteLine($"{name}: LibRaw does not decode it");
        continue;
      }

      try {
        var bytes = File.ReadAllBytes(path);
        var ours = RafSensorDecoder.Decode(bytes);
        var difference = LibRawOracle.FirstDifference(ours, theirs.Value);
        TestContext.Out.WriteLine($"{name}: {ours.Codec}, {ours.Width}x{ours.Height}: {difference ?? "identical"}");
        if (difference != null)
          failures.Add($"{name}: {difference}");

        // A two-frame EXR or SuperCCD SR file: the second frame too, against LibRaw's shot 1.
        if (_HasSecondFrame(bytes) && _UnprocessedSecondFrame(path) is { } second) {
          var ourSecond = RafSensorDecoder.Decode(bytes, 1);
          var secondDifference = LibRawOracle.FirstDifference(ourSecond, second);
          TestContext.Out.WriteLine($"{name} frame 2: {ourSecond.Codec}, {ourSecond.Width}x{ourSecond.Height}: {secondDifference ?? "identical"}");
          if (secondDifference != null)
            failures.Add($"{name} frame 2: {secondDifference}");
        }

        var info = CameraRawFile.ReadImageInfo(bytes);
        var (width, height) = SensorRenderer.OutputSize(ours);
        if (info == null || info.Value.Width != width || info.Value.Height != height)
          failures.Add($"{name}: header info {info?.Width}x{info?.Height}, decode renders {width}x{height}");
      } catch (Exception exception) when (exception is InvalidDataException or NotSupportedException) {
        TestContext.Out.WriteLine($"{name}: {exception.Message}");
        failures.Add($"{name}: {exception.Message}");
      }
    }

    Assert.That(failures, Is.Empty);
  }

  private static bool _HasSecondFrame(byte[] raf)
    => raf.Length >= 136 && BinaryPrimitives.ReadUInt32BigEndian(raf.AsSpan(84)) > 120 && BinaryPrimitives.ReadUInt32BigEndian(raf.AsSpan(120)) != 0;

  /// <summary>LibRaw's raw_image of a file's second frame (<c>unprocessed_raw -s 1</c>).</summary>
  private static (int Width, int Height, ushort[] Samples)? _UnprocessedSecondFrame(string path) {
    var output = path + "-1.tiff";
    using var process = ExternalTool.StartOrIgnore("unprocessed_raw", $"-q -s 1 -T \"{path}\"");
    process.StandardOutput.ReadToEnd();
    process.StandardError.ReadToEnd();
    process.WaitForExit();
    try {
      if (process.ExitCode != 0 || !File.Exists(output))
        return null;

      var (width, height, samples) = _ReadRgb16Tiff(File.ReadAllBytes(output), 1);
      return (width, height, samples);
    } finally {
      try { File.Delete(output); } catch { /* best effort */ }
    }
  }

  [Test]
  [Category("Unit")]
  public void SecondFrame_DecodesFromTheOffsetsTablesSecondRow() {
    // Two frames of packed 12-bit Bayer, as an EXR body writes them: the second with its own
    // metadata container and its own sensor area, found through offsets 120 and 128.
    const int width = 102, height = 30;
    var first = FujiRafBuilder.Samples(width, height, 12, 101);
    var second = FujiRafBuilder.Samples(width, height, 12, 102);
    var one = _Packed12(false, first, width, height);
    var metaOffset = (int)BinaryPrimitives.ReadUInt32BigEndian(one.AsSpan(92));
    var metaLength = (int)BinaryPrimitives.ReadUInt32BigEndian(one.AsSpan(96));
    var secondArea = FujiRafBuilder.SensorTiff(width, height, 12, FujiRafBuilder.Packed12Swapped(second, width, height), packedFlag: 0);

    var two = new byte[one.Length + secondArea.Length];
    one.CopyTo(two, 0);
    secondArea.CopyTo(two, one.Length);
    BinaryPrimitives.WriteUInt32BigEndian(two.AsSpan(120), (uint)metaOffset);
    BinaryPrimitives.WriteUInt32BigEndian(two.AsSpan(124), (uint)metaLength);
    BinaryPrimitives.WriteUInt32BigEndian(two.AsSpan(128), (uint)one.Length);
    BinaryPrimitives.WriteUInt32BigEndian(two.AsSpan(132), (uint)secondArea.Length);

    _AssertSamples(RafSensorDecoder.Decode(two), first, width, height);
    _AssertSamples(RafSensorDecoder.Decode(two, 1), second, width, height);
    Assert.Throws<InvalidDataException>(() => RafSensorDecoder.Decode(one, 1), "a one-frame file has no second");
  }
}
