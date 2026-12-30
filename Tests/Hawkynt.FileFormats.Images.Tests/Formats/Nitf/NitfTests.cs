using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using FileFormat.Core;

namespace FileFormat.Nitf.Tests;

[TestFixture]
public sealed class NitfTests {

  internal static string Fixture(string name) => Path.Combine(AppContext.BaseDirectory, "NitfFixtures", name);

  internal static IEnumerable<string> Fixtures => Directory.GetFiles(Fixture("")).Where(static p => Path.GetExtension(p) is ".ntf" or ".nsf").Order(StringComparer.Ordinal);

  internal static byte[] Bytes(string name) => File.ReadAllBytes(Fixture(name));

  internal static NitfFile Read(string name) => NitfReader.FromBytes(Bytes(name));

  internal static RawImage Picture(int width, int height, PixelFormat format, Func<int, byte> sample, params (string Keyword, string Text)[] texts) => new() {
    Width = width, Height = height, Format = format,
    PixelData = Enumerable.Range(0, width * height * RawImage.BitsPerPixel(format) / 8).Select(sample).ToArray(),
    Metadata = new() { TextEntries = [.. texts.Select(static t => new TextMetadataEntry(t.Keyword, t.Text))] },
  };

  private static string? _Text(RawImage image, string name) => image.Metadata?.TextEntries?.Where(e => e.Keyword == "NITF." + name).Select(static e => e.Text).FirstOrDefault();

  private static double[] _Wave(int count, double lowest, double highest) => [.. Enumerable.Range(0, count).Select(i => Math.Round(lowest + (highest - lowest) * (Math.Sin(i * 0.37) + 1) / 2))];

  /// <summary>One image of one band, written and read again.</summary>
  private static NitfImage _Again(NitfImageDefinition definition, NitfVersion version = NitfVersion.Nitf21) => NitfFile.Create([definition], version).Images[0];

  // ------------------------------------------------------------------------------------------
  // Against GDAL and libjpeg-turbo
  // ------------------------------------------------------------------------------------------

  /// <summary>One image as GDAL or djpeg read it; capture_oracle.py says how.</summary>
  public sealed record Expected(string Name, int Image, string[] Columns) {

    public override string ToString() => $"{this.Name}:{this.Image}";
  }

  private static IEnumerable<Expected> _Expected() => File.ReadLines(Fixture("expected.tsv")).Select(static line => {
    var columns = line.Split('\t');
    return new Expected(columns[0], int.Parse(columns[1], CultureInfo.InvariantCulture), columns);
  });

  private static string _Digest(IEnumerable<double> values) {
    using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
    foreach (var chunk in values.Chunk(1 << 16))
      hash.AppendData(chunk.SelectMany(static v => BitConverter.GetBytes(double.IsNaN(v) ? 0d : v + 0d)).ToArray());

    return Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant();
  }

  private static IEnumerable<double> _Samples(NitfImage image)
    => Enumerable.Range(0, image.Bands.Count).SelectMany(b => image.SampleType == NitfSampleType.Complex ? image.ReadBand(b).Concat(image.ReadBand(b, isImaginary: true)) : image.ReadBand(b));

  [TestCaseSource(nameof(_Expected))]
  public void Images_AreWhatTheOraclesRead(Expected expected) {
    var image = Read(expected.Name).Images[expected.Image];
    var c = expected.Columns;
    Assert.Multiple(() => {
      Assert.That($"{image.Width} {image.Height}", Is.EqualTo($"{c[2]} {c[3]}"));

      // GDAL makes one band of complex numbers of the two of SICD.
      if (expected.Name != "sar_sicd.ntf")
        Assert.That(image.Bands.Count.ToString(CultureInfo.InvariantCulture), Is.EqualTo(c[4]));

      Assert.That(image.CompressionCode, Is.EqualTo(c[5]));
      Assert.That(_Digest(_Samples(image)), Is.EqualTo(c[6]));
      Assert.That(image.GeoTransform == null, Is.EqualTo(c[7] == "-"));
      if (image.GeoTransform is { } terms) {
        var stated = c[7].Split(' ').Select(static t => double.Parse(t, CultureInfo.InvariantCulture)).ToArray();
        for (var i = 0; i < 6; ++i)
          Assert.That(terms[i], Is.EqualTo(stated[i]).Within(Math.Max(1e-9, Math.Abs(stated[i]) * 1e-9)), $"term {i}");
      }

      if (c[8] != "-")
        Assert.That(image.CoordinateSystem, Is.EqualTo("EPSG:" + c[8]));
      if (c[9] != "-")
        Assert.That(_PaletteDigest(image), Is.EqualTo(c[9]));
    });
  }

