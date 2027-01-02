using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FileFormat.Core;
using Hawkynt.FileFormats.Images;

namespace FileFormat.NasaRasterMetafile.Tests;

[TestFixture]
public sealed class NasaRasterMetafileTests {

  private static string _Fixture(string name) => Path.Combine(AppContext.BaseDirectory, "NasaRasterMetafileFixtures", name);

  private static NasaRasterMetafileFile _Read(string name) => NasaRasterMetafileReader.FromFile(new(_Fixture(name)));

  private static IEnumerable<TestCaseData> Channels() => File.ReadLines(_Fixture("expected.tsv")).Select(static l => l.Split('\t'))
    .Select(static e => new TestCaseData(e[0], int.Parse(e[1]), int.Parse(e[2]), e[3].Split(' ').Select(int.Parse).ToArray()).SetName($"{{m}}({e[0]},{e[1]},{e[2]})"));

  private static IEnumerable<TestCaseData> Files() => File.ReadLines(_Fixture("expected.tsv")).Select(static l => l.Split('\t')[0]).Distinct()
    .Select(static n => new TestCaseData(n).SetName($"{{m}}({n})"));

  [TestCaseSource(nameof(Channels))]
  [Category("Unit")]
  public void EveryOpcode_DrawsWhatTheTmDescribes(string name, int image, int channel, int[] pixels) {
    // Given a file laid out opcode by opcode from NASA-TM-102588, when it is read, then each channel holds the pixels drawn by hand.
    var file = _Read(name);
    Assert.That(file.Images[image].Channels[channel], Is.EqualTo(pixels));
  }

  [TestCaseSource(nameof(Files))]
  [Category("Unit")]
  public void WrittenAndReadAgain_IsTheSameImage(string name) {
    var file = _Read(name);
    var again = NasaRasterMetafileReader.FromBytes(NasaRasterMetafileWriter.ToBytes(file));
    Assert.That(again.IsBigEndian, Is.EqualTo(file.IsBigEndian));
    Assert.That(again.Images, Has.Count.EqualTo(file.Images.Count));
    for (var i = 0; i < file.Images.Count; ++i) {
      var (a, b) = (again.Images[i], file.Images[i]);
      Assert.That((a.Width, a.Height, a.IsColorTable, a.IsColor, a.BitsPerEntry, a.DataBits), Is.EqualTo((b.Width, b.Height, b.IsColorTable, b.IsColor, b.BitsPerEntry, b.DataBits)));
      Assert.That(a.Background, Is.EqualTo(b.Background));
      Assert.That(a.ColorTable, Is.EqualTo(b.ColorTable));
      Assert.That(a.Channels, Is.EqualTo(b.Channels));
    }
  }

  [TestCaseSource(nameof(Files))]
  [Category("Unit")]
  public void EveryFixture_IsDetected(string name) {
    Assert.That(FormatRegistry.DetectFromBytes(File.ReadAllBytes(_Fixture(name))), Is.EqualTo(ImageFormat.NasaRasterMetafile));
    Assert.That(FormatRegistry.DetectFromFile(new(_Fixture(name))), Is.EqualTo(ImageFormat.NasaRasterMetafile));
  }

  [Test]
  [Category("Unit")]
  public void ColourTables_AreRedThenGreenThenBlue() {
    var file = _Read("colortable.rm");
    var image = file.Images[0];
    Assert.That((image.ColorTableLength, image.DataBits), Is.EqualTo((8, 3)));
    var picture = NasaRasterMetafileFile.ToRawImage(file);
    Assert.That(picture.Format, Is.EqualTo(PixelFormat.Rgb24));

    // Colour 1 is red, 6 is green and blue, 7 white.
    Assert.That(picture.PixelData[..15], Is.EqualTo(new byte[] { 255, 0, 0, 255, 0, 0, 255, 0, 0, 0, 255, 255, 255, 255, 255 }));
  }

  [Test]
  [Category("Unit")]
  public void ThreeIntensityChannels_AreRgb() {
    var picture = NasaRasterMetafileFile.ToRawImage(_Read("rgb.rm"));
    Assert.That(picture.Format, Is.EqualTo(PixelFormat.Rgb24));
    Assert.That(picture.PixelData[..6], Is.EqualTo(new byte[] { 0, 80, 160, 20, 100, 180 }));
  }

  [Test]
  [Category("Unit")]
  public void EveryImage_IsAFrame_AndDeepIntensitiesAre16Bit() {
    var file = _Read("two-frames.rm");
    Assert.That(NasaRasterMetafileFile.ImageCount(file), Is.EqualTo(2));
    var second = NasaRasterMetafileFile.ToRawImage(file, 1);
    Assert.That(second.Format, Is.EqualTo(PixelFormat.Gray16));
    Assert.That(second.PixelData, Is.EqualTo(new byte[] { 0xFF, 0xFF, 0x10, 0x00, 0x10, 0x00 }));
  }

