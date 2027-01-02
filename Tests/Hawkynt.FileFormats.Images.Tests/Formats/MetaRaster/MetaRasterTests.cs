using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using FileFormat.Codecs.Lerc;
using FileFormat.Codecs.Qb3;
using FileFormat.Core;

namespace FileFormat.MetaRaster.Tests;

[TestFixture]
[Category("Unit")]
public sealed class MetaRasterTests {

  private static string _Fixture(string name) => Path.Combine(AppContext.BaseDirectory, "MetaRasterFixtures", name);

  private static MetaRasterFile _Open(string name) => MetaRasterReader.FromFile(new(_Fixture(name)));

  private static MetaRasterFile _Again(MetaRasterFile file) => MetaRasterReader.FromSpan(MetaRasterWriter.ToBytes(file));

  /// <summary>Samples that change from pixel to pixel and band to band, with a corner of zeros.</summary>
  private static byte[] _Samples(int width, int height, int bands, MetaRasterSampleType type, int slices = 1) {
    var size = MetaRasterSamples.SizeOf(type);
    var result = new byte[width * height * bands * size * slices];
    for (var i = 0; i < result.Length / size; ++i) {
      var (pixel, band) = Math.DivRem(i, bands);
      var (y, x) = Math.DivRem(pixel, width);
      var value = x < 9 && y < 9 ? 0 : (x * 2 + y * 3 + band * 11) % 120 + (MetaRasterSamples.IsFraction(type) ? 0.5 : 0);
      MetaRasterSamples.Store(result.AsSpan(i * size), type, type is MetaRasterSampleType.Int16 or MetaRasterSampleType.Int32 && value != 0 ? value - 60 : value);
    }

    return result;
  }

  private static RawImage _Picture(int width, int height, PixelFormat format, int bytesPerPixel, Func<int, byte> sample)
    => new() { Width = width, Height = height, Format = format, PixelData = Enumerable.Range(0, width * height * bytesPerPixel).Select(sample).ToArray() };

  // ------------------------------------------------------------------------------------------
  // Against GDAL and the other libraries
  // ------------------------------------------------------------------------------------------

  /// <summary>The rasters whose written form is kept as a fixture for GDAL to have read.</summary>
  private static IEnumerable<(string Name, MetaRasterFile File)> _Written() {
    static MetaRasterFile Make(int bands, MetaRasterSampleType type, MetaRasterSettings settings, int width = 70, int height = 50)
      => MetaRasterFile.Create(width, height, bands, type, _Samples(width, height, bands, type, settings.Slices), settings with { PageWidth = 32, PageHeight = 32 });

    yield return ("written-png", Make(3, MetaRasterSampleType.UInt16, new() { HasOverviews = true, BoundingBox = [-10, 40.5, 25, 65.5], Projection = "LOCAL_CS[\"net\"]" }));
    yield return ("written-ppng", MetaRasterFile.FromRawImage(_Indexed()));
    yield return ("written-jpeg", Make(3, MetaRasterSampleType.Byte, new() { Compression = MetaRasterCompression.Jpeg, Quality = 90 }));
    yield return ("written-jpng", MetaRasterFile.Create(40, 20, 4, MetaRasterSampleType.Byte, [.. _Samples(40, 20, 4, MetaRasterSampleType.Byte).Select(static (v, i) => i % 4 == 3 && i % 160 < 130 ? (byte)255 : v)], new() { Compression = MetaRasterCompression.Jpng, PageWidth = 32, PageHeight = 32 }));
    yield return ("written-none", Make(2, MetaRasterSampleType.Int16, new() { Compression = MetaRasterCompression.None, IsBigEndian = true, NoData = -60 }));
    yield return ("written-deflate", Make(5, MetaRasterSampleType.Float64, new() { IsSeparate = true, NoData = double.NaN }));
    yield return ("written-tif", Make(3, MetaRasterSampleType.Int32, new() { Compression = MetaRasterCompression.Tif }));
    yield return ("written-lerc", Make(2, MetaRasterSampleType.Float32, new() { Compression = MetaRasterCompression.Lerc, NoData = 0 }));
    yield return ("written-zstd", Make(3, MetaRasterSampleType.UInt16, new() { Compression = MetaRasterCompression.Zstd, Slices = 2, HasOverviews = true }));
  }

  private static RawImage _Indexed() => new() {
    Width = 20, Height = 12, Format = PixelFormat.Indexed8, PixelData = [.. Enumerable.Range(0, 240).Select(static i => (byte)(i % 5))],
    Palette = [255, 0, 0, 0, 255, 0, 0, 0, 255, 10, 20, 30, 1, 2, 3], PaletteCount = 5, AlphaTable = [255, 255, 128, 0, 255],
  };

  private static IEnumerable<string[]> _Expected() => File.ReadLines(_Fixture("expected.tsv")).Select(static l => l.Split('\t'));

