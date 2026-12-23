using System;
using System.IO;
using System.Linq;
using System.Text;
using FileFormat.Core;
using FileFormat.PgmYuv;
using Hawkynt.FileFormats.Images.Tests;

namespace FileFormat.PgmYuv.Tests;

[TestFixture]
public sealed class PgmYuvTests {

  /// <summary>A 4 x 2 picture by hand: eight luma bytes, then one row of two Cb and two Cr.</summary>
  private static byte[] _FourByTwo() {
    var header = Encoding.ASCII.GetBytes("P5\n4 3\n255\n");
    byte[] samples = [10, 20, 30, 40, 50, 60, 70, 80, 100, 101, 200, 201];
    return [.. header, .. samples];
  }

  [Test]
  [Category("Unit")]
  public void HeaderHeight_IsThreeHalvesOfThePicture() {
    var file = PgmYuvReader.FromBytes(_FourByTwo());

    Assert.Multiple(() => {
      Assert.That(file.Width, Is.EqualTo(4));
      Assert.That(file.Height, Is.EqualTo(2));
      Assert.That(file.MaxValue, Is.EqualTo(255));
      Assert.That(file.Y, Is.EqualTo(new ushort[] { 10, 20, 30, 40, 50, 60, 70, 80 }));
      Assert.That(file.U, Is.EqualTo(new ushort[] { 100, 101 }));
      Assert.That(file.V, Is.EqualTo(new ushort[] { 200, 201 }));
    });
  }

  [Test]
  [Category("Unit")]
  public void EightBit_ComesOutAsYuv420P8LimitedBt601() {
    var raw = PgmYuvFile.ToRawImage(PgmYuvReader.FromBytes(_FourByTwo()));

    Assert.Multiple(() => {
      Assert.That(raw.Format, Is.EqualTo(PixelFormat.Yuv420P8));
      Assert.That(raw.PixelData, Is.EqualTo(new byte[] { 10, 20, 30, 40, 50, 60, 70, 80, 100, 101, 200, 201 }));
      Assert.That(raw.ColorInfo?.Range, Is.EqualTo(RawColorRange.Limited));
      Assert.That(raw.ColorInfo?.Matrix, Is.EqualTo(RawMatrixCoefficients.Bt601));
    });
  }

  [Test]
  [Category("Unit")]
  public void SixteenBit_IsBigEndianAndRescaledTheWayFfmpegDoes() {
    // Maximum 4095: FFmpeg picks yuv420p16 and rescales with (v * f + 16384) >> 15,
    // f = (65535 * 32768 + 4095 / 2) / 4095 = 524415.
    var header = Encoding.ASCII.GetBytes("P5\n2 3\n4095\n");
    byte[] samples = [0x0F, 0xFF, 0x00, 0x00, 0x08, 0x00, 0x00, 0x01, 0x00, 0x10, 0x00, 0x20];
    var file = PgmYuvReader.FromBytes([.. header, .. samples]);
    var raw = PgmYuvFile.ToRawImage(file);

    Assert.Multiple(() => {
      Assert.That(file.Y, Is.EqualTo(new ushort[] { 4095, 0, 2048, 1 }));
      Assert.That(file.U, Is.EqualTo(new ushort[] { 16 }));
      Assert.That(file.V, Is.EqualTo(new ushort[] { 32 }));
      Assert.That(raw.Format, Is.EqualTo(PixelFormat.Yuv420P16));
      // 4095 -> 65535, 0 -> 0, 2048 -> 32776, 1 -> 16, 16 -> 256, 32 -> 512 (little-endian ushorts).
      Assert.That(raw.PixelData, Is.EqualTo(new byte[] { 0xFF, 0xFF, 0, 0, 0x08, 0x80, 16, 0, 0, 1, 0, 2 }));
    });
  }

  [TestCase(511, PixelFormat.Yuv420P9)]
  [TestCase(1023, PixelFormat.Yuv420P10)]
  [TestCase(65535, PixelFormat.Yuv420P16)]
  [TestCase(200, PixelFormat.Yuv420P8)]
  [Category("Unit")]
  public void MaximumChoosesTheDepth(int maxValue, PixelFormat expected) {
    var file = new PgmYuvFile { Width = 2, Height = 2, MaxValue = maxValue, Y = [1, 2, 3, 4], U = [5], V = [6] };
    var raw = PgmYuvFile.ToRawImage(file);

    Assert.That(raw.Format, Is.EqualTo(expected));
    Assert.That(raw.HasEnoughPixelData, Is.True);
  }

