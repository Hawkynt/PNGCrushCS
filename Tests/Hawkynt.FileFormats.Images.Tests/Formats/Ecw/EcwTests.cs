using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using FileFormat.Core;
using FileFormat.Ecw;

namespace FileFormat.Ecw.Tests;

/// <summary>
/// The files jrc, spif83, spif83_downward and stefan_full_rgba_ecwv3_meta are from GDAL's tests (MIT), which state what GDAL
/// reads from them with ERDAS's library. The others, and the digests of their pixels, are from ecw2tiff (MIT).
/// </summary>
internal static class EcwSamples {

  public const string Colours = "jrc.ecw";
  public const string Grey = "spif83.ecw";
  public const string GreyByNumber = "spif83_downward.ecw";
  public const string Opacity = "stefan_full_rgba_ecwv3_meta.ecw";
  public const string SyntheticGrey = "synth_grey.ecw";
  public const string SyntheticBands = "synth_multi.ecw";
  public const string SyntheticDivisor = "alt16.ecw";

  public static readonly string[] All = [Colours, Grey, GreyByNumber, Opacity, SyntheticGrey, SyntheticBands, SyntheticDivisor];

  public static byte[] Read(string name) => File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "EcwFixtures", name));

  public static RawImage Noise(int width, int height, PixelFormat format) {
    var pixels = new byte[width * height * RawImage.BytesPerPixel(format)];
    new Random(width * 1000 + height).NextBytes(pixels);
    if (format == PixelFormat.Rgba32)
      for (var i = 3; i < pixels.Length; i += 4)
        pixels[i] = i == 3 || pixels[i] < 128 ? (byte)0 : byte.MaxValue;

    return new() { Width = width, Height = height, Format = format, PixelData = pixels };
  }

  public static int LargestDifference(byte[] left, byte[] right) => left.Zip(right, (a, b) => Math.Abs(a - b)).Max();
}

[TestFixture]
public class EcwReaderTests {

  [Test]
  public void FromFile_NullFile_ThrowsArgumentNullException()
    => Assert.Throws<ArgumentNullException>(() => EcwReader.FromFile(null!));

  [Test]
  public void FromFile_MissingFile_ThrowsFileNotFoundException()
    => Assert.Throws<FileNotFoundException>(() => EcwReader.FromFile(new FileInfo("nonexistent.ecw")));

  [Test]
  public void FromBytes_NullData_ThrowsArgumentNullException()
    => Assert.Throws<ArgumentNullException>(() => EcwReader.FromBytes(null!));

  [Test]
  public void FromStream_NullStream_ThrowsArgumentNullException()
    => Assert.Throws<ArgumentNullException>(() => EcwReader.FromStream(null!));

  [Test]
  public void FromBytes_TheFormerContainerOfThisPackage_IsRefused()
    => Assert.Throws<InvalidDataException>(() => EcwReader.FromBytes([.. "ecw\0"u8, .. new byte[1000]]));

  /// <summary>Mean and standard deviation of the first band, as GDAL's tests expect them from ERDAS's library 5.</summary>
  [Test]
  public void ToRawImage_Colours_HasTheStatisticsOfErdasLibrary() {
    var image = EcwFile.ToRawImage(EcwReader.FromBytes(EcwSamples.Read(EcwSamples.Colours)));
    Assert.That((image.Width, image.Height, image.Format), Is.EqualTo((400, 400, PixelFormat.Rgb24)));

    var red = image.PixelData.Where((_, i) => i % 3 == 0).Select(v => (double)v).ToArray();
    var mean = red.Average();
    Assert.That(mean, Is.EqualTo(141.606).Within(0.05));
    Assert.That(Math.Sqrt(red.Average(v => (v - mean) * (v - mean))), Is.EqualTo(67.2919).Within(0.05));
  }