  private static IEnumerable<TestCaseData> Rasters() => _Expected().Select(static e => new TestCaseData((object)e).SetName($"{{m}}({string.Join(' ', e[..3])})"));

  [TestCaseSource(nameof(Rasters))]
  public void EverySample_AgreesWithGdal(string[] expected) {
    var file = _Open(expected[0]);
    var (level, slice, bands) = (int.Parse(expected[1]), int.Parse(expected[2]), int.Parse(expected[5]));
    Assert.That(file.SizeOf(level), Is.EqualTo((int.Parse(expected[3]), int.Parse(expected[4]))));
    Assert.That(file.Header.Bands, Is.EqualTo(bands));
    Assert.That(file.Header.SampleType.ToString().Replace("Byte", "uint8"), Is.EqualTo(expected[6]).IgnoreCase);

    var samples = file.ReadSamples(level, slice);
    if (expected.Length == 8) {
      Assert.That(Convert.ToHexString(SHA256.HashData(samples)), Is.EqualTo(expected[7]).IgnoreCase);
      return;
    }

    // Two JPEG decoders may differ by a step, but not in which pixels are empty.
    var means = expected[7].Split(' ').Select(static m => double.Parse(m, CultureInfo.InvariantCulture)).ToArray();
    var (type, size) = (file.Header.SampleType, file.Header.SampleSize);
    var values = samples.Chunk(size).Select(v => MetaRasterSamples.Load(v, type)).ToArray();
    for (var band = 0; band < bands; ++band)
      Assert.That(values.Where((_, i) => i % bands == band).Average(), Is.EqualTo(means[band]).Within(0.1), $"band {band}");

    // That tile of 12 bits was not made by GDAL and has no list of them.
    if (expected[0] != "made-jpeg12.mrf")
      Assert.That(values.Chunk(bands).Count(static p => p.All(static v => v == 0)), Is.EqualTo(int.Parse(expected[8])));
  }

  [Test]
  public void TheWriter_StillWritesWhatGdalRead() {
    // Set to the fixture folder after a change to the writer; then run capture_meta_raster_oracle.py over it again.
    if (Environment.GetEnvironmentVariable("UPDATE_META_RASTER_FIXTURES") is { Length: > 0 } folder)
      foreach (var (name, file) in _Written())
        File.WriteAllBytes(Path.Combine(folder, name + ".mrf.tar"), MetaRasterWriter.ToBytes(file));

    Assert.That(_Expected().Select(static e => e[0]).Where(static n => n.StartsWith("written-")).Distinct(), Is.EquivalentTo(_Written().Select(static w => w.Name + ".mrf.tar")));
    foreach (var (name, file) in _Written())
      Assert.That(_Again(file).ReadSamples(), Is.EqualTo(_Open(name + ".mrf.tar").ReadSamples()), name);
  }

  [Test]
  public void TwelveBitJpeg_AgreesWithItsLibrary() {
    var samples = _Open("made-jpeg12.mrf").ReadSamples();
    var expected = File.ReadAllBytes(_Fixture("made-jpeg12.expected"));
    Assert.That(samples, Has.Length.EqualTo(expected.Length));
    for (var i = 0; i < expected.Length; i += 2)
      Assert.That(BinaryPrimitives.ReadUInt16LittleEndian(samples.AsSpan(i)), Is.EqualTo(BinaryPrimitives.ReadUInt16LittleEndian(expected.AsSpan(i))).Within(2));
  }

  private static IEnumerable<TestCaseData> Streams() => File.ReadLines(_Fixture("qb3/expected.tsv")).Select(static l => l.Split('\t')).Select(static e => new TestCaseData(e[0], e[1]).SetName($"{{m}}({e[0]})"));

  [TestCaseSource(nameof(Streams))]
  public void Qb3_AgreesWithItsLibrary(string name, string expected) {
    var size = Path.GetFileNameWithoutExtension(name).Split('-')[2..].Select(int.Parse).ToArray();
    var data = File.ReadAllBytes(_Fixture("qb3/" + name));
    Assert.That(Convert.ToHexString(SHA256.HashData(Qb3Decoder.Decode(data, size[0], size[1], size[2], size[3]))), Is.EqualTo(expected).IgnoreCase);
    Assert.That(() => Qb3Decoder.Decode(data, size[0] + 1, size[1], size[2], size[3]), Throws.TypeOf<InvalidDataException>());
    for (var length = 0; length < 14; ++length)
      Assert.That(() => Qb3Decoder.Decode(data.AsSpan(0, length), size[0], size[1], size[2], size[3]), Throws.TypeOf<InvalidDataException>());
  }