  [TestCase(PixelFormat.Gray8, 1)]
  [TestCase(PixelFormat.Rgb24, 3)]
  [Category("Unit")]
  public void Pictures_ComeBackUnchanged(PixelFormat format, int bytesPerPixel) {
    var picture = new RawImage {
      Width = 7, Height = 3, Format = format,
      PixelData = Enumerable.Range(0, 21 * bytesPerPixel).Select(static i => (byte)(i < 9 ? 50 : i * 41)).ToArray(),
    };
    var back = NasaRasterMetafileFile.ToRawImage(NasaRasterMetafileReader.FromBytes(NasaRasterMetafileWriter.ToBytes(NasaRasterMetafileFile.FromRawImage(picture))));
    Assert.That(back.Format, Is.EqualTo(format));
    Assert.That(back.PixelData, Is.EqualTo(picture.PixelData));
  }

  [Test]
  [Category("Unit")]
  public void IndexedPictures_BecomeColourTableImages() {
    var picture = new RawImage {
      Width = 4, Height = 2, Format = PixelFormat.Indexed8, PaletteCount = 3,
      Palette = [10, 20, 30, 40, 50, 60, 70, 80, 90],
      PixelData = [0, 0, 1, 2, 2, 2, 2, 1],
    };
    var file = NasaRasterMetafileReader.FromBytes(NasaRasterMetafileWriter.ToBytes(NasaRasterMetafileFile.FromRawImage(picture)));
    Assert.That((file.Images[0].IsColorTable, file.Images[0].DataBits, file.Images[0].ColorTableLength), Is.EqualTo((true, 2, 4)));
    Assert.That(NasaRasterMetafileFile.ToRawImage(file).PixelData, Is.EqualTo(picture.ToRgb24()));
  }

  [Test]
  [Category("Unit")]
  public void Writer_KeepsRecordsWhole_AndStartsEveryChannelOnOne() {
    var bytes = NasaRasterMetafileWriter.ToBytes(NasaRasterMetafileFile.FromRawImage(new() {
      Width = 300, Height = 2, Format = PixelFormat.Rgb24, PixelData = Enumerable.Range(0, 1800).Select(static i => (byte)(i * 7)).ToArray(),
    }));
    Assert.That(bytes.Length % 512, Is.Zero);
    var starts = Enumerable.Range(0, bytes.Length / 2).Where(i => bytes[i * 2] == 0x00 && bytes[i * 2 + 1] == 0x40).ToArray();
    Assert.That(starts.All(static w => w % 256 == 0), Is.True);
  }

  [Test]
  [Category("Unit")]
  public void BrokenFiles_AreRefused() {
    var bytes = File.ReadAllBytes(_Fixture("grey.rm"));
    Assert.Throws<InvalidDataException>(() => NasaRasterMetafileReader.FromBytes(bytes[..100]));
    var wrongRun = bytes.ToArray();
    // The first run's intensity (after header and application records) becomes an end of line.
    wrongRun[1024 + 4] = 0x00;
    wrongRun[1024 + 5] = 0x60;
    Assert.Throws<InvalidDataException>(() => NasaRasterMetafileReader.FromBytes(wrongRun));
    Assert.That(FormatRegistry.DetectFromBytes(new byte[64]), Is.Not.EqualTo(ImageFormat.NasaRasterMetafile));
  }

  [TestCase(40000, 40000, 1, 1)]
  [TestCase(4000, 3000, 16, 1)]
  [TestCase(4000, 3000, 1, 9)]
  [Category("Unit")]
  public void ImagesFarLargerThanTheFile_AreRefused(int width, int height, int channels, int images) {
    // Given header records alone, whose channels would be filled with the background.
    var header = File.ReadAllBytes(_Fixture("grey.rm"))[..512];
    var isBigEndian = header[0] == 0xE0;
    foreach (var (word, value) in new[] { (2, width), (3, height), (7, channels) })
      if (isBigEndian)
        BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(word * 4 - 4), value);
      else
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(word * 4 - 4), value);

    var before = GC.GetAllocatedBytesForCurrentThread();
    Assert.Throws<InvalidDataException>(() => NasaRasterMetafileReader.FromBytes([.. Enumerable.Repeat(header, images).SelectMany(static bytes => bytes)]));
    Assert.That(GC.GetAllocatedBytesForCurrentThread() - before, Is.LessThan(100 << 20));
  }
}
