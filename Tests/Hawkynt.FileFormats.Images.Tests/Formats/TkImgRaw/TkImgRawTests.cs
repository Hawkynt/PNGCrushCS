using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using FileFormat.Core;
using Hawkynt.FileFormats.Images;

namespace FileFormat.TkImgRaw.Tests;

[TestFixture]
public sealed class TkImgRawTests {

  private static string _Fixture(string name) => Path.Combine(AppContext.BaseDirectory, "TkImgRawFixtures", name);

  private static TkImgRawFile _Read(string name) => TkImgRawReader.FromFile(new(_Fixture(name)));

  /// <summary>One line of expected.tsv: what TkImg 2.1.1 decodes from a fixture, as RGBA bytes.</summary>
  public sealed record Expected(string Name, string Map, int Width, int Height, byte[] Rgba) {

    public override string ToString() => $"{this.Name} -map {this.Map}";
  }

  private static IEnumerable<Expected> _Expected() => File.ReadLines(_Fixture("expected.tsv")).Select(static line => {
    var e = line.Split('\t');
    return new Expected(e[0], e[1], int.Parse(e[2]), int.Parse(e[3]), Convert.FromHexString(e[4]));
  });

  private static IEnumerable<TestCaseData> Decoded() => _Expected().Select(static e => new TestCaseData(e).SetName($"{{m}}({e.Name},{e.Map})"));

  private static IEnumerable<TestCaseData> Files() => _Expected().Select(static e => e.Name).Distinct().Select(static n => new TestCaseData(n).SetName($"{{m}}({n})"));

  /// <summary>
  /// What TkImg makes of the numbers of a file, worked out as raw.c and tkimgMap.c do: each channel stretched between
  /// its lowest and highest value (or 0 and 255 for <c>-map none</c>) into the range of its type, stored back in that
  /// type, then brought to 8 bits.
  /// </summary>
  private static byte[] _AsTkImgShows(TkImgRawFile file, string map) {
    var channels = file.Channels;
    var lowest = new double[channels];
    var highest = new double[channels];
    for (var c = 0; c < channels; ++c)
      if (map == "none")
        (lowest[c], highest[c]) = (0, 255);
      else {
        lowest[c] = double.MaxValue;
        highest[c] = -double.MaxValue;
        for (var y = 0; y < file.Height; ++y)
          for (var x = 0; x < file.Width; ++x) {
            var v = file.Sample(x, y, c);
            lowest[c] = Math.Min(lowest[c], v);
            highest[c] = Math.Max(highest[c], v);
          }
      }

    byte Shown(double v, int c) {
      switch (file.PixelType) {
        case TkImgRawPixelType.Byte:
          return (byte)v;
        case TkImgRawPixelType.Short: {
          var m = 65535.0 / (highest[c] - lowest[c]);
          var scaled = (ushort)Math.Clamp(v * m + (0.0 - m * lowest[c]), 0, 65535);
          return (byte)Math.Min(scaled / 256, 255);
        }
        case TkImgRawPixelType.Int: {
          var m = 4294967295.0 / (highest[c] - lowest[c]);
          var scaled = (uint)Math.Clamp(v * m + (0.0 - m * lowest[c]), 0, 4294967295.0);
          return (byte)Math.Min(scaled / 16777216, 255);
        }
        case TkImgRawPixelType.Float: {
          var m = 1.0 / (highest[c] - lowest[c]);
          var scaled = (float)Math.Clamp((float)v * m + (0.0 - m * lowest[c]), 0.0, 1.0);
          return (byte)Math.Clamp((int)(scaled * 255.0 + 0.5), 0, 255);
        }
        default: {
          var m = 1.0 / (highest[c] - lowest[c]);
          var scaled = Math.Clamp(v * m + (0.0 - m * lowest[c]), 0.0, 1.0);
          return (byte)Math.Clamp((int)(scaled * 255.0 + 0.5), 0, 255);
        }
      }
    }

    var rgba = new byte[file.Width * file.Height * 4];
    for (var y = 0; y < file.Height; ++y)
      for (var x = 0; x < file.Width; ++x) {
        var at = (y * file.Width + x) * 4;
        var shown = Enumerable.Range(0, channels).Select(c => Shown(file.Sample(x, y, c), c)).ToArray();
        (rgba[at], rgba[at + 1], rgba[at + 2], rgba[at + 3]) = channels switch {
          1 => (shown[0], shown[0], shown[0], (byte)255),
          2 => (shown[0], shown[0], shown[0], shown[1]),
          3 => (shown[0], shown[1], shown[2], (byte)255),
          _ => (shown[0], shown[1], shown[2], shown[3]),
        };
      }

    return rgba;
  }

