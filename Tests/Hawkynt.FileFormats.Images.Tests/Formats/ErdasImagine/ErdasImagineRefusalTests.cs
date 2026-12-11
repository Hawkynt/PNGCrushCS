using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using FileFormat.Core;
using Hawkynt.FileFormats.Images;

namespace FileFormat.ErdasImagine.Tests;

/// <summary>Detection by content, the refusal of everything that is not an HFA raster, and what the other <c>.img</c> owners keep.</summary>
[TestFixture]
public sealed class ErdasImagineRefusalTests {

  private static readonly string[] _Names = [".img", ".ige", ".rrd", ".aux"];

  private static RawImage _Sample() {
    var data = new byte[48 * 32 * 3];
    for (var i = 0; i < data.Length; ++i)
      data[i] = (byte)(i * 7 % 251);
    return new() { Width = 48, Height = 32, Format = PixelFormat.Rgb24, PixelData = data };
  }

  private static byte[] _Valid() => ErdasImagineWriter.ToBytes(new() {
    Width = 70, Height = 45,
    Layers = [ErdasImagineRoundTripTests.Layer(ErdasImagineDataType.U16, 70, 45, flat: true)],
    Compressed = true,
  });

  [Test]
  [Category("Unit")]
  public void ItIsClaimedByItsHeaderTagAndNothingElse() {
    var valid = _Valid();
    Assert.That(FormatRegistry.DetectFromBytes(valid), Is.EqualTo(ImageFormat.ErdasImagine));

    var lower = (byte[])valid.Clone();
    Encoding.ASCII.GetBytes("ehfa_header_tag").CopyTo(lower, 0);
    Assert.That(FormatRegistry.DetectFromBytes(lower), Is.EqualTo(ImageFormat.ErdasImagine), "GDAL compares the tag without case");

    var other = (byte[])valid.Clone();
    other[3] = (byte)'X';
    Assert.That(FormatRegistry.DetectFromBytes(other), Is.Not.EqualTo(ImageFormat.ErdasImagine));
    Assert.Throws<InvalidDataException>(() => ErdasImagineReader.FromBytes(other));
  }

  private static IEnumerable<TestCaseData> ForeignFiles() {
    foreach (var format in new[] { ImageFormat.Png, ImageFormat.Jpeg, ImageFormat.Bmp })
    foreach (var name in _Names)
      yield return new TestCaseData(format, name).SetName($"{{m}}({format}, {name})");
  }

  [TestCaseSource(nameof(ForeignFiles))]
  [Category("Unit")]
  public void AnotherFormatUnderAnHfaNameIsNotTakenForOne(ImageFormat format, string name) {
    var bytes = FormatRegistry.Write(_Sample(), format)!;
    var directory = Directory.CreateTempSubdirectory("hfarefuse");
    try {
      var file = new FileInfo(Path.Combine(directory.FullName, "renamed" + name));
      File.WriteAllBytes(file.FullName, bytes);

      Assert.That(FormatRegistry.DetectFromFile(file), Is.EqualTo(format));
      Assert.Throws<InvalidDataException>(() => ErdasImagineReader.FromFile(file));
      Assert.That(ErdasImagineFile.ReadImageInfo(bytes), Is.Null);
      var read = FormatRegistry.Read(file);
      Assert.That(read, Is.Not.Null);
      Assert.That((read!.Width, read.Height), Is.EqualTo((48, 32)));
    } finally {
      directory.Delete(recursive: true);
    }
  }

  private static IEnumerable<TestCaseData> OtherOwners()
    => FormatRegistry.AllFormats
      .Where(static e => e.Format != ImageFormat.ErdasImagine && e.SupportsWrite)
      .SelectMany(static e => _Names.Where(n => e.AllExtensions.Contains(n, StringComparer.OrdinalIgnoreCase)).Select(n => (e, n)))
      .OrderBy(static p => p.e.Name, StringComparer.Ordinal)
      .Select(static p => new TestCaseData(p.e.Format, p.n).SetName($"{{m}}({p.e.Format}, {p.n})"));

  [Test]
  [Category("Unit")]
  public void TheOtherOwnersOfItsNamesAreStillThere() {
    var owners = FormatRegistry.AllFormats.Where(static e => e.AllExtensions.Contains(".img", StringComparer.OrdinalIgnoreCase)).Select(static e => e.Format).ToList();
    Assert.That(owners, Has.Count.GreaterThanOrEqualTo(8));
    Assert.That(owners, Does.Contain(ImageFormat.ErdasImagine));

    // .ige is also the Interlace Graphics Editor's; nothing else goes by .rrd or .aux.
    Assert.That(FormatRegistry.AllFormats.Where(static e => e.Format != ImageFormat.ErdasImagine)
      .Where(static e => e.AllExtensions.Any(static x => x is ".ige" or ".rrd" or ".aux")).Select(static e => e.Format),
      Is.EqualTo(new[] { ImageFormat.InterlaceGraphicsEditor }));
  }

  [TestCaseSource(nameof(OtherOwners))]
  [Category("Unit")]
  public void AFileOfAnotherFormatUnderASharedNameStillGoesToItsOwner(ImageFormat format, string name) {
    var directory = Directory.CreateTempSubdirectory("hfaowner");
    try {
      var file = new FileInfo(Path.Combine(directory.FullName, "picture" + name));
      try {
        if (!FormatRegistry.Write(_Sample(), format, file))
          Assert.Ignore($"{format} would not write the sample.");
      } catch (Exception exception) when (exception is ArgumentException or NotSupportedException or InvalidOperationException) {
        Assert.Ignore($"{format} would not write the sample: {exception.Message}");
      }

      var bytes = File.ReadAllBytes(file.FullName);
      Assert.That(FormatRegistry.DetectFromBytes(bytes), Is.Not.EqualTo(ImageFormat.ErdasImagine));
      Assert.Throws<InvalidDataException>(() => ErdasImagineReader.FromFile(file));
      var expected = FormatRegistry.GetEntry(format)!.LoadRawImage(file);
      var read = FormatRegistry.Read(file);
      Assert.That(read, Is.Not.Null, $"{format} still reads its own {name}");
      Assert.That(read!.PixelData, Is.EqualTo(expected!.PixelData), $"and it is {format} that reads it");
    } finally {
      directory.Delete(recursive: true);
    }
  }