  private static string _PaletteDigest(NitfImage image) {
    var tables = image.Bands[0].LookupTables;
    return Convert.ToHexString(SHA256.HashData(Enumerable.Range(0, tables[0].Length).SelectMany(i => tables.Select(t => t[i])).ToArray())).ToLowerInvariant();
  }

  [Test]
  public void Table_NamesEveryFixtureWithAnImage()
    => Assert.That(_Expected().Select(static e => e.Name).Distinct(), Is.EquivalentTo(Fixtures.Where(static p => NitfReader.FromFile(new(p)).Images.Count > 0).Select(Path.GetFileName).Where(static n => n != "cut-U_0001a.ntf")));

  [Test]
  public void EveryFile_IsWrittenByteForByte() {
    foreach (var path in Fixtures)
      Assert.That(NitfWriter.ToBytes(NitfReader.FromFile(new(path))).AsSpan().SequenceEqual(File.ReadAllBytes(path)), Is.True, path);
  }

  /// <summary>GDAL's table for calm squares lacks an entry, and so pixels whose squares use what follows it differ. Between them are rows that are the same.</summary>
  [Test]
  public void Aridpcm_IsWhatGdalReads_WhereItsTableIsWhole() {
    var image = Read("cut-U_0001a.ntf").Images[0];
    Assert.That((image.Version, image.Compression, image.Width, image.Height), Is.EqualTo((NitfVersion.Nitf11, NitfCompression.Aridpcm, 30, 67)));
    Assert.That(_Digest(image.ReadBand(0).Skip(30 * 31).Take(30 * 9)), Is.EqualTo("3ce9fc88678daa780dc304154f28df4b504682e1d959effd4e72a636fd47a3a3"));
  }

  [Test]
  public void PolarZonesOfCadrg_AreDrawnOnASphere() {
    var image = Read("bug3337.ntf").Images[0];
    Assert.That(image.CoordinateSystem, Does.StartWith("PROJCS[\"ARC_System_Zone_09\"").And.Contain("Azimuthal_Equidistant").And.Contain("\"latitude_of_center\",90"));
  }

  [Test]
  public void MapsAcrossThe180thMeridian_ContinueToTheEast() {
    var definition = new NitfImageDefinition {
      Width = 101, Height = 51, Bands = [new double[101 * 51]], Id = "CADRG", CornerSystem = 'G',
      CornerText = "100000N1795900E100000N1795900W095900N1795900W095900N1795900E",
    };
    var terms = _Again(definition).GeoTransform!;
    Assert.That(terms[1], Is.EqualTo(2d / 60 / 100).Within(1e-12));
    Assert.That(_Again(definition with { Id = "OTHER" }).GeoTransform![1], Is.Negative);
  }

  // ------------------------------------------------------------------------------------------
  // As pictures
  // ------------------------------------------------------------------------------------------

  [Test]
  public void Samples_AreBroughtFromTheirBitsToAllOfAPicture() {
    double[] values = [0, 1, 6, 7];
    var small = NitfFile.ToRawImage(NitfFile.Create([new() { Width = 2, Height = 2, Bands = [values], BitsPerSample = 3 }]));
    Assert.That((small.Format, small.PixelData), Is.EqualTo((PixelFormat.Gray8, new byte[] { 0, 36, 219, 255 })));

    double[] twelve = [0, 1, 2048, 4095];
    var large = NitfFile.ToRawImage(NitfFile.Create([new() { Width = 2, Height = 2, Bands = [twelve], BitsPerSample = 16, SignificantBits = 12 }]));
    Assert.That(large.Format, Is.EqualTo(PixelFormat.Gray16));
    Assert.That(large.PixelData.Chunk(2).Select(static w => w[0] << 8 | w[1]), Is.EqualTo(new[] { 0, 16, 32776, 65535 }));
  }