  [Test]
  public void Qb3Tiles_AreRead() {
    var name = Directory.GetFiles(_Fixture("qb3"), "type2-*.qb3").First();
    var size = Path.GetFileNameWithoutExtension(name).Split('-')[2..].Select(int.Parse).ToArray();
    var tile = File.ReadAllBytes(name);
    var file = _Made($"<Size x=\"{size[0]}\" y=\"{size[1]}\" c=\"{size[2]}\"/><Compression>QB3</Compression><DataType>UInt16</DataType>", tile);
    Assert.That(file.ReadSamples(), Is.EqualTo(Qb3Decoder.Decode(tile, size[0], size[1], size[2], size[3])));
    Assert.That(_Again(file).ReadSamples(), Is.EqualTo(file.ReadSamples()), "copied as it is");
    Assert.That(() => MetaRasterFile.Create(4, 4, 1, MetaRasterSampleType.Byte, new byte[16], new() { Compression = MetaRasterCompression.Qb3 }), Throws.ArgumentException);
  }

  // ------------------------------------------------------------------------------------------
  // Writing and reading again
  // ------------------------------------------------------------------------------------------

  [Test]
  public void EveryPacking_KeepsEverySample(
    [Values(MetaRasterCompression.Png, MetaRasterCompression.None, MetaRasterCompression.Deflate, MetaRasterCompression.Tif, MetaRasterCompression.Lerc, MetaRasterCompression.Zstd)] MetaRasterCompression compression,
    [Values] MetaRasterSampleType type, [Values] bool isSeparate) {
    var samples = _Samples(45, 33, 3, type, 2);
    MetaRasterFile Make() => MetaRasterFile.Create(45, 33, 3, type, samples, new() { Compression = compression, PageWidth = 20, PageHeight = 16, IsSeparate = isSeparate, Slices = 2, HasOverviews = true });
    var cannot = compression == MetaRasterCompression.Png ? type is not (MetaRasterSampleType.Byte or MetaRasterSampleType.UInt16 or MetaRasterSampleType.Int16)
      : compression == MetaRasterCompression.Lerc && type is MetaRasterSampleType.Int8 or MetaRasterSampleType.Int64 or MetaRasterSampleType.UInt64;
    if (cannot && compression is MetaRasterCompression.Png or MetaRasterCompression.Lerc) {
      Assert.That(Make, Throws.ArgumentException);
      return;
    }

    var file = _Again(Make());
    Assert.That(file.Levels, Is.EqualTo(3));
    Assert.That((byte[])[.. file.ReadSamples(0, 0), .. file.ReadSamples(0, 1)], Is.EqualTo(samples));

    // The overview has the upper left of every four pixels.
    var (size, half) = (MetaRasterSamples.SizeOf(type), file.ReadSamples(1, 1));
    Assert.That(file.SizeOf(1), Is.EqualTo((23, 17)));
    Assert.That(half.AsSpan((5 * 23 + 7) * 3 * size, 3 * size).ToArray(), Is.EqualTo(samples.AsSpan(((33 + 10) * 45 + 14) * 3 * size, 3 * size).ToArray()));

    // One band by itself is the same as in all of them.
    var second = file.ReadSamples(0, 0, 1, 1);
    Assert.That(second, Is.EqualTo(samples.Take(45 * 33 * 3 * size).Chunk(size).Where(static (_, i) => i % 3 == 1).SelectMany(static v => v)));
  }

  [Test]
  public void HeaderIndexAndTiles_LieBesideEachOther() {
    var folder = Directory.CreateTempSubdirectory("mrf");
    try {
      var picture = _Picture(600, 20, PixelFormat.Rgb24, 3, static i => (byte)(i / 7));
      var target = new FileInfo(Path.Combine(folder.FullName, "net.mrf"));
      FormatIO.WriteToFile<MetaRasterFile>(picture, target);
      Assert.That(folder.GetFiles().Select(static f => f.Name), Is.EquivalentTo(new[] { "net.mrf", "net.idx", "net.ppg" }));
      Assert.That(FormatIO.Decode<MetaRasterFile>(target).PixelData, Is.EqualTo(picture.PixelData));
      Assert.That(new FileInfo(Path.Combine(folder.FullName, "net.idx")).Length, Is.EqualTo(2 * 16));

      // A header may call its files something else, and give a path that was true elsewhere.
      File.Move(Path.Combine(folder.FullName, "net.ppg"), Path.Combine(folder.FullName, "tiles.bin"));
      Assert.That(() => MetaRasterReader.FromFile(target), Throws.TypeOf<FileNotFoundException>());
      var text = File.ReadAllText(target.FullName);
      foreach (var name in new[] { "tiles.bin", "./tiles.bin", "/no/such/folder/tiles.bin", @"C:\data\tiles.bin" }) {
        File.WriteAllText(target.FullName, text.Replace("<DataType>", $"<DataFile>{name}</DataFile><DataType>"));
        Assert.That(FormatIO.Decode<MetaRasterFile>(target).PixelData, Is.EqualTo(picture.PixelData), name);
      }

      // A path that leads away from the header is not followed, so that opening a raster reaches no other machine.
      var elsewhere = Directory.CreateDirectory(Path.Combine(folder.FullName, "elsewhere"));
      var moved = Path.Combine(elsewhere.FullName, "moved.bin");
      File.Move(Path.Combine(folder.FullName, "tiles.bin"), moved);
      File.WriteAllText(target.FullName, text.Replace("<DataType>", $"<DataFile>{moved}</DataFile><DataType>"));
      Assert.That(() => MetaRasterReader.FromFile(target), Throws.TypeOf<FileNotFoundException>());
      File.WriteAllText(target.FullName, text.Replace("<DataType>", "<DataFile>elsewhere/moved.bin</DataFile><DataType>"));
      Assert.That(FormatIO.Decode<MetaRasterFile>(target).PixelData, Is.EqualTo(picture.PixelData));

      // By the name of an archive all three go into one file.
      var archive = new FileInfo(Path.Combine(folder.FullName, "net.mrf.tar"));
      FormatIO.WriteToFile<MetaRasterFile>(picture, archive);
      Assert.That(folder.GetFiles(), Has.Length.EqualTo(3));
      Assert.That(FormatIO.Decode<MetaRasterFile>(archive).PixelData, Is.EqualTo(picture.PixelData));
    } finally {
      folder.Delete(true);
    }
  }

