using System;
using System.IO;
using System.Linq;
using FileFormat.Core;
using Hawkynt.FileFormats.Images;
using static FileFormat.CameraRaw.Tests.PanasonicFixtures;

namespace FileFormat.CameraRaw.Tests;

/// <summary>
/// Panasonic RW2 / Leica RWL / Panasonic RAW sensor decoding: every encoding from synthetic files
/// whose samples are known, the same files against LibRaw, and the refusals.
/// </summary>
[TestFixture]
public sealed class PanasonicRw2Tests {

  private static CameraRawSensor _Decode(byte[] file) => CameraRawReader.ReadSensor(file);

  private static void _AssertSamples(CameraRawSensor sensor, ushort[] expected) {
    Assert.That(sensor.Samples.Length, Is.EqualTo(expected.Length));
    var first = Enumerable.Range(0, expected.Length).FirstOrDefault(i => sensor.Samples[i] != expected[i], -1);
    Assert.That(first, Is.EqualTo(-1), () => $"first difference at ({first % sensor.Width}, {first / sensor.Width}): {sensor.Samples[first]} where {expected[first]} was encoded");
  }

  // LibRaw takes no picture smaller than 22 in either direction, so the files compared with it are larger.
  private static void _AssertLibRaw(byte[] file, string extension = ".rw2") {
    var ours = _Decode(file);
    var theirs = LibRawOracle.Unprocessed(file, extension);
    if (theirs == null)
      Assert.Inconclusive("LibRaw did not decode the file (an older LibRaw than the encoding).");

    Assert.That(LibRawOracle.FirstDifference(ours, theirs!.Value), Is.Null);
  }

  // ---- fixtures per encoding --------------------------------------------------------------------

  // 112×80 is 640 groups, 10 240 bytes: the stream crosses the window's split at 0x2008 mid-block.
  private static (byte[] File, ushort[] Samples) _V4(int width = 112, int height = 80) {
    var samples = Smooth(width, height, 16, 4000, 120, 4);
    // Some rows with large jumps that keep the low nibble, which only the 4-bit shift reaches.
    for (var y = 3; y < height; y += 7)
      for (var x = 0; x < width; ++x)
        samples[y * width + x] = (ushort)((16 + (x * 37 + y * 11) % 240) << 4 | (x & 1) * 5);
    var header = new Header(width, height, 4, 12, "DMC-GH2") { Cfa = 4, Borders = (2, 4, (ushort)(height - 2), (ushort)(width - 8)) };
    return (Rw2(header, EncodeV4(samples, width, height, 0x2008)), samples);
  }

  private static (byte[] File, ushort[] Samples) _V5(int width, int height, int bits) {
    var samples = Smooth(width, height, 0, (1 << bits) - 1, 1 << (bits - 3), bits);
    var header = new Header(width, height, 5, bits, "DC-GH5S") { Black = [128, 129, 130], Linearity = bits == 14 ? [16383, 16383, 16383] : [4095, 4095, 4095] };
    return (Rw2(header, EncodeV5(samples, width, height, bits, 0x2008)), samples);
  }

  private static (byte[] File, ushort[] Samples) _V6(int width, int height, int bits) {
    var samples = Smooth(width, height, 700, (1 << bits) - 400, bits == 12 ? 60 : 300, bits + 6);
    var header = new Header(width, height, 6, bits, "DC-S1") { Black = [511, 512, 513], Linearity = bits == 14 ? [16383, 16383, 16383] : [4095, 4095, 4095] };
    return (Rw2(header, EncodeV6(samples, width, bits)), samples);
  }

  private static (byte[] File, ushort[] Samples) _V7(int width, int height, int bits) {
    var samples = Smooth(width, height, 0, (1 << bits) - 1, 1 << (bits - 2), bits + 7);
    var header = new Header(width, height, 7, bits, "DC-S1R") { Black = [511, 511, 511], Linearity = bits == 14 ? [16383, 16383, 16383] : [4095, 4095, 4095] };
    return (Rw2(header, EncodeV7(samples, bits)), samples);
  }