  [TestCase(NitfSampleType.Signed, 16)]
  [TestCase(NitfSampleType.Real, 32)]
  [TestCase(NitfSampleType.Real, 64)]
  public void NumbersBelowZero_AreSpread_AndReturn(NitfSampleType type, int bits) {
    double[] values = [-300, 0, 300, 150, -300, 299];
    var picture = NitfFile.ToRawImage(NitfFile.Create([new() { Width = 3, Height = 2, Bands = [values], BitsPerSample = bits, SampleType = type }]));
    Assert.That((picture.Format, _Text(picture, "Lowest"), _Text(picture, "Highest")), Is.EqualTo((PixelFormat.Gray16, "-300", "300")));
    var again = NitfFile.FromRawImage(picture).Images[0];
    Assert.That((again.SampleType, again.BitsPerSample), Is.EqualTo((type, bits)));
    Assert.That(again.ReadBand(0), Is.EqualTo(values).Within(type == NitfSampleType.Signed ? 0 : 0.005));
  }

  [Test]
  public void RedGreenAndBlue_AreOnePicture_AndOtherBandsAreOnesOfTheirOwn() {
    double[][] bands = [_Wave(20, 0, 255), _Wave(20, 10, 90), _Wave(20, 100, 200), _Wave(20, 3, 7)];
    NitfFile Make(int count) => NitfFile.Create([new() { Width = 5, Height = 4, Bands = bands[..count] }]);
    var color = Make(3);
    Assert.That((NitfFile.ImageCount(color), NitfFile.ToRawImage(color).Format), Is.EqualTo((1, PixelFormat.Rgb24)));
    var many = Make(4);
    Assert.That(NitfFile.ImageCount(many), Is.EqualTo(4));
    Assert.That(NitfFile.ToRawImage(many, 3).PixelData, Is.EqualTo(bands[3].Select(static v => (byte)v)));
  }

  [Test]
  public void EveryImageOfAFile_IsAPicture() {
    var file = NitfFile.Create([
      new() { Width = 4, Height = 3, Bands = [_Wave(12, 0, 255)], Title = "first" },
      new() { Width = 7, Height = 2, Bands = [_Wave(14, 0, 1)], BitsPerSample = 1, Compression = NitfCompression.Bilevel, Title = "second" },
    ], title: "both");
    Assert.That((NitfFile.ImageCount(file), file.Title), Is.EqualTo((2, "both")));
    var second = NitfFile.ToRawImage(file, 1);
    Assert.That((second.Width, second.Height, _Text(second, "ImageTitle"), _Text(second, "Title")), Is.EqualTo((7, 2, "second", "both")));
  }

  [Test]
  public void ColoursOfAPalette_StayNumbers_AndMissingOnesAreTransparent() {
    var picture = NitfFile.ToRawImage(Read("i_3034f.ntf"));
    Assert.That((picture.Format, picture.AlphaTable), Is.EqualTo((PixelFormat.Indexed8, new byte[] { 0, 255 })).Or.EqualTo((PixelFormat.Indexed8, new byte[] { 255, 0 })));
    Assert.That(picture.PixelData.Count(i => picture.AlphaTable![i] == 0), Is.EqualTo(460));
  }