  // ------------------------------------------------------------------------------------------
  // Against TkImg
  // ------------------------------------------------------------------------------------------

  [TestCaseSource(nameof(Decoded))]
  [Category("Unit")]
  public void EverySample_AgreesWithTkImg(Expected expected) {
    // Given a file TkImg has decoded, when it is read here, then its numbers mapped as TkImg maps them are TkImg's pixels.
    var file = _Read(expected.Name);
    Assert.That((file.Width, file.Height), Is.EqualTo((expected.Width, expected.Height)));
    Assert.That(_AsTkImgShows(file, expected.Map), Is.EqualTo(expected.Rgba));
  }

  [TestCaseSource(nameof(Files))]
  [Category("Unit")]
  public void ReadAndWrittenAgain_IsTheSameFile(string name) {
    // Given a file, when it is read and written, then the bytes are the same, the header padded as TkImg pads it.
    var data = File.ReadAllBytes(_Fixture(name));
    var written = TkImgRawWriter.ToBytes(TkImgRawReader.FromBytes(data));
    if (name.StartsWith("unpadded", StringComparison.Ordinal)) {
      Assert.That(written.Length, Is.EqualTo(140 + 6));
      Assert.That(written[140..], Is.EqualTo(data[^6..]));
      Assert.That(TkImgRawReader.FromBytes(written).Samples, Is.EqualTo(TkImgRawReader.FromBytes(data).Samples));
    } else
      Assert.That(written, Is.EqualTo(data));
  }

  [TestCaseSource(nameof(Files))]
  [Category("Unit")]
  public void EveryFixture_IsDetected(string name) {
    var path = _Fixture(name);
    Assert.That(FormatRegistry.DetectFromBytes(File.ReadAllBytes(path)), Is.EqualTo(ImageFormat.TkImgRaw));
    Assert.That(FormatRegistry.DetectFromFile(new(path)), Is.EqualTo(ImageFormat.TkImgRaw));
  }

  [Test]
  [Category("Unit")]
  public void BigEndianFiles_HoldTheSameNumbersAsLittleEndianOnes() {
    foreach (var name in new[] { "short-3chan-bu", "int-2chan-td", "float-4chan-bu", "double-1chan-td", "byte-3chan-bu" }) {
      var intel = _Read($"tkimg-{name}.raw");
      var motorola = _Read($"motorola-{name}.raw");
      Assert.That(motorola.IsBigEndian, Is.True, name);
      Assert.That(TkImgRawFile.ToRawImage(motorola).PixelData, Is.EqualTo(TkImgRawFile.ToRawImage(intel).PixelData), name);
    }
  }

  // ------------------------------------------------------------------------------------------
  // The picture
  // ------------------------------------------------------------------------------------------

  [Test]
  [Category("Unit")]
  public void Bytes_AreShownAsTheyAre() {
    // Given TkImg's RGBA test image stored bottom-up, when it is drawn, then it is what TkImg shows with -map none.
    var picture = TkImgRawFile.ToRawImage(_Read("tkimg-byte-4chan-bu.raw"));
    var tkimg = _Expected().Single(static e => e is { Name: "tkimg-byte-4chan-bu.raw", Map: "none" });
    Assert.That(picture.Format, Is.EqualTo(PixelFormat.Rgba32));
    Assert.That(picture.PixelData, Is.EqualTo(tkimg.Rgba));
  }

  [Test]
  [Category("Unit")]
  public void Shorts_AreShownAsTheyAre() {
    var file = _Read("gradient-short-1chan.raw");
    var picture = TkImgRawFile.ToRawImage(file);
    Assert.That(picture.Format, Is.EqualTo(PixelFormat.Gray16));
    var words = picture.PixelData.Chunk(2).Select(static w => (ushort)(w[0] << 8 | w[1])).ToArray();
    Assert.That(words, Is.EqualTo(Enumerable.Range(0, 35).Select(static i => (ushort)(i * 1931 % 65536))));
  }

