using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FileFormat.Core;
using Hawkynt.FileFormats.Images;

namespace FileFormat.ErdasImagine.Tests;

/// <summary>What the writer writes reads back exactly, in every pixel type, layout and option.</summary>
[TestFixture]
public sealed class ErdasImagineRoundTripTests {

  internal static ErdasImagineLayer Layer(ErdasImagineDataType type, int width, int height, int seed = 1, int block = 64, bool flat = false, string name = "Layer_1") {
    var size = HfaSamples.ElementSize(type);
    var samples = new byte[width * height * size];
    var random = new Random(seed);
    for (var i = 0; i < width * height; ++i) {
      var value = flat && i % 7 != 0 ? 3 : random.Next(-1_000_000, 1_000_000) / 13.0;
      switch (type) {
        case ErdasImagineDataType.U1: samples[i] = (byte)(i % 3 == 0 ? 1 : 0); break;
        case ErdasImagineDataType.U2: samples[i] = (byte)(Math.Abs((int)value) % 4); break;
        case ErdasImagineDataType.U4: samples[i] = (byte)(Math.Abs((int)value) % 16); break;
        case ErdasImagineDataType.C64:
        case ErdasImagineDataType.C128:
          HfaSamples.WriteElement(samples, type, i, value);
          var half = size / 2;
          if (type == ErdasImagineDataType.C64)
            BitConverter.TryWriteBytes(samples.AsSpan(i * size + half), (float)(value / 3));
          else
            BitConverter.TryWriteBytes(samples.AsSpan(i * size + half), value / 3);
          break;
        default: HfaSamples.WriteElement(samples, type, i, value); break;
      }
    }

    return new() { Name = name, Width = width, Height = height, DataType = type, BlockWidth = block, BlockHeight = block, Samples = samples };
  }

  private static ErdasImagineFile _File(params ErdasImagineLayer[] layers) => new() { Width = layers[0].Width, Height = layers[0].Height, Layers = layers };

  private static ErdasImagineFile _RoundTrip(ErdasImagineFile file) => ErdasImagineReader.FromBytes(ErdasImagineWriter.ToBytes(file));

  private static IEnumerable<TestCaseData> Types()
    => Enum.GetValues<ErdasImagineDataType>().SelectMany(static t => new[] { false, true }.Select(c => new TestCaseData(t, c)));

  [TestCaseSource(nameof(Types))]
  [Category("Unit")]
  public void EveryPixelTypeRoundTrips(ErdasImagineDataType type, bool compressed) {
    foreach (var (width, height, block) in new[] { (1, 1, 64), (70, 45, 64), (130, 67, 32), (33, 5, 8) }) {
      var layer = Layer(type, width, height, width + type.GetHashCode(), block, flat: compressed);
      var read = _RoundTrip(_File(layer));
      var back = _RoundTrip(new() { Width = width, Height = height, Layers = [layer], Compressed = compressed });
      Assert.Multiple(() => {
        Assert.That((back.Width, back.Height), Is.EqualTo((width, height)));
        Assert.That(back.Layers[0].DataType, Is.EqualTo(type));
        Assert.That(back.Layers[0].Samples, Is.EqualTo(layer.Samples), $"{width}x{height} in {block}x{block} blocks");
        Assert.That(read.Layers[0].Samples, Is.EqualTo(layer.Samples));
        Assert.That(read.Layers[0].Compressed, Is.False);
      });
    }
  }

  [Test]
  [Category("Unit")]
  public void RunLengthCompressionShrinksAFlatLayerAndIsReported() {
    var layer = Layer(ErdasImagineDataType.U16, 200, 150, flat: true);
    var plain = ErdasImagineWriter.ToBytes(_File(layer));
    var packed = ErdasImagineWriter.ToBytes(new() { Width = 200, Height = 150, Layers = [layer], Compressed = true });
    Assert.That(packed.Length, Is.LessThan(plain.Length / 2));

    var read = ErdasImagineReader.FromBytes(packed);
    Assert.That(read.Layers[0].Compressed, Is.True);
    Assert.That(read.Layers[0].Samples, Is.EqualTo(layer.Samples));
    Assert.That(ErdasImagineFile.ReadImageInfo(packed)!.Value.Compression, Is.EqualTo("RLE"));
  }