  [Test]
  public void BlocksThatAreNotThere_AreTransparent() {
    var values = _Wave(40 * 40, 1, 255);
    for (var i = 0; i < values.Length; ++i)
      if (i % 40 >= 16 && i % 40 < 32 && i / 40 < 16 || i == 0)
        values[i] = double.NaN;

    var file = NitfFile.Create([new() { Width = 40, Height = 40, Bands = [values], BlockWidth = 16, BlockHeight = 16 }]);
    var image = file.Images[0];

    // One of nine blocks is left out, behind a table of ten bytes, a byte for the value of no pixel and twice nine numbers.
    Assert.That((image.CompressionCode, image.Data.Length), Is.EqualTo(("NM", 10 + 1 + 2 * 9 * 4 + 8 * 256)));
    Assert.That(image.ReadBand(0), Is.EqualTo(values));
    var picture = NitfFile.ToRawImage(file);
    Assert.That(picture.Format, Is.EqualTo(PixelFormat.GrayAlpha16));
    Assert.That(picture.PixelData.Chunk(2).Select(static p => p[1] == 0), Is.EqualTo(values.Select(double.IsNaN)));
  }

  // ------------------------------------------------------------------------------------------
  // Written files
  // ------------------------------------------------------------------------------------------

  [Test]
  public void Pictures_ComeBackAsTheyWere([Values(1, 17)] int width, [Values(1, 6)] int height,
    [Values(PixelFormat.Gray8, PixelFormat.Gray16, PixelFormat.GrayAlpha16, PixelFormat.GrayAlpha32, PixelFormat.Rgb24, PixelFormat.Rgba32, PixelFormat.Rgb48, PixelFormat.Rgba64)] PixelFormat format) {
    var size = RawImage.BitsPerPixel(format) / 8;
    var opacity = format is PixelFormat.GrayAlpha16 or PixelFormat.Rgba32 ? 1 : format is PixelFormat.GrayAlpha32 or PixelFormat.Rgba64 ? 2 : 0;

    // Every third pixel is transparent, and has no colour.
    var picture = Picture(width, height, format, i => (byte)(opacity > 0 && i / size % 3 == 2 ? 0 : i % size >= size - opacity ? 255 : i * 37 + 1));
    var again = NitfFile.ToRawImage(NitfReader.FromBytes(NitfWriter.ToBytes(NitfFile.FromRawImage(picture))));
    Assert.That((again.Width, again.Height), Is.EqualTo((width, height)));
    Assert.That(again.ToRgba32(), Is.EqualTo(picture.ToRgba32()));
    if (opacity == 0 || width > 1)
      Assert.That((again.Format, again.PixelData), Is.EqualTo((format, picture.PixelData)));
  }

  /// <summary>If all 256 shades are taken, none is left to stand for no pixel.</summary>
  [Test]
  public void TransparentPixels_FindRoomInSixteenBits() {
    var picture = Picture(257, 1, PixelFormat.GrayAlpha16, static i => (byte)(i / 2 == 256 ? 0 : i % 2 == 0 ? i / 2 : 255));
    var again = NitfFile.ToRawImage(NitfFile.FromRawImage(picture));
    Assert.That(again.Format, Is.EqualTo(PixelFormat.GrayAlpha32));
    Assert.That(again.ToRgba32(), Is.EqualTo(picture.ToRgba32()));
  }

  [Test]
  public void Palettes_StayPalettes() {
    var picture = new RawImage {
      Width = 3, Height = 2, Format = PixelFormat.Indexed8, PixelData = [0, 1, 2, 2, 1, 0], PaletteCount = 3, Palette = [255, 0, 0, 0, 255, 0, 7, 8, 9],
    };
    var file = NitfFile.FromRawImage(picture);
    Assert.That(file.Images[0].Representation, Is.EqualTo("RGB/LUT"));
    var again = NitfFile.ToRawImage(file);
    Assert.That((again.Format, again.PixelData, again.Palette), Is.EqualTo((picture.Format, picture.PixelData, picture.Palette)));
  }

  [Test]
  public void FloatingPointSamples_StayAsTheyAre() {
    var numbers = new[] { -1.5f, 2.25f, 1e-7f, 3e9f };
    var image = NitfFile.FromRawImage(new() { Width = 2, Height = 2, Format = PixelFormat.GrayF32, PixelData = [.. numbers.SelectMany(BitConverter.GetBytes)] }).Images[0];
    Assert.That((image.SampleType, image.BitsPerSample), Is.EqualTo((NitfSampleType.Real, 32)));
    Assert.That(image.ReadBand(0), Is.EqualTo(numbers));
  }