  [TestCase(255)]
  [TestCase(1023)]
  [TestCase(65535)]
  [Category("Unit")]
  public void RoundTrip_KeepsEverySample(int maxValue) {
    var random = new Random(maxValue);
    ushort[] Plane(int n) {
      var p = new ushort[n];
      for (var i = 0; i < n; ++i)
        p[i] = (ushort)random.Next(maxValue + 1);
      return p;
    }

    var original = new PgmYuvFile { Width = 10, Height = 6, MaxValue = maxValue, Y = Plane(60), U = Plane(15), V = Plane(15) };
    var back = PgmYuvReader.FromBytes(PgmYuvWriter.ToBytes(original));

    Assert.Multiple(() => {
      Assert.That(back.Width, Is.EqualTo(10));
      Assert.That(back.Height, Is.EqualTo(6));
      Assert.That(back.MaxValue, Is.EqualTo(maxValue));
      Assert.That(back.Y, Is.EqualTo(original.Y));
      Assert.That(back.U, Is.EqualTo(original.U));
      Assert.That(back.V, Is.EqualTo(original.V));
    });
  }

  [Test]
  [Category("Unit")]
  public void Writer_HeaderIsFfmpegs() {
    var file = new PgmYuvFile { Width = 2, Height = 2, MaxValue = 255, Y = [1, 2, 3, 4], U = [5], V = [6] };
    var bytes = PgmYuvWriter.ToBytes(file);

    Assert.That(bytes, Is.EqualTo(Encoding.ASCII.GetBytes("P5\n2 3\n255\n").Concat(new byte[] { 1, 2, 3, 4, 5, 6 })));
  }

  [Test]
  [Category("Unit")]
  public void FromRawImage_NativeYuvIsKept() {
    var raw = new RawImage { Width = 2, Height = 2, Format = PixelFormat.Yuv420P8, PixelData = [16, 50, 100, 235, 90, 240] };
    var file = PgmYuvFile.FromRawImage(raw);

    Assert.That(PgmYuvFile.ToRawImage(file).PixelData, Is.EqualTo(raw.PixelData));
  }

  [Test]
  [Category("Unit")]
  public void FromRawImage_RgbGoesThroughLimitedBt601() {
    // White, black, pure red and pure blue: Y 235, 16, 81, 41 under BT.601 at limited range.
    var raw = new RawImage { Width = 2, Height = 2, Format = PixelFormat.Rgb24, PixelData = [255, 255, 255, 0, 0, 0, 255, 0, 0, 0, 0, 255] };
    var file = PgmYuvFile.FromRawImage(raw);

    Assert.Multiple(() => {
      Assert.That(file.Y, Is.EqualTo(new ushort[] { 235, 16, 81, 41 }));
      // Mean colour (127.5, 63.75, 127.5): U = 128 + 4730.5 / 255, V = 128 + 5978.8 / 255.
      Assert.That(file.U[0], Is.EqualTo(147));
      Assert.That(file.V[0], Is.EqualTo(151));
    });
  }

  [Test]
  [Category("Unit")]
  public void FromRawImage_OddSizeIsRefused()
    => Assert.Throws<ArgumentException>(() => PgmYuvFile.FromRawImage(new RawImage { Width = 3, Height = 2, Format = PixelFormat.Rgb24, PixelData = new byte[18] }));

  [TestCase("P5\n3 3\n255\n", TestName = "OddWidth")]
  [TestCase("P5\n4 4\n255\n", TestName = "HeightNotThreeHalves")]
  [TestCase("P5\n4 3\n0\n", TestName = "ZeroMaximum")]
  [TestCase("P5\n4 3\n70000\n", TestName = "MaximumTooLarge")]
  [TestCase("P6\n4 3\n255\n", TestName = "ColourPpm")]
  [TestCase("P2\n4 3\n255\n", TestName = "AsciiPgm")]
  [TestCase("P5\n99999999999 3\n255\n", TestName = "WidthOverflows")]
  [TestCase("GIF89a", TestName = "Foreign")]
  [Category("Unit")]
  public void MalformedHeadersAreRefused(string header) {
    var data = Encoding.ASCII.GetBytes(header).Concat(new byte[64]).ToArray();
    Assert.Throws<InvalidDataException>(() => PgmYuvReader.FromBytes(data));
  }