  private static (byte[] File, ushort[] Samples) _V8(int[] widths, int[] heights) {
    int width = widths.Sum(), height = heights.Sum();
    var samples = Smooth(width, height, 1500, 65000, 3000, 8);
    var header = new Header(width, height, 8, 16, "DC-GH6") { Black = [2048, 2048, 2048], Linearity = [65535, 65535, 65535] };
    var file = Rw2V8(header, samples, widths, heights);

    // An odd strip width leaves its last column unwritten, as LibRaw leaves it.
    var expected = (ushort[])samples.Clone();
    var left = 0;
    foreach (var w in widths) {
      if ((w & 1) != 0)
        for (var y = 0; y < height; ++y)
          expected[y * width + left + w - 1] = 0;
      left += w;
    }
    return (file, expected);
  }

  // ---- RawFormat 1-4 ----------------------------------------------------------------------------

  [Test]
  [Category("Unit")]
  public void V4_DecodesTheEncodedSamples_AcrossTheSectionSplit() {
    var (file, samples) = _V4();
    var sensor = _Decode(file);
    _AssertSamples(sensor, samples);
    Assert.That(sensor.Codec, Is.EqualTo("Panasonic v4 12-bit"));
  }

  [Test]
  [Category("Unit")]
  public void V4_CarriesTheHeader() {
    var (file, _) = _V4();
    var sensor = _Decode(file);
    Assert.Multiple(() => {
      Assert.That(sensor.CfaPattern, Is.EqualTo(new byte[] { 2, 1, 1, 0 }), "tag 9 = 4 is blue top-left");
      Assert.That(sensor.BlackLevels, Is.EqualTo(new[] { 15, 15, 15, 15 }), "RawFormat 4 states black 15 low");
      Assert.That(sensor.WhiteLevel, Is.EqualTo(4079), "4095 is lowered by 16, as LibRaw lowers it");
      Assert.That(sensor.WhiteBalance, Is.EqualTo(new[] { 512f, 256f, 400f }));
      Assert.That(sensor.Crop, Is.EqualTo((4, 2, 112 - 8 - 4, 80 - 4)));
      Assert.That(sensor.BitsPerSample, Is.EqualTo(12));
    });
  }

  [Test]
  [Category("Conformance")]
  public void V4_MatchesLibRaw() => _AssertLibRaw(_V4().File);

  [Test]
  [Category("Conformance")]
  [TestCase(37, 23, 1)]
  [TestCase(23, 22, 2)]
  [TestCase(4760 / 34, 24, 3)]
  public void V4_ArbitraryStreams_MatchLibRaw(int width, int height, int seed) {
    // Any bytes are a v4 stream; with widths that are not whole groups the groups run across rows
    // and LibRaw's reading of the window is all there is to agree with.
    var strip = new byte[((int)((long)width * height * 16 / 14) / 0x4000 + 2) * 0x4000];
    new Random(seed).NextBytes(strip);
    var file = Rw2(new Header(width, height, 4, 12, "DMC-GH2"), strip);
    _AssertLibRaw(file);
  }

  // ---- RawFormat 5 ------------------------------------------------------------------------------

  [Test]
  [Category("Unit")]
  [TestCase(12, 120, 64)]
  [TestCase(14, 117, 64)]
  [TestCase(12, 23, 7)]
  [TestCase(14, 31, 5)]
  public void V5_DecodesTheEncodedSamples(int bits, int width, int height) {
    var (file, samples) = _V5(width, height, bits);
    var sensor = _Decode(file);
    _AssertSamples(sensor, samples);
    Assert.That(sensor.Codec, Is.EqualTo($"Panasonic v5 {bits}-bit"));
    Assert.That(sensor.BlackLevels, Is.EqualTo(new[] { 128, 129, 129, 130 }), "no 15 added outside RawFormat 4");
  }

  [Test]
  [Category("Conformance")]
  [TestCase(12, 120, 64)]
  [TestCase(14, 117, 64)]
  [TestCase(12, 23, 24)]
  public void V5_MatchesLibRaw(int bits, int width, int height) => _AssertLibRaw(_V5(width, height, bits).File);

  /// <summary>RawFormat 6 and 7 are read sixteen rows at a time, and LibRaw leaves a last part-group of rows zero.</summary>
  private static ushort[] _LastPartGroupZero(ushort[] samples, int width, int height) {
    var expected = (ushort[])samples.Clone();
    Array.Clear(expected, height / 16 * 16 * width, height % 16 * width);
    return expected;
  }

  // ---- RawFormat 6 ------------------------------------------------------------------------------