  [Test]
  public void Samples_OfAnyBitsAndOrder_ReturnExactly([Values(1, 2, 3, 5, 7, 8, 11, 12, 16, 32)] int bits, [Values] NitfInterleave interleave, [Values(0, 8)] int block, [Values] bool hasGaps) {
    double[][] bands = [_Wave(19 * 13, 0, Math.Pow(2, bits) - 1), _Wave(19 * 13, 0, 1), _Wave(19 * 13, 1, Math.Pow(2, bits) - 1)];
    if (hasGaps)
      foreach (var band in bands)
        for (var i = 0; i < band.Length; ++i)
          if (i % 19 is > 7 and < 16 || i == 5)
            band[i] = double.NaN;

    // The last band is never 0, which leaves three zeros to stand for no pixel even where one bit is all there is.
    var image = _Again(new() { Width = 19, Height = 13, Bands = bands, BitsPerSample = bits, Interleave = interleave, BlockWidth = block, BlockHeight = block });
    for (var b = 0; b < bands.Length; ++b)
      Assert.That(image.ReadBand(b), Is.EqualTo(bands[b]), $"band {b}");
  }

  [TestCase(NitfCompression.Bilevel, 1, 1, "C1")]
  [TestCase(NitfCompression.LosslessJpeg, 8, 1, "C5")]
  [TestCase(NitfCompression.LosslessJpeg, 8, 3, "C5")]
  [TestCase(NitfCompression.LosslessJpeg, 12, 1, "C5")]
  [TestCase(NitfCompression.LosslessJpeg, 16, 1, "C5")]
  [TestCase(NitfCompression.Jpeg2000, 8, 1, "C8")]
  [TestCase(NitfCompression.Jpeg2000, 8, 3, "C8")]
  [TestCase(NitfCompression.Jpeg2000, 13, 1, "C8")]
  public void PackingWithoutLoss_LosesNothing(NitfCompression compression, int bits, int count, string code) {
    foreach (var version in new[] { NitfVersion.Nitf20, NitfVersion.Nitf21, NitfVersion.Nsif10 }) {
      double[][] bands = [.. Enumerable.Range(0, count).Select(b => _Wave(41 * 27, b, Math.Pow(2, bits) - 1))];
      var image = _Again(new() { Width = 41, Height = 27, Bands = bands, BitsPerSample = bits, Compression = compression, BlockWidth = 16, BlockHeight = 16 }, version);
      Assert.That((image.Version, image.CompressionCode), Is.EqualTo((version, code)));
      for (var b = 0; b < count; ++b)
        Assert.That(image.ReadBand(b), Is.EqualTo(bands[b]), $"band {b}");
    }
  }

  [TestCase(1)]
  [TestCase(3)]
  public void Jpeg_StaysClose(int count) {
    double[][] bands = [.. Enumerable.Range(0, count).Select(static b => Enumerable.Range(0, 50 * 40).Select(i => (double)(40 * b + i % 50 * 2 + i / 50)).ToArray())];
    var image = _Again(new() { Width = 50, Height = 40, Bands = bands, Compression = NitfCompression.Jpeg, Quality = 95, BlockWidth = 24, BlockHeight = 24 });
    Assert.That((image.CompressionCode, image.BlocksPerRow, image.BlocksPerColumn), Is.EqualTo(("C3", 3, 2)));
    for (var b = 0; b < count; ++b)
      Assert.That(image.ReadBand(b), Is.EqualTo(bands[b]).Within(8), $"band {b}");
  }