  /// <summary>GDAL's checksum of the fourth band, and its mean of the first where that is opaque.</summary>
  [Test]
  public void ToRawImage_Opacity_EqualsErdasLibrary() {
    var image = EcwFile.ToRawImage(EcwReader.FromBytes(EcwSamples.Read(EcwSamples.Opacity)));
    Assert.That((image.Width, image.Height, image.Format), Is.EqualTo((162, 150, PixelFormat.Rgba32)));

    ReadOnlySpan<int> primes = [7, 11, 13, 17, 19, 23, 29, 31, 37, 41, 43];
    var checksum = 0;
    for (var i = 0; i < image.Width * image.Height; ++i)
      checksum = (checksum + image.PixelData[4 * i + 3] % primes[i % primes.Length]) & 0xFFFF;

    Assert.That(checksum, Is.EqualTo(22499));

    var opaque = Enumerable.Range(0, image.Width * image.Height).Where(i => image.PixelData[4 * i + 3] != 0).ToArray();
    Assert.That(opaque, Has.Length.EqualTo(12520));
    Assert.That(opaque.Average(i => image.PixelData[4 * i]), Is.EqualTo(41.122843450479).Within(1));
  }

  [TestCase(EcwSamples.SyntheticGrey, 300, 201, "c1b6c001be14b3203f70b3f6a9bcb2fe1c186bcce6e58d9ccdd375c494e9f27c")]
  [TestCase(EcwSamples.SyntheticBands, 260, 190, "48ccff12df765c9c2a7975a745d6dc1c888318ff02904c83aa8118feeba0b553")]
  public void ToRawImage_EveryPackingAndEmptyTiles_EqualsTheRecordedDigest(string name, int width, int height, string digest) {
    var image = EcwFile.ToRawImage(EcwReader.FromBytes(EcwSamples.Read(name)));
    Assert.That((image.Width, image.Height), Is.EqualTo((width, height)));
    Assert.That(Convert.ToHexStringLower(SHA256.HashData(image.PixelData)), Is.EqualTo(digest));
  }

  [Test]
  public void ToRawImage_StepsWithDivisor_AreDivided() {
    var image = EcwFile.ToRawImage(EcwReader.FromBytes(EcwSamples.Read(EcwSamples.SyntheticDivisor)));
    Assert.That(image.PixelData.Take(6), Is.EqualTo(new byte[] { 20, 235, 20, 235, 20, 235 }));
  }

  [Test]
  public void ToRawImage_FurtherBand_IsAGreyImage() {
    var file = EcwReader.FromBytes(EcwSamples.Read(EcwSamples.SyntheticBands));
    Assert.That((file.BandCount, file.ColourModel, EcwFile.ImageCount(file)), Is.EqualTo((4, EcwColourModel.Multiband, 2)));
    Assert.That(EcwFile.ToRawImage(file, 0).Format, Is.EqualTo(PixelFormat.Rgb24));

    var further = EcwFile.ToRawImage(file, 1);
    Assert.That((further.Width, further.Height, further.Format), Is.EqualTo((260, 190, PixelFormat.Gray8)));
    Assert.That(further.PixelData.Distinct().Count(), Is.GreaterThan(1));
    Assert.Throws<ArgumentOutOfRangeException>(() => EcwFile.ToRawImage(file, 2));
  }

  [Test]
  public void Place_OfVersion2_IsRead() {
    var named = EcwReader.FromBytes(EcwSamples.Read(EcwSamples.Grey));
    Assert.That(named.Place, Is.EqualTo(new EcwPlace(6138559.5576418638, 2274798.7836679211, 195.5116973254697, -198.32414964918371, EcwCellUnit.Metres, "NAD83", "L2CAL6M")));
    Assert.That((named.Version, named.TargetRatio, named.ColourModel), Is.EqualTo((2, 10, EcwColourModel.Greyscale)));

    var numbered = EcwReader.FromBytes(EcwSamples.Read(EcwSamples.GreyByNumber)).Place;
    Assert.That((numbered.Epsg, numbered.CellHeight), Is.EqualTo((26946, 198.32414964918371)));
    Assert.That(EcwReader.FromBytes(EcwSamples.Read(EcwSamples.SyntheticGrey)).Place.Epsg, Is.EqualTo(32636));
  }