  [Test]
  [Category("Unit")]
  [TestCase(14, 66, 32)]
  [TestCase(12, 70, 32)]
  [TestCase(14, 22, 34)]
  public void V6_DecodesTheEncodedSamples(int bits, int width, int height) {
    var (file, samples) = _V6(width, height, bits);
    var sensor = _Decode(file);
    _AssertSamples(sensor, _LastPartGroupZero(samples, width, height));
    Assert.That(sensor.Codec, Is.EqualTo($"Panasonic v6 {bits}-bit"));
    Assert.That(sensor.WhiteLevel, Is.EqualTo(bits == 14 ? 16319 : 4079));
  }

  [Test]
  [Category("Conformance")]
  [TestCase(14, 66, 32)]
  [TestCase(12, 70, 32)]
  [TestCase(14, 22, 34)]
  public void V6_MatchesLibRaw(int bits, int width, int height) => _AssertLibRaw(_V6(width, height, bits).File);

  [Test]
  [Category("Conformance")]
  [TestCase(14, 6072 / 24, 32, 5)]
  [TestCase(12, 14 * 9, 32, 6)]
  public void V6_ArbitraryBlocks_MatchLibRaw(int bits, int width, int height, int seed) {
    // Random blocks reach every branch: zero first values, steps past the top, values below 15.
    var strip = new byte[width / (bits == 12 ? 14 : 11) * 16 * height];
    new Random(seed).NextBytes(strip);
    _AssertLibRaw(Rw2(new Header(width, height, 6, bits, "DC-S1"), strip));
  }

  // ---- RawFormat 7 ------------------------------------------------------------------------------

  [Test]
  [Category("Unit")]
  [TestCase(14, 90, 32)]
  [TestCase(12, 90, 32)]
  [TestCase(14, 27, 33)]
  public void V7_DecodesTheEncodedSamples(int bits, int width, int height) {
    var (file, samples) = _V7(width, height, bits);
    var sensor = _Decode(file);
    _AssertSamples(sensor, _LastPartGroupZero(samples, width, height));
    Assert.That(sensor.Codec, Is.EqualTo($"Panasonic v7 {bits}-bit"));
  }

  [Test]
  [Category("Conformance")]
  [TestCase(14, 90, 32)]
  [TestCase(12, 90, 32)]
  [TestCase(14, 27, 33)]
  public void V7_MatchesLibRaw(int bits, int width, int height) => _AssertLibRaw(_V7(width, height, bits).File);

  // ---- RawFormat 8 ------------------------------------------------------------------------------

  [Test]
  [Category("Unit")]
  [TestCase(new[] { 48, 56 }, new[] { 40 })]
  [TestCase(new[] { 30, 34 }, new[] { 12, 20 })]
  [TestCase(new[] { 21, 32 }, new[] { 18 })]
  [TestCase(new[] { 64 }, new[] { 16 })]
  public void V8_DecodesTheEncodedSamples(int[] widths, int[] heights) {
    var (file, samples) = _V8(widths, heights);
    var sensor = _Decode(file);
    _AssertSamples(sensor, samples);
    Assert.That(sensor.Codec, Is.EqualTo("Panasonic v8 16-bit"));
    Assert.That(sensor.BlackLevels, Is.EqualTo(new[] { 2048, 2048, 2048, 2048 }));
    Assert.That(sensor.WhiteLevel, Is.EqualTo(65535));
  }

  [Test]
  [Category("Conformance")]
  [TestCase(new[] { 48, 56 }, new[] { 40 })]
  [TestCase(new[] { 21, 32 }, new[] { 24 })]
  // Strips in more than one row came with LibRaw snapshot 202611; the 0.22 releases answer inconclusive here.
  [TestCase(new[] { 30, 34 }, new[] { 12, 20 })]
  public void V8_MatchesLibRaw(int[] widths, int[] heights) => _AssertLibRaw(_V8(widths, heights).File);

  [Test]
  [Category("Unit")]
  public void V8_StripsThatDoNotTileTheSensor_AreRefused() {
    var samples = Smooth(64, 16, 1000, 2000, 50, 1);
    var header = new Header(64, 16, 8, 16, "DC-GH6");
    var file = Rw2V8(header, samples, [32, 30], [16]);
    Assert.Throws<InvalidDataException>(() => _Decode(file));
  }

  [Test]
  [Category("Unit")]
  public void V8_CutShort_IsRefused() {
    var (file, _) = _V8([48, 56], [40]);
    Assert.Throws<InvalidDataException>(() => _Decode(file[..^200]));
  }