  [Test]
  public void ComplexNumbers_KeepBothParts() {
    double[] parts = [1.5, -2, 0, 4, -0.25, 8, 16, -32];
    var file = NitfFile.Create([new() { Width = 2, Height = 2, Bands = [parts], BitsPerSample = 64, SampleType = NitfSampleType.Complex }]);
    Assert.That(file.Images[0].ReadBand(0).Concat(file.Images[0].ReadBand(0, isImaginary: true)), Is.EqualTo(parts));
    Assert.That(_Text(NitfFile.ToRawImage(file), "Highest"), Is.EqualTo(Math.Sqrt(16 + 32 * 32).ToString("R", CultureInfo.InvariantCulture)));
  }

  [Test]
  public void WhatCannotBeWritten_IsRefused() {
    var definition = new NitfImageDefinition { Width = 2, Height = 2, Bands = [[0, 1, 2, 3]] };
    Assert.That(() => NitfFile.Create([definition with { BitsPerSample = 1 }]), Throws.ArgumentException);
    Assert.That(() => NitfFile.Create([definition with { Bands = [[0, 1.5, 2, 3]] }]), Throws.ArgumentException);
    Assert.That(() => NitfFile.Create([definition with { Bands = [[0, 1]] }]), Throws.ArgumentException);
    Assert.That(() => NitfFile.Create([definition], NitfVersion.Nitf11), Throws.InstanceOf<NotSupportedException>().With.Message.Contains("1.1"));
    foreach (var compression in new[] { NitfCompression.VectorQuantization, NitfCompression.Aridpcm, NitfCompression.Other })
      Assert.That(() => NitfFile.Create([definition with { Compression = compression }]), Throws.InstanceOf<NotSupportedException>(), compression.ToString());
  }

  [Test]
  public void MissingPixelsWithoutAValueLeftForThem_AreRefused() {
    var definition = new NitfImageDefinition { Width = 5, Height = 1, BitsPerSample = 2, Bands = [[0, 1, 2, 3, double.NaN]] };
    Assert.That(() => NitfFile.Create([definition]), Throws.InstanceOf<NotSupportedException>().With.Message.Contains("2 bits"));
    var file = NitfFile.Create([definition with { Bands = [[0, 1, 2, 2, double.NaN]] }]);
    Assert.That(NitfReader.FromBytes(NitfWriter.ToBytes(file)).Images[0].ReadBand(0), Is.EqualTo(new[] { 0, 1, 2, 2, double.NaN }));
  }

  // ------------------------------------------------------------------------------------------
  // Damaged and refused files
  // ------------------------------------------------------------------------------------------

  [Test]
  public void NoFile_IsAnError() {
    Assert.That(() => NitfReader.FromBytes(null!), Throws.ArgumentNullException);
    Assert.That(() => NitfReader.FromFile(null!), Throws.ArgumentNullException);
    Assert.That(() => NitfReader.FromStream(null!), Throws.ArgumentNullException);
    Assert.That(() => NitfReader.FromFile(new(Fixture("absent.ntf"))), Throws.InstanceOf<FileNotFoundException>());
  }

  /// <summary>Whoever writes a file without knowing how long it gets puts the header that does at its end.</summary>
  [Test]
  public void HeaderAtTheEnd_IsFound() {
    var data = Bytes("gdal-blocks.ntf");
    var length = int.Parse(Encoding.ASCII.GetString(data, 354, 6), CultureInfo.InvariantCulture);
    var header = data[..length];
    Encoding.ASCII.GetBytes("999999999999").CopyTo(data, 342);
    Assert.That(() => NitfReader.FromBytes(data), Throws.InstanceOf<InvalidDataException>().With.Message.Contains("length"));

    var size = Encoding.ASCII.GetBytes(length.ToString("0000000", CultureInfo.InvariantCulture));
    byte[] streamed = [.. data, .. size, 0x0A, 0x6E, 0x1D, 0x97, .. header, 0x0E, 0xCA, 0x14, 0xBF, .. size];
    Assert.That(NitfReader.FromBytes(streamed).Images[0].ReadBand(1), Is.EqualTo(Read("gdal-blocks.ntf").Images[0].ReadBand(1)));
  }