  [Test]
  [Category("Unit")]
  public void AnHfaSpillUnderIgeIsReadThroughItsImgByTheRegistry() {
    var path = ErdasImagineOracleTests.FixturePath("spill_rgb.ige");
    var image = FormatRegistry.Read(new FileInfo(path));
    var expected = ErdasImagineFile.ToRawImage(ErdasImagineReader.FromFile(new(ErdasImagineOracleTests.FixturePath("spill_rgb.img"))));
    Assert.That(image, Is.Not.Null);
    Assert.That(image!.PixelData, Is.EqualTo(expected.PixelData));
  }

  [Test]
  [Category("Unit")]
  public void EveryTruncationIsRefused() {
    var valid = _Valid();
    var lengths = new List<int> { 0, 1, 15, 16, 19, 20, 37, 38, 100, 500 };
    for (var length = 600; length < valid.Length; length += 97)
      lengths.Add(length);
    lengths.Add(valid.Length - 1);

    foreach (var length in lengths.Where(l => l < valid.Length)) {
      var data = valid.AsSpan(0, length).ToArray();
      Assert.Throws<InvalidDataException>(() => ErdasImagineReader.FromBytes(data), $"{length} of {valid.Length} bytes");
    }
  }

  [Test]
  [Category("Unit")]
  public void ATruncatedGdalFileIsRefused() {
    var bytes = File.ReadAllBytes(ErdasImagineOracleTests.FixturePath("rgb_rle.img"));
    foreach (var keep in new[] { 0.2, 0.5, 0.9, 0.99 }) {
      var data = bytes.AsSpan(0, (int)(bytes.Length * keep)).ToArray();
      Assert.Throws<InvalidDataException>(() => ErdasImagineReader.FromBytes(data), $"{keep:P0}");
    }
  }

  /// <summary>Where the first <c>Eimg_Layer</c>'s data is, found through its entry the way a reader finds it.</summary>
  private static int _LayerData(byte[] file) {
    var type = Encoding.ASCII.GetBytes("Eimg_Layer\0");
    var at = file.AsSpan().IndexOf(type);
    Assert.That(at, Is.GreaterThan(88));
    return BitConverter.ToInt32(file, at - 88 + 16);
  }

  [Test]
  [Category("Unit")]
  public void AnOversizedLayerIsRefusedBeforeAnythingIsAllocated() {
    var data = _Valid();
    var layer = _LayerData(data);
    BitConverter.TryWriteBytes(data.AsSpan(layer), 200_000);
    BitConverter.TryWriteBytes(data.AsSpan(layer + 4), 200_000);
    var error = Assert.Throws<InvalidDataException>(() => ErdasImagineReader.FromBytes(data));
    Assert.That(error!.Message, Does.Contain("more than"));
    Assert.That(ErdasImagineFile.ReadImageInfo(data), Is.Null);
  }

  [TestCase(0, -5, "a negative width")]
  [TestCase(8, 0, "no block width")]
  [TestCase(8, 1 << 20, "a block wider than any reader takes")]
  [TestCase(18, 99, "a pixel type the format does not have")]
  [Category("Unit")]
  public void ACorruptLayerIsRefused(int offset, int value, string what) {
    var data = _Valid();
    var layer = _LayerData(data);
    if (offset == 18)
      BitConverter.TryWriteBytes(data.AsSpan(layer + 10), (short)value);
    else
      BitConverter.TryWriteBytes(data.AsSpan(layer + offset + (offset == 8 ? 4 : 0)), value);

    Assert.Throws<InvalidDataException>(() => ErdasImagineReader.FromBytes(data), what);
  }

  [Test]
  [Category("Unit")]
  public void APointerOutOfTheFileIsRefused() {
    var data = _Valid();
    BitConverter.TryWriteBytes(data.AsSpan(16), 0x7FFF_FFF0);
    Assert.Throws<InvalidDataException>(() => ErdasImagineReader.FromBytes(data));

    data = _Valid();
    BitConverter.TryWriteBytes(data.AsSpan(28), data.Length + 10);
    Assert.Throws<InvalidDataException>(() => ErdasImagineReader.FromBytes(data));
  }

  /// <summary>A thousand random corruptions: each one reads or is refused as invalid data, and none escapes as anything else.</summary>
  [TestCase("rgb_rle.img")]
  [TestCase("u4_rle.img")]
  [TestCase("pct_u8.img")]
  [TestCase("87test.img")]
  [Category("Unit")]
  public void CorruptionIsOnlyEverAnInvalidDataRefusal(string name) {
    var original = File.ReadAllBytes(ErdasImagineOracleTests.FixturePath(name));
    var random = new Random(name.Length * 7919);
    for (var round = 0; round < 250; ++round) {
      var data = (byte[])original.Clone();
      for (var flips = random.Next(1, 8); flips > 0; --flips)
        data[random.Next(data.Length)] = (byte)random.Next(256);

      try {
        var file = ErdasImagineReader.FromBytes(data);
        if (file.Layers.Count > 0)
          ErdasImagineFile.ToRawImage(file);
      } catch (InvalidDataException) {
        // Refused, which is the other right answer.
      }

      ErdasImagineFile.ReadImageInfo(data);
    }
  }
}