  [Test]
  [Category("Unit")]
  public void ManyLayersOfTheirOwnTypesRoundTrip() {
    var layers = new[] {
      Layer(ErdasImagineDataType.U8, 40, 30, 1, name: "Red"),
      Layer(ErdasImagineDataType.S16, 40, 30, 2, 16, name: "Elevation"),
      Layer(ErdasImagineDataType.F64, 40, 30, 3, name: "Slope"),
      Layer(ErdasImagineDataType.U1, 40, 30, 4, 32, name: "Mask"),
    };

    var read = _RoundTrip(_File(layers));
    Assert.That(read.Layers.Select(static l => l.Name), Is.EqualTo(new[] { "Red", "Elevation", "Slope", "Mask" }));
    for (var i = 0; i < layers.Length; ++i)
      Assert.That(read.Layers[i].Samples, Is.EqualTo(layers[i].Samples), layers[i].Name);
  }

  [Test]
  [Category("Unit")]
  public void GeoreferencingNoDataStatisticsAndMetadataRoundTrip() {
    // 87test.img carries statistics, a histogram and no-data; s16.img, which GDAL wrote, the full georeferencing.
    var source = ErdasImagineReader.FromFile(new(ErdasImagineOracleTests.FixturePath("s16.img")));
    var layer = ErdasImagineReader.FromFile(new(ErdasImagineOracleTests.FixturePath("87test.img"))).Layers[0];
    var file = new ErdasImagineFile {
      Width = layer.Width,
      Height = layer.Height,
      Layers = [layer],
      MapInfo = source.MapInfo,
      Projection = source.Projection,
      Datum = source.Datum,
      PeCoordinateSystem = source.PeCoordinateSystem,
      Metadata = [new("Title", "A title"), new("Empty", "")],
    };

    var read = _RoundTrip(file);
    Assert.Multiple(() => {
      Assert.That(read.MapInfo, Is.EqualTo(source.MapInfo));
      Assert.That(read.GeoTransform, Is.EqualTo(source.GeoTransform));
      Assert.That(read.Projection!.Name, Is.EqualTo(source.Projection!.Name));
      Assert.That(read.Projection.Parameters, Is.EqualTo(source.Projection.Parameters));
      Assert.That(read.Projection.SemiMajorAxis, Is.EqualTo(source.Projection.SemiMajorAxis));
      Assert.That(read.Datum?.Name, Is.EqualTo(source.Datum?.Name));
      Assert.That(read.PeCoordinateSystem, Is.EqualTo(source.PeCoordinateSystem));
      Assert.That(read.Metadata, Is.EqualTo(file.Metadata));
      Assert.That(read.Layers[0].NoData, Is.EqualTo(layer.NoData));
      Assert.That(read.Layers[0].Statistics, Is.EqualTo(layer.Statistics));
      Assert.That(read.Layers[0].Histogram, Is.EqualTo(layer.Histogram));
      Assert.That(read.Layers[0].Samples, Is.EqualTo(layer.Samples));
    });
  }

  [Test]
  [Category("Unit")]
  public void ANorthUpGeoTransformAloneBecomesAMapInfo() {
    var read = _RoundTrip(new() { Width = 10, Height = 8, Layers = [Layer(ErdasImagineDataType.U8, 10, 8)], GeoTransform = [1000, 2, 0, 5000, 0, -2] });
    Assert.That(read.GeoTransform, Is.EqualTo(new double[] { 1000, 2, 0, 5000, 0, -2 }));
  }