  [Test]
  [Category("Unit")]
  public void WholeAndFloatingPointNumbers_AreSpreadOverEachChannel() {
    // Given floats from -2.625 to 6 in two channels, stored bottom-up, when drawn, then each channel spans 0 to 65535.
    var file = _Read("gradient-float-2chan.raw");
    var picture = TkImgRawFile.ToRawImage(file);
    Assert.That(picture.Format, Is.EqualTo(PixelFormat.GrayAlpha32));
    var words = picture.PixelData.Chunk(2).Select(static w => w[0] << 8 | w[1]).ToArray();
    Assert.That(words.Where(static (_, i) => i % 2 == 0).Min(), Is.EqualTo(0));
    Assert.That(words.Where(static (_, i) => i % 2 == 0).Max(), Is.EqualTo(65535));
    Assert.That(words.Where(static (_, i) => i % 2 == 1).Max(), Is.EqualTo(65535));

    // The bottom row in the file is the top one of the picture: its first sample, -2.625, is the lowest grey.
    Assert.That(file.Sample(0, 3, 0), Is.EqualTo(-2.625));
    Assert.That(words[6 * 3], Is.EqualTo(0));
  }

  [Test]
  [Category("Unit")]
  public void ImageInfo_IsReadFromTheHeader() {
    var info = TkImgRawFile.ReadImageInfo(File.ReadAllBytes(_Fixture("tkimg-short-3chan-td.raw")));
    Assert.That(info, Is.EqualTo(new ImageInfo(6, 2, 48, "RGB")));
  }

  // ------------------------------------------------------------------------------------------
  // The header
  // ------------------------------------------------------------------------------------------

  private static byte[] _File(string header, int samples) => [.. Encoding.ASCII.GetBytes(header), .. new byte[samples]];

  private const string _GOOD = "Magic=RAW\nWidth=2\nHeight=1\nNumChan=1\nByteOrder=Intel\nScanOrder=TopDown\nPixelType=byte\n";

  [Test]
  [Category("Unit")]
  public void Header_IsReadAsSscanfReadsIt() {
    // Blanks after '=' are skipped, a number stops at what is not a digit, a word at a blank.
    var file = TkImgRawReader.FromBytes(_File("Magic= RAW  x\nWidth=  2px\nHeight=1\nNumChan=3\nByteOrder= Motorola\nScanOrder=BottomUp\nPixelType=short\n", 12));
    Assert.That((file.Width, file.Height, file.Channels, file.IsBigEndian, file.IsBottomUp, file.PixelType),
      Is.EqualTo((2, 1, 3, true, true, TkImgRawPixelType.Short)));
  }

  [TestCase("Magic=RAX\n", TestName = "Header_WrongMagic_IsRefused")]
  [TestCase("Magic=RAW                \n", TestName = "Header_LineOfTwentyCharacters_IsRefused")]
  [TestCase("Magic=RAW\nHeight=1\n", TestName = "Header_LinesOutOfOrder_AreRefused")]
  [Category("Unit")]
  public void Header_IsRefused(string start) {
    var data = _File(start + _GOOD[(_GOOD.IndexOf('\n') + 1)..], 2);
    Assert.Throws<InvalidDataException>(() => TkImgRawReader.FromBytes(data));
  }

  [TestCase("NumChan=1", "NumChan=5")]
  [TestCase("Width=2", "Width=0")]
  [TestCase("ByteOrder=Intel", "ByteOrder=intel")]
  [TestCase("ScanOrder=TopDown", "ScanOrder=Down")]
  [TestCase("PixelType=byte", "PixelType=long")]
  [Category("Unit")]
  public void Header_WithAValueTkImgRefuses_IsRefused(string good, string bad)
    => Assert.Throws<InvalidDataException>(() => TkImgRawReader.FromBytes(_File(_GOOD.Replace(good, bad), 40)));

  [Test]
  [Category("Unit")]
  public void TooFewSamples_AreRefused() {
    Assert.That(TkImgRawReader.FromBytes(_File(_GOOD, 2)).Samples, Has.Length.EqualTo(2));
    Assert.Throws<InvalidDataException>(() => TkImgRawReader.FromBytes(_File(_GOOD, 1)));
  }