  [Test]
  public void EmptyTiles_TakeNoRoomAndAreNoData() {
    var samples = new byte[64 * 64 * 2];
    for (var i = 0; i < 64 * 64; ++i)
      BinaryPrimitives.WriteInt16LittleEndian(samples.AsSpan(i * 2), (short)(i < 64 * 32 ? -9999 : i));

    var file = _Again(MetaRasterFile.Create(64, 64, 1, MetaRasterSampleType.Int16, samples, new() { PageWidth = 32, PageHeight = 32, NoData = -9999 }));
    var (_, index, _) = file.Pack();
    Assert.That(index.AsSpan(0, 32).ToArray(), Is.All.Zero);
    Assert.That(file.ReadSamples(), Is.EqualTo(samples));
    var picture = MetaRasterFile.ToRawImage(file);
    Assert.That(picture.Format, Is.EqualTo(PixelFormat.GrayAlpha32));
    Assert.That(picture.PixelData.Take(64 * 32 * 4), Is.All.Zero);
    Assert.That(picture.PixelData[(64 * 32 * 4)..][..4], Is.EqualTo(new byte[] { 2048 >> 8, 0, 255, 255 }));
  }

  [Test]
  public void JpegTiles_KeepWhichPixelsAreZero([Values(1, 3)] int bands, [Values(8, 61, 300)] int width) {
    var samples = _Samples(width, 40, bands, MetaRasterSampleType.Byte);
    for (var i = 0; i < samples.Length / bands; i += 7)
      samples.AsSpan(i * bands, bands).Clear();

    var read = _Again(MetaRasterFile.Create(width, 40, bands, MetaRasterSampleType.Byte, samples, new() { Compression = MetaRasterCompression.Jpeg, Quality = 95 })).ReadSamples();
    Assert.That(read.Chunk(bands).Select(static p => p.All(static v => v == 0)), Is.EqualTo(samples.Chunk(bands).Select(static p => p.All(static v => v == 0))));
  }

  [Test]
  public void TheMask_HoldsRunsOfEveryLength() {
    // One row of units for runs up to 250,000 bytes, which takes both ways to state a long one.
    const int width = 4096;
    const int height = 600;
    var samples = new byte[width * height];
    samples.AsSpan().Fill(9);
    foreach (var (start, length) in new[] { (0, 5), (1000, 2300), (5000, 40000), (90000, 999999), (2000000, 77) })
      samples.AsSpan(start, length).Clear();

    var segment = MetaRasterZeroMask.Make(samples, width, height, 1);
    var read = new byte[samples.Length];
    read.AsSpan().Fill(9);
    MetaRasterZeroMask.Apply<byte>(read, segment.AsSpan(MetaRasterZeroMask.Key.Length), width, height, 1);
    Assert.That(read.AsSpan().SequenceEqual(samples));
    Assert.That(segment, Has.Length.LessThan(10000), "of 307,200 bytes of mask");

    Assert.That(MetaRasterZeroMask.Make([1, 2, 3], 3, 1, 1), Has.Length.EqualTo(MetaRasterZeroMask.Key.Length));
    byte[] full = [0, 5];
    MetaRasterZeroMask.Apply<byte>(full, [], 2, 1, 1);
    Assert.That(full, Is.EqualTo(new byte[] { 1, 5 }));
    Assert.That(() => MetaRasterZeroMask.Apply<byte>(new byte[64], [7, 7, 200, 1], 8, 8, 1), Throws.TypeOf<InvalidDataException>());
    Assert.That(() => MetaRasterZeroMask.Apply<byte>(new byte[64], [7, 1], 8, 8, 1), Throws.TypeOf<InvalidDataException>());
  }