  [Test]
  [Category("Unit")]
  public void ASpillFileRoundTripsBesideTheImg() {
    var directory = Directory.CreateTempSubdirectory("hfaspill");
    try {
      var layers = new[] { Layer(ErdasImagineDataType.S16, 150, 70, 1), Layer(ErdasImagineDataType.S16, 150, 70, 2), Layer(ErdasImagineDataType.S16, 150, 70, 3) };
      var file = new ErdasImagineFile { Width = 150, Height = 70, Layers = layers, SpillFileName = "stack.ige" };
      var target = new FileInfo(Path.Combine(directory.FullName, "stack.img"));
      File.WriteAllBytes(target.FullName, ErdasImagineWriter.ToBytes(file));
      ErdasImagineWriter.WriteCompanions(file, target);

      Assert.That(File.Exists(Path.Combine(directory.FullName, "stack.ige")), Is.True);
      var read = ErdasImagineReader.FromFile(target);
      for (var i = 0; i < 3; ++i)
        Assert.That(read.Layers[i].Samples, Is.EqualTo(layers[i].Samples), $"layer {i}");

      Assert.Throws<InvalidDataException>(() => ErdasImagineReader.FromBytes(File.ReadAllBytes(target.FullName)));
    } finally {
      directory.Delete(recursive: true);
    }
  }

  [Test]
  [Category("Unit")]
  public void ASpillStackNeedsOneTypeAndSquareBlocks() {
    var mixed = new ErdasImagineFile {
      Width = 8, Height = 8, SpillFileName = "x.ige",
      Layers = [Layer(ErdasImagineDataType.U8, 8, 8), Layer(ErdasImagineDataType.U16, 8, 8)],
    };
    Assert.Throws<ArgumentException>(() => ErdasImagineWriter.ToBytes(mixed));
  }

  [Test]
  [Category("Unit")]
  public void AWriterRefusesWhatCannotBeARaster() {
    Assert.Throws<ArgumentException>(() => ErdasImagineWriter.ToBytes(new()));
    Assert.Throws<ArgumentException>(() => ErdasImagineWriter.ToBytes(new() { Width = 5, Height = 4, Layers = [Layer(ErdasImagineDataType.U8, 4, 4)] }));
    var shortLayer = new ErdasImagineLayer { Width = 4, Height = 4, Samples = new byte[15] };
    Assert.Throws<ArgumentException>(() => ErdasImagineWriter.ToBytes(_File(shortLayer)));
  }

  // ==============================================================================================
  // Through RawImage
  // ==============================================================================================

  private static RawImage _Picture(PixelFormat format, int width, int height) {
    var bytes = format switch {
      PixelFormat.Gray8 => 1,
      PixelFormat.GrayAlpha16 or PixelFormat.Gray16 => 2,
      PixelFormat.Rgb24 => 3,
      PixelFormat.Rgba32 or PixelFormat.GrayAlpha32 or PixelFormat.GrayF32 => 4,
      PixelFormat.Rgb48 => 6,
      PixelFormat.Rgba64 => 8,
      PixelFormat.RgbF32 => 12,
      PixelFormat.RgbaF32 => 16,
      _ => throw new ArgumentOutOfRangeException(nameof(format)),
    };

    var data = new byte[width * height * bytes];
    new Random(width * 31 + height).NextBytes(data);
    if (format is PixelFormat.GrayF32 or PixelFormat.RgbF32 or PixelFormat.RgbaF32)
      for (var i = 0; i < data.Length / 4; ++i)
        BitConverter.TryWriteBytes(data.AsSpan(i * 4), (float)(i % 1000 / 999.0));

    return new() { Width = width, Height = height, Format = format, PixelData = data };
  }

  [TestCase(PixelFormat.Gray8)]
  [TestCase(PixelFormat.GrayAlpha16)]
  [TestCase(PixelFormat.Gray16)]
  [TestCase(PixelFormat.GrayAlpha32)]
  [TestCase(PixelFormat.Rgb24)]
  [TestCase(PixelFormat.Rgba32)]
  [TestCase(PixelFormat.Rgb48)]
  [TestCase(PixelFormat.Rgba64)]
  [TestCase(PixelFormat.GrayF32)]
  [TestCase(PixelFormat.RgbF32)]
  [TestCase(PixelFormat.RgbaF32)]
  [Category("Unit")]
  public void ARawImageRoundTripsLosslessly(PixelFormat format) {
    foreach (var (width, height) in new[] { (1, 1), (65, 3), (77, 70) }) {
      var source = _Picture(format, width, height);
      var bytes = ErdasImagineWriter.ToBytes(ErdasImagineFile.FromRawImage(source));
      var back = ErdasImagineFile.ToRawImage(ErdasImagineReader.FromBytes(bytes));
      Assert.That(back.Format, Is.EqualTo(format), $"{width}x{height}");
      Assert.That(back.PixelData, Is.EqualTo(source.PixelData), $"{width}x{height}");
    }
  }