  [Test]
  [Category("Unit")]
  public void OtherRawFiles_AreNotClaimed() {
    Assert.That(FormatRegistry.DetectFromBytes(_File("Magic=RAW is not this\n", 200)), Is.Not.EqualTo(ImageFormat.TkImgRaw));
    Assert.That(FormatRegistry.DetectFromBytes(new byte[300]), Is.Not.EqualTo(ImageFormat.TkImgRaw));
  }

  // ------------------------------------------------------------------------------------------
  // From pictures
  // ------------------------------------------------------------------------------------------

  private static RawImage _Picture(PixelFormat format, int bytesPerPixel) => new() {
    Width = 3, Height = 2, Format = format,
    PixelData = Enumerable.Range(0, 6 * bytesPerPixel).Select(static i => (byte)(i * 37 + 5)).ToArray(),
  };

  [TestCase(PixelFormat.Gray8, 1, 1, TkImgRawPixelType.Byte)]
  [TestCase(PixelFormat.GrayAlpha16, 2, 2, TkImgRawPixelType.Byte)]
  [TestCase(PixelFormat.Rgb24, 3, 3, TkImgRawPixelType.Byte)]
  [TestCase(PixelFormat.Rgba32, 4, 4, TkImgRawPixelType.Byte)]
  [TestCase(PixelFormat.Gray16, 2, 1, TkImgRawPixelType.Short)]
  [TestCase(PixelFormat.Rgba64, 8, 4, TkImgRawPixelType.Short)]
  [Category("Unit")]
  public void Pictures_KeepTheirChannelsAndDepth(PixelFormat format, int bytesPerPixel, int channels, TkImgRawPixelType type) {
    // Given a picture, when it is written and read back, then it is the same picture.
    var picture = _Picture(format, bytesPerPixel);
    var file = TkImgRawFile.FromRawImage(picture);
    Assert.That((file.Channels, file.PixelType), Is.EqualTo((channels, type)));
    var again = TkImgRawFile.ToRawImage(TkImgRawReader.FromBytes(TkImgRawWriter.ToBytes(file)));
    Assert.That(again.Format, Is.EqualTo(format));
    Assert.That(again.PixelData, Is.EqualTo(picture.PixelData));
  }

  [Test]
  [Category("Unit")]
  public void FloatingPointPictures_KeepTheirNumbers() {
    float[] values = [-1.5f, 0, 0.25f, 1, 2.5f, 100];
    var picture = new RawImage {
      Width = 3, Height = 2, Format = PixelFormat.GrayF32,
      PixelData = values.SelectMany(static v => BitConverter.GetBytes(v)).ToArray(),
    };
    var file = TkImgRawReader.FromBytes(TkImgRawWriter.ToBytes(TkImgRawFile.FromRawImage(picture)));
    Assert.That(file.PixelType, Is.EqualTo(TkImgRawPixelType.Float));
    Assert.That(Enumerable.Range(0, 6).Select(i => file.Sample(i % 3, i / 3, 0)), Is.EqualTo(values.Select(static v => (double)v)));
  }

  [Test]
  [Category("Unit")]
  public void Writer_PadsTheHeaderAsTkImgDoes() {
    var bytes = TkImgRawWriter.ToBytes(new() { Width = 1, Height = 1, Samples = [9] });
    Assert.That(Encoding.ASCII.GetString(bytes, 0, 140), Is.EqualTo(string.Concat(
      new[] { "Magic=RAW", "Width=1", "Height=1", "NumChan=1", "ByteOrder=Intel", "ScanOrder=TopDown", "PixelType=byte" }.Select(static l => l.PadRight(19) + "\n"))));
    Assert.That(bytes[140], Is.EqualTo(9));
  }

  [Test]
  [Category("Unit")]
  public void Sample_ReadsBigEndianWholeNumbers() {
    var file = new TkImgRawFile { Width = 1, Height = 1, PixelType = TkImgRawPixelType.Int, IsBigEndian = true, Samples = [0x80, 0, 0, 1] };
    Assert.That(file.Sample(0, 0, 0), Is.EqualTo(2147483649.0));
    Assert.That(BinaryPrimitives.ReadUInt16BigEndian(TkImgRawFile.ToRawImage(file).PixelData), Is.EqualTo(0));
  }
}