  // ------------------------------------------------------------------------------------------
  // Pictures
  // ------------------------------------------------------------------------------------------

  private static IEnumerable<TestCaseData> Pictures() {
    static byte Any(int i) => (byte)(i * 37 + i / 11);
    yield return new(_Picture(30, 20, PixelFormat.Gray8, 1, Any));
    yield return new(_Picture(30, 20, PixelFormat.Gray16, 2, Any));
    yield return new(_Picture(30, 20, PixelFormat.GrayAlpha16, 2, Any));
    yield return new(_Picture(30, 20, PixelFormat.GrayAlpha32, 4, Any));
    yield return new(_Picture(30, 20, PixelFormat.Rgb24, 3, Any));
    yield return new(_Picture(30, 20, PixelFormat.Rgb48, 6, Any));
    yield return new(_Picture(30, 20, PixelFormat.Rgba32, 4, Any));
    yield return new(_Picture(30, 20, PixelFormat.Rgba64, 8, Any));
    yield return new(_Picture(1, 1, PixelFormat.Gray8, 1, Any));
    yield return new(_Indexed());
  }

  [TestCaseSource(nameof(Pictures))]
  public void Pictures_ComeBackAsTheyWere(RawImage picture) {
    var again = MetaRasterFile.ToRawImage(_Again(MetaRasterFile.FromRawImage(picture)));
    Assert.That(again.Format, Is.EqualTo(picture.Format));
    Assert.That(again.PixelData, Is.EqualTo(picture.PixelData));
    Assert.That(again.Palette, Is.EqualTo(picture.Palette));
    Assert.That(again.AlphaTable, Is.EqualTo(picture.AlphaTable));
  }

  [Test]
  public void Measurements_AreSpreadAndComeBack() {
    double[] values = [-12.5, 0, 800.25, double.NaN, 3, 4];
    var samples = new byte[24];
    for (var i = 0; i < 6; ++i)
      MetaRasterSamples.Store(samples.AsSpan(i * 4), MetaRasterSampleType.Float32, values[i]);

    var file = MetaRasterFile.Create(3, 2, 1, MetaRasterSampleType.Float32, samples, new() { BoundingBox = [1, 2, 4, 4], Projection = "LOCAL_CS[\"net\"]" });
    var picture = MetaRasterFile.ToRawImage(file);
    Assert.That(picture.Format, Is.EqualTo(PixelFormat.GrayAlpha32));
    Assert.That(Enumerable.Range(0, 6).Select(i => BinaryPrimitives.ReadUInt16BigEndian(picture.PixelData.AsSpan(i * 4))), Is.EqualTo(new[] { 0, 1008, 65535, 0, 1250, 1330 }));
    Assert.That(Enumerable.Range(0, 6).Select(i => picture.PixelData[i * 4 + 3]), Is.EqualTo(new byte[] { 255, 255, 255, 0, 255, 255 }));

    var again = _Again(MetaRasterFile.FromRawImage(picture));
    Assert.That(again.Header.SampleType, Is.EqualTo(MetaRasterSampleType.Float32));
    Assert.That(again.Header.BoundingBox, Is.EqualTo(new[] { 1d, 2, 4, 4 }));
    Assert.That(again.Header.Projection, Is.EqualTo("LOCAL_CS[\"net\"]"));
    var read = Enumerable.Range(0, 6).Select(i => MetaRasterSamples.Load(again.ReadSamples().AsSpan(i * 4), MetaRasterSampleType.Float32)).ToArray();
    for (var i = 0; i < 6; ++i)
      Assert.That(i == 3 ? again.Header.NoDataOf(0) : read[i], Is.EqualTo(i == 3 ? read[i] : values[i]).Within(0.01));

    Assert.That(MetaRasterFile.ToRawImage(again).PixelData, Is.EqualTo(picture.PixelData));
  }

  [TestCase(1, false, 1)]
  [TestCase(2, false, 1)]
  [TestCase(2, true, 2)]
  [TestCase(3, false, 1)]
  [TestCase(4, false, 1)]
  [TestCase(4, true, 5)]
  [TestCase(6, false, 7)]
  public void Bands_MakePictures(int bands, bool isMultispectral, int expected) {
    var samples = _Samples(20, 10, bands, MetaRasterSampleType.Byte, 2);
    var file = MetaRasterFile.Create(20, 10, bands, MetaRasterSampleType.Byte, samples, new() { IsMultispectral = isMultispectral, Slices = 2, HasOverviews = true, PageWidth = 10 });
    Assert.That(MetaRasterFile.ImageCount(file), Is.EqualTo(expected * 2 * 2));

    // The first of the second slice, and the last one of all.
    var second = MetaRasterFile.ToRawImage(file, expected);
    Assert.That(second.Width, Is.EqualTo(20));
    Assert.That(second.PixelData[0], Is.EqualTo(samples[samples.Length / 2]));
    Assert.That(MetaRasterFile.ToRawImage(file, expected * 4 - 1).Width, Is.EqualTo(10));
    Assert.That(() => MetaRasterFile.ToRawImage(file, expected * 4), Throws.TypeOf<ArgumentOutOfRangeException>());
  }