  [Test]
  public void Description_OfVersion3_IsWhatGdalReads() {
    var file = EcwReader.FromBytes(EcwSamples.Read(EcwSamples.Opacity));
    Assert.That((file.Version, file.TargetRatio, file.CompressionDate, file.Company), Is.EqualTo((3, 20, "2013-04-04T09:20:03Z", "ERDAS-QA")));
    Assert.That(file.ActualRatio, Is.EqualTo(3.165093f).Within(0.000001f));
    Assert.That(file.MetadataXml, Does.StartWith("<?xml").And.Contain("Leica ADS-80").And.Contain("Intergraph 2013"));
  }

  [Test]
  public void ReadImageInfo_OfTheHeaderAlone_AgreesWithThePicture([ValueSource(typeof(EcwSamples), nameof(EcwSamples.All))] string name) {
    var data = EcwSamples.Read(name);
    var file = EcwReader.FromBytes(data);
    var image = EcwFile.ToRawImage(file);
    var info = EcwFile.ReadImageInfo(data)!.Value;
    Assert.That((info.Width, info.Height, info.FrameCount), Is.EqualTo((image.Width, image.Height, EcwFile.ImageCount(file))));
    Assert.That(info.BitsPerPixel, Is.EqualTo(RawImage.BitsPerPixel(image.Format)));
    Assert.That(EcwFile.ReadImageInfo(data.AsSpan(0, file.Version < 3 ? 89 : 256)), Is.EqualTo(info));
  }

  [Test]
  public void FromBytes_TruncatedAnywhere_IsRefused([ValueSource(typeof(EcwSamples), nameof(EcwSamples.All))] string name) {
    var data = EcwSamples.Read(name);

    // The description of version 3 lies behind the picture, and its loss is none of the picture's.
    var end = data.AsSpan().LastIndexOf("autf"u8) is var found and > 0 ? found - 4 : data.Length;
    for (var length = 0; length < end; length += Math.Max(1, length / 8))
      Assert.That(() => EcwReader.FromBytes(data[..length]), Throws.InstanceOf<InvalidDataException>(), $"{length} bytes");
  }

  [Test]
  public void FromBytes_Damaged_IsReadOrRefused([ValueSource(typeof(EcwSamples), nameof(EcwSamples.All))] string name) {
    var good = EcwSamples.Read(name);
    Random random = new(622);
    for (var i = 0; i < 100; ++i) {
      var data = (byte[])good.Clone();
      for (var changes = random.Next(1, 8); changes > 0; --changes)
        data[random.Next(i % 2 == 0 ? Math.Min(420, data.Length) : data.Length)] = (byte)random.Next(256);

      try {
        EcwFile.ToRawImage(EcwReader.FromBytes(data));
      } catch (Exception e) when (e is InvalidDataException or NotSupportedException) {
        // That is what damaged files are for.
      }
    }
  }

  [Test]
  public void FromBytes_ManyPixelsInFewBytes_AreRefusedBeforeMemoryIsTaken() {
    var data = EcwSamples.Read(EcwSamples.SyntheticDivisor);
    BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(6), 1 << 20);
    BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(10), 1 << 20);
    Assert.That(() => EcwReader.FromBytes(data), Throws.InstanceOf<InvalidDataException>().With.Message.Contains("cannot hold"));
  }

  [Test]
  public void FromBytes_MorePixelsThanAnArrayHolds_IsRefusedByName() {
    var data = new byte[1 << 18];
    EcwSamples.Read(EcwSamples.SyntheticDivisor).CopyTo(data, 0);
    BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(6), 1 << 16);
    BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(10), 1 << 16);
    Assert.That(() => EcwReader.FromBytes(data), Throws.InstanceOf<NotSupportedException>().With.Message.Contains("65536 x 65536"));
  }
}

[TestFixture]
public class EcwWriterTests {

  [Test]
  public void ToBytes_NullFile_ThrowsArgumentNullException()
    => Assert.Throws<ArgumentNullException>(() => EcwWriter.ToBytes(null!));