  // ---- old .RAW ---------------------------------------------------------------------------------

  [Test]
  [Category("Unit")]
  public void Unpacked_DecodesTheStoredSamples() {
    var samples = Smooth(60, 24, 0, 4095, 400, 2);
    var sensor = _Decode(Raw(new Header(60, 24, 0, 12, "DMC-FZ30"), EncodeUnpacked(samples)));
    _AssertSamples(sensor, samples);
    Assert.That(sensor.Codec, Is.EqualTo("Panasonic unpacked 12-bit"));
  }

  [Test]
  [Category("Unit")]
  public void Packed_DecodesTheStoredSamples() {
    var samples = Smooth(60, 24, 0, 4095, 400, 3);
    var sensor = _Decode(Raw(new Header(60, 24, 2, 12, "DMC-FZ8"), EncodePacked(samples)));
    _AssertSamples(sensor, samples);
    Assert.That(sensor.Codec, Is.EqualTo("Panasonic packed 12-bit"));
  }

  [Test]
  [Category("Unit")]
  public void OldRawInRawFormat4_DecodesTheEncodedSamples() {
    // The .RAW files that already used the v4 code name the strip with StripOffsets and do not split it.
    var samples = Smooth(56, 28, 200, 3800, 100, 5);
    var header = new Header(56, 28, 3, 12, "DMC-L10");
    var sensor = _Decode(Raw(header, EncodeV4(samples, 56, 28, 0)[..(56 * 28 / 14 * 16)]));
    _AssertSamples(sensor, samples);
    Assert.That(sensor.Codec, Is.EqualTo("Panasonic v4 12-bit"));
  }

  [Test]
  [Category("Conformance")]
  public void Unpacked_MatchesLibRaw()
    => _AssertLibRaw(Raw(new Header(60, 24, 0, 12, "DMC-FZ30"), EncodeUnpacked(Smooth(60, 24, 0, 4095, 400, 2))), ".raw");

  [Test]
  [Category("Conformance")]
  public void Packed_MatchesLibRaw()
    => _AssertLibRaw(Raw(new Header(60, 24, 2, 12, "DMC-FZ8"), EncodePacked(Smooth(60, 24, 0, 4095, 400, 3))), ".raw");

  // ---- header, crop, detection ------------------------------------------------------------------

  [Test]
  [Category("Unit")]
  [TestCase(1, new byte[] { 0, 1, 1, 2 })]
  [TestCase(2, new byte[] { 1, 0, 2, 1 })]
  [TestCase(3, new byte[] { 1, 2, 0, 1 })]
  [TestCase(4, new byte[] { 2, 1, 1, 0 })]
  public void CfaTag_NamesThePhase(int tag, byte[] pattern) {
    var (_, samples) = _V7(18, 4, 14);
    var header = new Header(18, 4, 7, 14, "DC-S1R") { Cfa = tag, Black = [100, 200, 300] };
    var sensor = _Decode(Rw2(header, EncodeV7(samples, 14)));
    Assert.That(sensor.CfaPattern, Is.EqualTo(pattern));
    Assert.That(sensor.BlackLevels, Is.EqualTo(pattern.Select(c => 100 * (c + 1)).ToArray()), "each cell gets its colour's black");
  }

  [Test]
  [Category("Unit")]
  public void CameraCrop_WinsOverTheSensorBorders_AndOddEdgesSurvive() {
    var (_, samples) = _V7(90, 32, 14);
    var header = new Header(90, 32, 7, 14, "DC-S1R") { Borders = (2, 2, 30, 88), Crop = (3, 5, 28, 84) };
    var sensor = _Decode(Rw2(header, EncodeV7(samples, 14)));
    Assert.That(sensor.Crop, Is.EqualTo((5, 3, 79, 25)));
  }

  [Test]
  [Category("Unit")]
  public void ImpossibleCrop_FallsBackToTheBorders() {
    var (_, samples) = _V7(90, 32, 14);
    var header = new Header(90, 32, 7, 14, "DC-S1R") { Borders = (1, 3, 31, 87), Crop = (20, 5, 10, 84) };
    var sensor = _Decode(Rw2(header, EncodeV7(samples, 14)));
    Assert.That(sensor.Crop, Is.EqualTo((3, 1, 84, 30)));
  }