  [Test]
  public void ARealPalette_IsShown() {
    var picture = MetaRasterFile.ToRawImage(_Open("onearth-paletted.mrf"));
    Assert.That((picture.Width, picture.Height, picture.Format, picture.PaletteCount), Is.EqualTo((2048, 512, PixelFormat.Indexed8, 256)));
    Assert.That(picture.Palette![..6], Is.EqualTo(new byte[] { 255, 255, 255, 0, 0, 255 }));
    Assert.That(picture.AlphaTable![255], Is.Zero, "no data");
  }

  // ------------------------------------------------------------------------------------------
  // Headers
  // ------------------------------------------------------------------------------------------

  private static MetaRasterHeader _Header(string raster, string rest = "") => MetaRasterHeader.Parse($"<MRF_META><Raster>{raster}</Raster>{rest}</MRF_META>");

  /// <summary>A raster of one tile, or of several whose places are given.</summary>
  private static MetaRasterFile _Made(string raster, byte[] data, string rest = "", params long[] index) {
    var header = _Header(raster, rest);
    var bytes = new byte[Math.Max(16, index.Length * 8)];
    for (var i = 0; i < index.Length; ++i)
      BinaryPrimitives.WriteInt64BigEndian(bytes.AsSpan(i * 8), index[i]);
    if (index.Length == 0)
      BinaryPrimitives.WriteInt64BigEndian(bytes.AsSpan(8), data.Length);

    return new(header, new(data, bytes));
  }

  [Test]
  public void WhatAHeaderLeavesOut_HasUsualValues() {
    var header = _Header("<Size x=\"700\" y=\"300\" c=\"3\"/>");
    Assert.That((header.PageWidth, header.PageHeight, header.PageBands, header.Slices), Is.EqualTo((512, 300, 3, 1)));
    Assert.That((header.Compression, header.SampleType, header.IsBigEndian, header.Quality), Is.EqualTo((MetaRasterCompression.Png, MetaRasterSampleType.Byte, false, 85)));
    Assert.That((header.NoData.Count, header.Palette, header.OverviewScale, header.BoundingBox), Is.EqualTo((0, (byte[]?)null, 0, (IReadOnlyList<double>?)null)));
  }

  [Test]
  public void WhatAHeaderSays_IsTaken() {
    var header = _Header(
      "<size X=\"10\" Y=\"20\" z=\"4\" c=\"2\"/><PageSize x=\"5\" y=\"6\" c=\"1\"/><Compression>none</Compression><DataType>Int16</DataType><NetByteOrder>yes</NetByteOrder>"
      + "<DataValues NoData=\"-1 nan \" min=\"0\"/><DataFile offset=\"77\"> other.til </DataFile><IndexFile>i.x</IndexFile><Quality>12</Quality>",
      "<Rsets model=\"uniform\" scale=\"3\"/><GeoTags><BoundingBox minx=\"1\" miny=\" 2\" maxx=\"3e1\" maxy=\"4\"/><Projection>P &amp; Q</Projection></GeoTags>"
      + "<Options>ZSTD:off  DEFLATE=ON\tA:b=c</Options><CachedSource><Source>far.mrf</Source></CachedSource>");
    Assert.That((header.Width, header.Height, header.Slices, header.Bands, header.PageWidth, header.PageHeight, header.IsSeparate), Is.EqualTo((10, 20, 4, 2, 5, 6, true)));
    Assert.That((header.Compression, header.SampleType, header.IsBigEndian, header.Quality), Is.EqualTo((MetaRasterCompression.None, MetaRasterSampleType.Int16, true, 12)));
    Assert.That(header.NoData, Is.EqualTo(new[] { -1, double.NaN }));
    Assert.That((header.DataFile, header.DataOffset, header.IndexFile, header.CachedSource, header.Projection), Is.EqualTo(("other.til", 77L, "i.x", "far.mrf", "P & Q")));
    Assert.That((header.OverviewScale, header.IsDeflated, header.IsZstd, header.Options["a"]), Is.EqualTo((3, true, false, "b=c")));
    Assert.That(header.BoundingBox, Is.EqualTo(new[] { 1d, 2, 30, 4 }));

    var again = MetaRasterHeader.Parse(header.ToString());
    Assert.That(again.ToString(), Is.EqualTo(header.ToString()));
  }