  [Test]
  [Category("Unit")]
  public void TruncatedSamplesAreRefused() {
    var data = _FourByTwo();
    Assert.Throws<InvalidDataException>(() => PgmYuvReader.FromBytes(data[..^1]));
  }

  [Test]
  [Category("Unit")]
  public void AbsurdSizeIsRefusedBeforeAllocating() {
    var data = Encoding.ASCII.GetBytes("P5\n60000 90000\n65535\n").Concat(new byte[16]).ToArray();
    Assert.Throws<InvalidDataException>(() => PgmYuvReader.FromBytes(data));
  }

  [Test]
  [Category("Unit")]
  public void NeverClaimsAPgmBySignature() {
    var data = _FourByTwo();
    Assert.That(Hawkynt.FileFormats.Images.FormatRegistry.DetectFromBytes(data), Is.Not.EqualTo(Hawkynt.FileFormats.Images.ImageFormat.PgmYuv));
  }

  /// <summary>FFmpeg writes a test card as PGMYUV and as raw yuv420p; the planes read here must be its planes.</summary>
  [TestCase("yuv420p", "yuv420p", 1)]
  [TestCase("yuv420p16be", "yuv420p16le", 2)]
  [Category("Integration")]
  public void Ffmpeg_WrittenFile_ReadsAsItsOwnPlanes(string writeFormat, string rawFormat, int bytes) {
    var scratch = Directory.CreateTempSubdirectory("pgmyuv");
    try {
      var picture = Path.Combine(scratch.FullName, "t.pgmyuv");
      var planes = Path.Combine(scratch.FullName, "t.yuv");
      _Run($"-v error -y -f lavfi -i testsrc=s=64x48 -frames:v 1 -pix_fmt {writeFormat} \"{picture}\"");
      _Run($"-v error -y -i \"{picture}\" -f rawvideo -pix_fmt {rawFormat} \"{planes}\"");

      var raw = PgmYuvFile.ToRawImage(PgmYuvReader.FromFile(new FileInfo(picture)));
      Assert.That(raw.PixelData, Has.Length.EqualTo(64 * 48 * 3 / 2 * bytes));
      Assert.That(raw.PixelData, Is.EqualTo(File.ReadAllBytes(planes)));
    } finally {
      scratch.Delete(true);
    }
  }

  /// <summary>A file written here must decode in FFmpeg to the planes it was written from.</summary>
  [Test]
  [Category("Integration")]
  public void Ffmpeg_ReadsWhatIsWrittenHere() {
    var scratch = Directory.CreateTempSubdirectory("pgmyuv");
    try {
      var random = new Random(7);
      var y = new ushort[16 * 8];
      var u = new ushort[32];
      var v = new ushort[32];
      for (var i = 0; i < y.Length; ++i)
        y[i] = (ushort)random.Next(256);
      for (var i = 0; i < u.Length; ++i) {
        u[i] = (ushort)random.Next(256);
        v[i] = (ushort)random.Next(256);
      }

      var picture = Path.Combine(scratch.FullName, "w.pgmyuv");
      var planes = Path.Combine(scratch.FullName, "w.yuv");
      File.WriteAllBytes(picture, PgmYuvWriter.ToBytes(new PgmYuvFile { Width = 16, Height = 8, MaxValue = 255, Y = y, U = u, V = v }));
      _Run($"-v error -y -i \"{picture}\" -f rawvideo -pix_fmt yuv420p \"{planes}\"");

      var expected = new byte[y.Length + 64];
      for (var i = 0; i < y.Length; ++i)
        expected[i] = (byte)y[i];
      for (var i = 0; i < 32; ++i) {
        expected[y.Length + i] = (byte)u[i];
        expected[y.Length + 32 + i] = (byte)v[i];
      }

      Assert.That(File.ReadAllBytes(planes), Is.EqualTo(expected));
    } finally {
      scratch.Delete(true);
    }
  }

  private static void _Run(string arguments) {
    using var process = ExternalTool.StartOrIgnore("ffmpeg", arguments);
    process.StandardOutput.ReadToEnd();
    var error = process.StandardError.ReadToEnd();
    process.WaitForExit();
    if (process.ExitCode != 0)
      Assert.Ignore($"ffmpeg could not run: {error}");
  }
}