  [TestCase("ns3114a.nsf", "1 segment")]
  [TestCase("U_1051e.ntf", "1 segment")]
  [TestCase("U_0002a.ntf", "0 segments")]
  public void FilesWithoutAnImage_SaySo(string name, string message) {
    var file = Read(name);
    Assert.That((file.Images.Count, NitfFile.ImageCount(file)), Is.EqualTo((0, 0)));
    Assert.That(() => NitfFile.ToRawImage(file), Throws.InstanceOf<NotSupportedException>().With.Message.Contains(message));
  }

  [TestCase("C6")]
  [TestCase("C7")]
  [TestCase("I1")]
  [TestCase("C2")]
  [TestCase("ZZ")]
  public void PackingThatIsNotRead_IsNamed(string code) {
    var data = Bytes("gdal-jpeg.ntf");
    Encoding.ASCII.GetBytes(code).CopyTo(data, data.AsSpan().IndexOf("C300.0"u8));
    var file = NitfReader.FromBytes(data);
    Assert.That(file.Images[0].Refusal, Does.Contain(code));
    Assert.That(() => NitfFile.ToRawImage(file), Throws.InstanceOf<NotSupportedException>().With.Message.Contains(code));
    Assert.That(() => file.Images[0].ReadBand(0), Throws.InstanceOf<NotSupportedException>().With.Message.Contains(code));
  }

  [TestCase("i_3034f.ntf")]
  [TestCase("gdal-sample-u1.ntf")]
  [TestCase("made-c1_64x64.ntf")]
  public void TruncatedFiles_AreInvalid(string name) {
    var data = Bytes(name);
    for (var length = 0; length < data.Length; length += 1 + length / 19)
      Assert.That(() => NitfReader.FromSpan(data.AsSpan(0, length)), Throws.InstanceOf<InvalidDataException>(), $"{length}");
  }

  [Test]
  public void DamagedFiles_AreInvalidOrRefused() {
    var random = new Random(629);
    foreach (var path in Fixtures.Where(static p => new FileInfo(p).Length < 4000))
      for (var round = 0; round < 60; ++round) {
        var data = File.ReadAllBytes(path);
        for (var i = random.Next(1, 5); i > 0; --i)
          data[random.Next(round % 3 == 0 ? data.Length : Math.Min(data.Length, 1000))] = (byte)(round % 2 == 0 ? random.Next(256) : '0' + random.Next(10));

        try {
          NitfFile.ReadImageInfo(data);
          var file = NitfReader.FromSpan(data);
          for (var i = 0; i < Math.Min(3, NitfFile.ImageCount(file)); ++i)
            NitfFile.ToRawImage(file, i);
        } catch (Exception e) when (e is InvalidDataException or NotSupportedException) {
          // Said what is wrong.
        }
      }
  }

  [Test]
  public void HugeSizes_AreRefusedBeforeTheyAreMade() {
    var data = Bytes("gdal-sample-u1.ntf");
    var image = data.AsSpan(int.Parse(Encoding.ASCII.GetString(data, 354, 6), CultureInfo.InvariantCulture));
    "0009999900099999"u8.CopyTo(image[333..]);
    "0013001381928192"u8.CopyTo(image[(image.IndexOf("NC1"u8) + 3 + 13 + 2)..]);
    var file = NitfReader.FromBytes(data);
    Assert.That(file.Images[0].Width, Is.EqualTo(99999));
    Assert.That(() => file.Images[0].ReadBand(0), Throws.InstanceOf<InvalidDataException>());
  }

  [Test]
  public void ImageInfo_IsThatOfThePicture() {
    foreach (var path in Fixtures) {
      var data = File.ReadAllBytes(path);
      var file = NitfReader.FromBytes(data);
      var info = NitfFile.ReadImageInfo(data.AsSpan(0, Math.Min(data.Length, 65536)));
      Assert.That(info.HasValue, Is.EqualTo(NitfFile.ImageCount(file) > 0), path);
      if (info is not { } known)
        continue;

      var picture = NitfFile.ToRawImage(file);
      Assert.That((known.Width, known.Height, known.FrameCount), Is.EqualTo((picture.Width, picture.Height, NitfFile.ImageCount(file))), path);
    }
  }
}