  [Test]
  public void Palettes_FillWhatTheyLeaveOut() {
    var palette = _Header("<Size x=\"1\" y=\"1\"/><Palette Size=\"8\"><Entry idx=\"1\" c1=\"10\" c2=\"0\" c3=\"100\"/><Entry c1=\"20\"/><Entry idx=\"6\" c1=\"60\" c4=\"55\"/></Palette>").Palette!;
    Assert.That(palette.Chunk(4).Select(static c => string.Join(',', c)), Is.EqualTo(new[] { "0,0,0,255", "10,0,100,255", "20,0,0,255", "30,0,0,205", "40,0,0,155", "50,0,0,105", "60,0,0,55", "0,0,0,255" }));
  }

  [TestCase("")]
  [TestCase("<Size x=\"0\" y=\"1\"/>")]
  [TestCase("<Size x=\"1\"/>")]
  [TestCase("<Size x=\"1\" y=\"1\" c=\"4\"/><PageSize x=\"1\" y=\"1\" c=\"2\"/>")]
  [TestCase("<Size x=\"1\" y=\"1\"/><Compression>LZW</Compression>")]
  [TestCase("<Size x=\"1\" y=\"1\"/><DataType>CFloat32</DataType>")]
  [TestCase("<Size x=\"99999\" y=\"99999\"/><PageSize x=\"99999\" y=\"99999\"/>")]
  [TestCase("<Size x=\"1\" y=\"1\"/><Palette Size=\"300\"/>")]
  [TestCase("<Size x=\"1\" y=\"1\"/><Palette Size=\"3\"><Entry idx=\"2\"/><Entry idx=\"1\"/></Palette>")]
  [TestCase("<Size x=\"1\" y=\"1\"")]
  public void HeadersThatCannotBe_AreRefused(string raster) => Assert.That(() => _Header(raster), Throws.TypeOf<InvalidDataException>());

  // ------------------------------------------------------------------------------------------
  // Tiles and indices
  // ------------------------------------------------------------------------------------------

  private const string _Two = "<Size x=\"4\" y=\"2\"/><PageSize x=\"2\" y=\"2\"/><Compression>NONE</Compression>";

  [Test]
  public void TilesAreFound_WhereTheIndexSays() {
    var file = _Made(_Two, [9, 1, 2, 3, 4, 5, 6, 7, 8], "", 5, 4, 1, 4);
    Assert.That(file.ReadSamples(), Is.EqualTo(new byte[] { 5, 6, 1, 2, 7, 8, 3, 4 }));

    // Without an index, bare tiles follow one another.
    var header = _Header(_Two);
    Assert.That(new MetaRasterFile(header, new([1, 2, 3, 4, 5, 6, 7, 8], null)).ReadSamples(), Is.EqualTo(new byte[] { 1, 2, 5, 6, 3, 4, 7, 8 }));
    Assert.That(() => new MetaRasterFile(header with { Compression = MetaRasterCompression.Deflate }, new([1, 2, 3, 4], null)), Throws.TypeOf<InvalidDataException>().With.Message.Contains(".idx"));
  }

  [Test]
  public void IndicesThatCannotBe_AreRefused() {
    foreach (var index in new long[][] { [0, 4, 6, 4], [0, 4, -1, 4], [0, 4, 0, -4], [0, 4, long.MaxValue, 4], [0, 4, 0, long.MaxValue], [0, 3, 0, 4] })
      Assert.That(() => _Made(_Two, new byte[9], "", index).ReadSamples(), Throws.TypeOf<InvalidDataException>(), string.Join(' ', index));

    Assert.That(() => _Made(_Two, new byte[9], "", 0, 4), Throws.TypeOf<InvalidDataException>().With.Message.Contains("cut off"));

    // Overviews that were announced and never made are left out.
    Assert.That(_Made(_Two, new byte[9], "<Rsets model=\"uniform\"/>", 0, 4, 0, 4).Levels, Is.EqualTo(1));
    Assert.That(_Made(_Two, new byte[9], "<Rsets model=\"uniform\"/>", 0, 4, 0, 4, 0, 4).Levels, Is.EqualTo(2));
  }

  [Test]
  public void TilesNeverFetched_AreNotTakenForEmptyOnes() {
    const string source = "<CachedSource><Source>https://example.org/a.mrf</Source></CachedSource>";
    Assert.That(() => _Made(_Two, [1, 2, 3, 4], source, 0, 4, 0, 0).ReadSamples(), Throws.TypeOf<InvalidDataException>().With.Message.Contains("never fetched"));
    Assert.That(_Made(_Two, [1, 2, 3, 4], source, 0, 4, 1, 0).ReadSamples(), Is.EqualTo(new byte[] { 1, 2, 0, 0, 3, 4, 0, 0 }));
  }