  [Test]
  [Category("Unit")]
  public void ReadImageInfo_AgreesWithTheFullDecode() {
    foreach (var file in new[] { _V4().File, _V6(66, 32, 14).File, _V8([30, 34], [12, 20]).File }) {
      var info = CameraRawFile.ReadImageInfo(file);
      var decoded = CameraRawReader.FromBytes(file);
      Assert.That(info, Is.Not.Null);
      Assert.That((info!.Value.Width, info.Value.Height), Is.EqualTo((decoded.Width, decoded.Height)));
      Assert.That(decoded.Manufacturer, Is.EqualTo(CameraRawManufacturer.Panasonic));
      Assert.That(decoded.Sensor, Is.Not.Null);
    }
  }

  [Test]
  [Category("Unit")]
  public void ReadImageInfo_NeedsOnlyTheHeaders() {
    var (file, _) = _V6(66, 32, 14);
    var cut = file[..(int)DataOffset(file)];
    Assert.That(CameraRawFile.ReadImageInfo(cut), Is.Not.Null);
    Assert.Throws<InvalidDataException>(() => _Decode(cut));
  }

  [Test]
  [Category("Unit")]
  public void DetectFromBytes_KnowsAnRw2() {
    Assert.That(FormatRegistry.DetectFromBytes(_V4().File), Is.EqualTo(ImageFormat.CameraRaw));
    Assert.That(FormatRegistry.DetectFromBytes(Raw(new Header(60, 24, 2, 12, "DMC-FZ8"), EncodePacked(Smooth(60, 24, 0, 4095, 400, 3)))), Is.EqualTo(ImageFormat.CameraRaw));
  }

  [Test]
  [Category("Unit")]
  public void FromBytes_DevelopsTheSensor() {
    var picture = CameraRawReader.FromBytes(_V6(66, 32, 14).File);
    Assert.That(picture.Sensor!.Codec, Is.EqualTo("Panasonic v6 14-bit"));
    Assert.That(picture.PixelData.Length, Is.EqualTo(picture.Width * picture.Height * 3));
  }

  // ---- refusals ---------------------------------------------------------------------------------

  private static byte[] _Foreign(ImageFormat format) {
    var image = new RawImage {
      Width = 16,
      Height = 12,
      Format = PixelFormat.Rgb24,
      PixelData = Enumerable.Range(0, 16 * 12 * 3).Select(static i => (byte)(i * 7)).ToArray(),
    };
    return FormatRegistry.Write(image, format) ?? throw new InvalidOperationException($"No {format} writer.");
  }

  [Test]
  [Category("Unit")]
  [TestCase(ImageFormat.Jpeg, ".rw2")]
  [TestCase(ImageFormat.Png, ".rw2")]
  [TestCase(ImageFormat.Bmp, ".rw2")]
  [TestCase(ImageFormat.Jpeg, ".rwl")]
  [TestCase(ImageFormat.Png, ".rwl")]
  [TestCase(ImageFormat.Bmp, ".rwl")]
  public void AForeignFileNamedRw2_IsRefusedByTheRawReader(ImageFormat format, string extension) {
    var bytes = _Foreign(format);
    var path = new FileInfo(Path.Combine(Path.GetTempPath(), "panasonic-refusal-" + Guid.NewGuid().ToString("N") + extension));
    File.WriteAllBytes(path.FullName, bytes);
    try {
      Assert.That(Rw2SensorDecoder.Claims(bytes), Is.False);
      Assert.That(CameraRawFile.ReadImageInfo(bytes), Is.Null);
      Assert.Throws<NotSupportedException>(() => CameraRawReader.ReadSensor(bytes));
      var entry = FormatRegistry.GetEntry(ImageFormat.CameraRaw)!;
      Assert.That(entry.LoadRawImage(path), Is.Null);
      if (entry.LoadRawImageOrThrow is { } loudly)
        Assert.Catch(() => loudly(path));
      // Read by name and bytes together still finds the real format, never a raw.
      Assert.That(FormatRegistry.DetectFromFile(path), Is.EqualTo(format));
    } finally {
      path.Delete();
    }
  }