  [Test]
  public void ToBytes_OfAFileRead_KeepsPixelsAndEverythingElse([ValueSource(typeof(EcwSamples), nameof(EcwSamples.All))] string name) {
    var file = EcwReader.FromBytes(EcwSamples.Read(name));
    var again = EcwReader.FromBytes(EcwWriter.ToBytes(file));
    for (var i = 0; i < EcwFile.ImageCount(file); ++i)
      Assert.That(EcwFile.ToRawImage(again, i).PixelData.AsSpan().SequenceEqual(EcwFile.ToRawImage(file, i).PixelData), Is.True, $"image {i}");

    Assert.That(
      (again.Version, again.ColourModel, again.BandCount, again.AlphaBand, again.TargetRatio, again.Place),
      Is.EqualTo((file.Version, file.ColourModel, file.BandCount, file.AlphaBand, file.TargetRatio, file.Place))
    );
    Assert.That(
      (again.ActualRatio, again.CompressionDate, again.Company, again.MetadataXml),
      Is.EqualTo((file.ActualRatio, file.CompressionDate, file.Company, file.MetadataXml))
    );
  }

  /// <summary>All but the length of the picture and its tiles, whose prefix codes may differ, is as ERDAS's library wrote it.</summary>
  [Test]
  public void ToBytes_OfVersion3_EqualsTheOriginalAroundThePicture() {
    var original = EcwSamples.Read(EcwSamples.Opacity);
    var written = EcwWriter.ToBytes(EcwReader.FromBytes(original));
    var picture = original.AsSpan().IndexOf("ecwc"u8) + 4;
    Assert.That(written.AsSpan(0, picture).SequenceEqual(original.AsSpan(0, picture)), Is.True);

    // The 64-bit length, one stage with four steps, and how the table of tiles is packed.
    const int STAGES = 1 + 4 + 4 + 4 * 4 + 4 + 1;
    Assert.That(written.AsSpan(picture + 8, STAGES).SequenceEqual(original.AsSpan(picture + 8, STAGES)), Is.True);

    var end = original.AsSpan().LastIndexOf("autf"u8) - 4;
    Assert.That(written.AsSpan(^(original.Length - end)..).SequenceEqual(original.AsSpan(end)), Is.True);
  }

  /// <summary>ERDAS's library packed its directory with the arithmetic code; packed here, only the last bytes, which carry nothing, differ.</summary>
  [Test]
  public void ArithmeticCode_OfAnOriginalDirectory_IsTheOriginal() {
    const int START = 89 + 3 * (9 + 4) + 4;
    var data = EcwSamples.Read(EcwSamples.Grey);
    var original = data.AsSpan(START, (int)BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(START - 4)));
    Assert.That(original[0], Is.EqualTo((byte)EcwEncoding.Arithmetic));

    // One offset for each tile and for the end, each of four words.
    var file = EcwReader.FromBytes(data);
    var words = new short[4 * (1 + file.Stages.Sum(s => s.TilesAcross(file.TileWidth) * s.TilesDown(file.TileHeight)))];
    new EcwStreamDecoder(original).Read(words);