  [Test]
  public void BrunsliTiles_AreRefusedByName()
    => Assert.That(() => _Made("<Size x=\"8\" y=\"8\" c=\"3\"/><Compression>JPEG</Compression>", [0x0a, 0x04, 0x42, 0xd2, 0xd5, 0x4e, 0x12]).ReadSamples(), Throws.TypeOf<NotSupportedException>().With.Message.Contains("Brunsli"));

  [Test]
  public void TilesPackedTwice_AreUnpacked() {
    const string raster = "<Size x=\"4\" y=\"2\"/><Compression>NONE</Compression>";
    byte[] samples = [1, 2, 3, 4, 5, 6, 7, 8];
    byte[] Pack(Func<Stream, Stream> wrap) {
      using var result = new MemoryStream();
      using (var stream = wrap(result))
        stream.Write(samples);
      return result.ToArray();
    }

    const System.IO.Compression.CompressionLevel level = System.IO.Compression.CompressionLevel.Optimal;
    Assert.That(_Made(raster, Pack(static s => new System.IO.Compression.ZLibStream(s, level)), "<Options>DEFLATE:ON</Options>").ReadSamples(), Is.EqualTo(samples));
    Assert.That(_Made(raster, Pack(static s => new System.IO.Compression.GZipStream(s, level)), "<Options>DEFLATE:ON</Options>").ReadSamples(), Is.EqualTo(samples));
    Assert.That(_Made(raster, Pack(static s => new System.IO.Compression.DeflateStream(s, level)), "<Options>DEFLATE:ON RAWZ:ON</Options>").ReadSamples(), Is.EqualTo(samples));
    Assert.That(_Made(raster, samples, "<Options>DEFLATE:ON</Options>").ReadSamples(), Is.EqualTo(samples), "not packed after all");
  }

  [Test]
  public void DamagedTiles_AreRefused() {
    // Cutting any of the fixtures short or changing bytes ends in a picture or a refusal, never in another exception.
    var random = new Random(667);
    foreach (var name in Directory.GetFiles(_Fixture(""), "*.mrf").Where(static f => new FileInfo(Path.ChangeExtension(f, ".mrf")).Length < 2000)) {
      var (header, index, data) = MetaRasterReader.FromFile(new(name)).Pack();
      for (var round = 0; round < 12; ++round) {
        var (badIndex, badData) = (index[..], round % 4 == 0 ? data[..random.Next(data.Length)] : data[..]);
        for (var i = 0; i < 3 && badData.Length > 0; ++i)
          badData[random.Next(Math.Min(badData.Length, round % 2 == 0 ? 60 : int.MaxValue))] = (byte)random.Next(256);
        if (round % 5 == 0)
          badIndex[random.Next(badIndex.Length)] = (byte)random.Next(256);

        try {
          MetaRasterFile.ToRawImage(new(header, new(badData, badIndex)));
        } catch (Exception exception) when (exception is InvalidDataException or NotSupportedException) {
        }
      }
    }
  }

  [Test]
  public void Lerc1_IsRefusedWhereItIsDamaged() {
    var tile = File.ReadAllBytes(_Fixture("gdal-lerc-v1.lrc"));
    Assert.That(Lerc1Decoder.Decode(tile, 512, 512).Values[0], Is.EqualTo(107));
    Assert.That(() => Lerc1Decoder.Decode(tile, 511, 512), Throws.TypeOf<InvalidDataException>());
    for (var length = 0; length < tile.Length - 4; length += 7) {
      var cut = tile[..length];
      Assert.That(() => Lerc1Decoder.Decode(cut, 512, 512), Throws.TypeOf<InvalidDataException>(), length.ToString());
    }
  }

  [Test]
  public void BareHeadersAndForeignBytes_AreRefused() {
    Assert.That(() => MetaRasterReader.FromSpan("<MRF_META><Raster/></MRF_META>"u8), Throws.TypeOf<InvalidDataException>().With.Message.Contains("by name"));
    Assert.That(() => MetaRasterReader.FromSpan("MRF1\0\0\0\b\0\0\0\b\0"u8), Throws.TypeOf<InvalidDataException>());
    Assert.That(() => MetaRasterReader.FromSpan([]), Throws.TypeOf<InvalidDataException>());
    var archive = MetaRasterWriter.ToBytes(MetaRasterFile.Create(3, 3, 1, MetaRasterSampleType.Byte, [1, 2, 3, 4, 5, 6, 7, 8, 9]));
    Assert.That(() => MetaRasterReader.FromSpan(archive.AsSpan(0, 1100)), Throws.TypeOf<InvalidDataException>());
    for (var at = 0; at < archive.Length; at += 512)
      if (archive[at] == (byte)'r')
        archive[at + 156] = (byte)'5';
    Assert.That(() => MetaRasterReader.FromSpan(archive), Throws.TypeOf<InvalidDataException>(), "folders only");
  }
}