  [Test]
  [Category("Unit")]
  public void TruncatedStrips_AreRefused() {
    // Half the strip: the RawFormat 4 and 5 strips are padded to whole 0x4000-byte sections.
    foreach (var file in new[] { _V4().File, _V5(120, 64, 12).File, _V6(66, 32, 14).File, _V7(90, 32, 14).File }) {
      var offset = (int)DataOffset(file);
      var cut = file[..(offset + (file.Length - offset) / 2)];
      Assert.Throws<InvalidDataException>(() => _Decode(cut));
    }

    var raw = Raw(new Header(60, 24, 2, 12, "DMC-FZ8"), EncodePacked(Smooth(60, 24, 0, 4095, 400, 3)));
    Assert.Throws<InvalidDataException>(() => _Decode(raw[..^40]));
  }

  [Test]
  [Category("Unit")]
  public void TruncatedHeader_IsRefused() {
    var (file, _) = _V4();
    Assert.Throws<InvalidDataException>(() => _Decode(file[..40]));
    Assert.That(CameraRawFile.ReadImageInfo(file[..40]), Is.Null);
  }

  [Test]
  [Category("Unit")]
  public void DirectoryPastTheEnd_IsRefused() {
    var (file, _) = _V4();
    BitConverter.GetBytes(file.Length + 100).CopyTo(file, 4);
    Assert.Throws<InvalidDataException>(() => _Decode(file));
  }

  [Test]
  [Category("Unit")]
  public void OversizedSensor_IsRefusedBeforeAllocating() {
    var file = Rw2(new Header(65535, 65535, 7, 14, "DC-S1R"), new byte[64]);
    Assert.Throws<InvalidDataException>(() => _Decode(file));
    Assert.That(CameraRawFile.ReadImageInfo(file), Is.Null);
  }

  [Test]
  [Category("Unit")]
  public void ALargeSensorWithATinyStrip_IsRefusedAsTruncated() {
    var file = Rw2(new Header(9000, 6000, 6, 14, "DC-S1"), new byte[1024]);
    Assert.Throws<InvalidDataException>(() => _Decode(file));
  }

  [Test]
  [Category("Unit")]
  public void UnknownRawFormat_IsRefusedByName() {
    var file = Rw2(new Header(90, 32, 9, 14, "DC-S1R"), new byte[90 / 9 * 16 * 32]);
    var error = Assert.Throws<NotSupportedException>(() => _Decode(file));
    Assert.That(error!.Message, Does.Contain("RawFormat 9"));
    Assert.That(CameraRawFile.ReadImageInfo(file), Is.Not.Null, "the header alone still says how large it is");
  }

  [Test]
  [Category("Unit")]
  public void V6_RowNotWholeBlocks_IsRefused() {
    var file = Rw2(new Header(67, 16, 6, 14, "DC-S1"), new byte[6 * 16 * 16]);
    Assert.Throws<InvalidDataException>(() => _Decode(file));
  }

  [Test]
  [Category("Unit")]
  public void V5_UnsupportedDepth_IsRefused() {
    var file = Rw2(new Header(90, 16, 5, 16, "DC-GH5S"), new byte[10 * 16 * 16]);
    Assert.Throws<InvalidDataException>(() => _Decode(file));
  }

  // ---- real files -------------------------------------------------------------------------------

  [Test]
  [Explicit("Needs a corpus of real camera files in CAMERA_RAW_CORPUS and LibRaw's unprocessed_raw.")]
  [Category("Regression")]
  public void Corpus_MatchesLibRaw() {
    var files = LibRawOracle.CorpusFiles(".rw2", ".rwl", ".raw").Where(static f => Rw2SensorDecoder.Claims(File.ReadAllBytes(f))).ToArray();
    if (files.Length == 0)
      Assert.Ignore($"No Panasonic files in {LibRawOracle.CorpusVariable}.");

    var failures = new System.Collections.Generic.List<string>();
    foreach (var path in files) {
      var theirs = LibRawOracle.UnprocessedFile(path);
      if (theirs == null) {
        TestContext.Out.WriteLine($"{Path.GetFileName(path)}: LibRaw does not decode it");
        continue;
      }

      var ours = CameraRawReader.ReadSensor(File.ReadAllBytes(path));
      var difference = LibRawOracle.FirstDifference(ours, theirs.Value);
      TestContext.Out.WriteLine($"{Path.GetFileName(path)}: {ours.Codec} {ours.Width}x{ours.Height} {difference ?? "identical"}");
      if (difference != null)
        failures.Add($"{Path.GetFileName(path)}: {difference}");
    }

    Assert.That(failures, Is.Empty);
  }
}