    var packed = EcwStreamEncoder.TryEncode(words, EcwEncoding.Arithmetic)!;
    Assert.That(packed.AsSpan().CommonPrefixLength(original), Is.GreaterThanOrEqualTo(original.Length - 4));
  }

  [Test]
  public void TryEncode_EveryPacking_ComesBack([Values(1, 2, 3, 4, 5, 6)] int kind, [Values(1, 63, 4096, 70000)] int count) {
    var coefficients = new short[count];
    if (kind != (int)EcwEncoding.Empty) {
      Random random = new(kind * count);
      for (var i = 0; i < count; ++i)
        coefficients[i] = (short)(i % 5 == 0 && i < 1000 ? random.Next(-60, 60) : 0);
    }

    var packed = EcwStreamEncoder.TryEncode(coefficients, (EcwEncoding)kind)!;
    var back = new short[count];
    new EcwStreamDecoder(packed).Read(back);
    Assert.That(back.AsSpan().SequenceEqual(coefficients), Is.True);
  }

  [Test]
  public void TryEncode_LargeCoefficients_GoesWhereTheyFit() {
    short[] coefficients = [short.MinValue, short.MaxValue, 0x3FFF, -0x3FFF, 0x4000, -0x4000, 0];
    foreach (var encoding in new[] { EcwEncoding.Prefix, EcwEncoding.ZeroRuns, EcwEncoding.ArithmeticDeltas, EcwEncoding.Empty })
      Assert.That(EcwStreamEncoder.TryEncode(coefficients, encoding), Is.Null, encoding.ToString());

    var back = new short[coefficients.Length];
    new EcwStreamDecoder(EcwStreamEncoder.Encode(coefficients)).Read(back);
    Assert.That(back, Is.EqualTo(coefficients));
  }

  [Test]
  public void FromRawImage_Noise_ComesBackWithinAFewSteps(
    [Values(2, 3, 65, 127, 128, 301)] int width,
    [Values(2, 3, 64, 129, 257)] int height,
    [Values(PixelFormat.Gray8, PixelFormat.Rgb24, PixelFormat.Rgba32)] PixelFormat format
  ) {
    var source = EcwSamples.Noise(width, height, format);
    var file = EcwReader.FromBytes(EcwWriter.ToBytes(EcwFile.FromRawImage(source)));
    var image = EcwFile.ToRawImage(file);
    Assert.That((image.Width, image.Height, image.Format, file.Version), Is.EqualTo((width, height, format, format == PixelFormat.Rgba32 ? 3 : 2)));
    Assert.That(EcwSamples.LargestDifference(image.PixelData, source.PixelData), Is.LessThanOrEqualTo(6));
    if (format == PixelFormat.Rgba32)
      Assert.That(image.PixelData.Where((_, i) => i % 4 == 3), Is.EqualTo(source.PixelData.Where((_, i) => i % 4 == 3)));
  }

  [Test]
  public void FromRawImage_CoarserSteps_MakeSmallerFiles() {
    var source = EcwFile.ToRawImage(EcwReader.FromBytes(EcwSamples.Read(EcwSamples.Grey)));
    var lengths = new[] { 1, 8, 32, 128 }.Select(step => EcwWriter.ToBytes(EcwFile.FromRawImage(source, step)).Length).ToArray();
    Assert.That(lengths, Is.Ordered.Descending.And.Unique);
  }

  [Test]
  public void FromRawImage_OnePixelWide_IsRefused() {
    Assert.Throws<ArgumentException>(() => EcwFile.FromRawImage(EcwSamples.Noise(1, 50, PixelFormat.Gray8)));
    Assert.Throws<ArgumentException>(() => EcwFile.FromRawImage(EcwSamples.Noise(50, 1, PixelFormat.Gray8)));
  }

  [TestCase(PixelFormat.Rgb24, 26911)]
  [TestCase(PixelFormat.Rgba32, 26911)]
  public void Place_ByNumber_ComesBack(PixelFormat format, int epsg) {
    var place = new EcwPlace(500000.5, 4200000.25, 0.5, -0.25, EcwCellUnit.Metres, "RAW", "RAW") { Epsg = epsg };
    var back = EcwReader.FromBytes(EcwWriter.ToBytes(EcwFile.FromRawImage(EcwSamples.Noise(20, 10, format), 4, place))).Place;
    Assert.That(
      (back.OriginX, back.OriginY, back.CellWidth, back.CellHeight, back.Unit, back.Epsg),
      Is.EqualTo((place.OriginX, place.OriginY, place.CellWidth, place.CellHeight, place.Unit, place.Epsg))
    );
  }

  [Test]
  public void ToBytes_WhatVersion2CannotHold_IsRefused() {
    var file = EcwFile.FromRawImage(EcwSamples.Noise(20, 10, PixelFormat.Gray8));
    Assert.Throws<InvalidDataException>(() => EcwWriter.ToBytes(file with { Company = "Nobody" }));
    Assert.Throws<InvalidDataException>(() => EcwWriter.ToBytes(file with { Place = file.Place with { Projection = "A NAME OF SIXTEEN" } }));
  }
}