  [TestCase(2, ErdasImagineDataType.U1)]
  [TestCase(4, ErdasImagineDataType.U2)]
  [TestCase(16, ErdasImagineDataType.U4)]
  [TestCase(200, ErdasImagineDataType.U8)]
  [Category("Unit")]
  public void AnIndexedPictureBecomesAThematicLayerWithItsColours(int colors, ErdasImagineDataType expected) {
    const int width = 37, height = 29;
    var palette = new byte[colors * 3];
    var alpha = new byte[colors];
    for (var i = 0; i < colors; ++i) {
      palette[i * 3] = (byte)(i * 7);
      palette[i * 3 + 1] = (byte)(255 - i);
      palette[i * 3 + 2] = (byte)(i * 3);
      alpha[i] = (byte)(i == 0 ? 0 : 255 - i % 3);
    }

    var indices = new byte[width * height];
    for (var i = 0; i < indices.Length; ++i)
      indices[i] = (byte)(i * 5 % colors);

    var source = new RawImage { Width = width, Height = height, Format = PixelFormat.Indexed8, PixelData = indices, Palette = palette, PaletteCount = colors, AlphaTable = alpha };
    var file = ErdasImagineReader.FromBytes(ErdasImagineWriter.ToBytes(ErdasImagineFile.FromRawImage(source)));
    Assert.That(file.Layers[0].DataType, Is.EqualTo(expected));
    Assert.That(file.Layers[0].Thematic, Is.True);

    var back = ErdasImagineFile.ToRawImage(file);
    Assert.Multiple(() => {
      Assert.That(back.Format, Is.EqualTo(PixelFormat.Indexed8));
      Assert.That(back.PixelData, Is.EqualTo(indices));
      Assert.That(back.Palette, Is.EqualTo(palette));
      Assert.That(back.AlphaTable, Is.EqualTo(alpha));
    });
  }

  [Test]
  [Category("Unit")]
  public void TheTextEntriesCarryGeoreferencingThroughARawImage() {
    var source = ErdasImagineReader.FromFile(new(ErdasImagineOracleTests.FixturePath("s16.img")));
    var image = ErdasImagineFile.ToRawImage(source);
    var read = ErdasImagineReader.FromBytes(ErdasImagineWriter.ToBytes(ErdasImagineFile.FromRawImage(image)));
    Assert.Multiple(() => {
      Assert.That(read.MapInfo, Is.EqualTo(source.MapInfo));
      Assert.That(read.GeoTransform, Is.EqualTo(source.GeoTransform));
      Assert.That(read.Projection!.Parameters, Is.EqualTo(source.Projection!.Parameters));
      Assert.That(read.Projection.Name, Is.EqualTo(source.Projection.Name));
      Assert.That(read.Datum!.Name, Is.EqualTo(source.Datum!.Name));
      Assert.That(read.PeCoordinateSystem, Is.EqualTo(source.PeCoordinateSystem));
      Assert.That(read.Layers[0].NoData, Is.EqualTo(-3000));
    });
  }

  [Test]
  [Category("Unit")]
  public void TheRegistryWritesAndReadsIt() {
    var source = _Picture(PixelFormat.Rgb24, 50, 40);
    var bytes = FormatRegistry.Write(source, ImageFormat.ErdasImagine);
    Assert.That(bytes, Is.Not.Null);
    Assert.That(FormatRegistry.DetectFromBytes(bytes), Is.EqualTo(ImageFormat.ErdasImagine));
    var back = FormatRegistry.Read(bytes!);
    Assert.That(back!.PixelData, Is.EqualTo(source.PixelData));
  }
}
