using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using FileFormat.Core;
using Hawkynt.FileFormats.Images;

namespace FileFormat.StarCraftGrp.Tests;

[TestFixture]
public sealed class StarCraftGrpTests {

  // Row encodings from PyMS's own unit tests (PyMS/Tests/GRP/test_rle_compress_line.py, MIT).
  private static IEnumerable<TestCaseData> _PyMsLines() {
    yield return new(new byte[] { 0, 0, 0, 0, 1, 1, 1, 1, 2, 3, 4, 5 }, "84 44 01 04 02 03 04 05");
    yield return new(new byte[] { 1, 1, 1, 1, 0, 0, 0, 0, 2, 3, 4, 5 }, "44 01 84 04 02 03 04 05");
    yield return new(new byte[] { 2, 3, 4, 5, 0, 0, 0, 0, 1, 1, 1, 1 }, "04 02 03 04 05 84 44 01");
    yield return new(new byte[] { 0, 0, 0, 0, 2, 3, 4, 5, 1, 1, 1, 1 }, "84 04 02 03 04 05 44 01");
    yield return new(new byte[] { 1, 1, 1, 1, 2, 3, 4, 5, 0, 0, 0, 0 }, "44 01 04 02 03 04 05 84");
    yield return new(new byte[] { 2, 3, 4, 5, 1, 1, 1, 1, 0, 0, 0, 0 }, "04 02 03 04 05 44 01 84");
    yield return new(new byte[] { 1, 2, 3, 3, 4, 5, 6, 6, 6, 7, 8 }, "06 01 02 03 03 04 05 43 06 02 07 08");
    yield return new(new byte[] { 1, 1, 1, 2, 2 }, "43 01 42 02");
    yield return new(new byte[] { 1, 2, 3, 3 }, "04 01 02 03 03");
    yield return new(new byte[] { 0, 1, 2, 3, 3, 4, 5, 6, 6, 6, 0, 0, 0, 7, 7, 7, 8, 9, 10, 10, 0, 11, 12, 13, 0, 14, 15 },
      "81 06 01 02 03 03 04 05 43 06 83 43 07 04 08 09 0A 0A 81 03 0B 0C 0D 81 02 0E 0F");
  }

  [TestCaseSource(nameof(_PyMsLines))]
  [Category("Unit")]
  public void CompressLine_MatchesPyMs(byte[] line, string hex) {
    var output = new List<byte>();
    StarCraftGrpWriter.CompressLine(line, 0, output);
    var expected = Convert.FromHexString(hex.Replace(" ", ""));
    Assert.That(output.ToArray(), Is.EqualTo(expected));
    var back = new byte[line.Length];
    Assert.That(StarCraftGrpReader.DecompressLine(expected, back), Is.True);
    Assert.That(back, Is.EqualTo(line));
  }

  // The frames of the oracle files, built by the same formula in the PyMS script that wrote them.
  private const int _W = 140;
  private const int _H = 6;

  private static byte[] _Canvas(int n) {
    var img = new byte[_W * _H];
    for (var y = 1; y < _H - 1; ++y)
      for (var x = 2 + n; x < _W - 3; ++x) {
        int v;
        if (n == 1 && y == 2) v = 7;
        else if ((x + y) % 9 == 0) v = 0;
        else if (x / 3 % 4 == 1) v = 5 + n;
        else if (x % 7 < 2) v = 11;
        else v = (x * 13 + y * 7 + n) % 250 + 1;
        img[y * _W + x] = (byte)v;
      }

    if (n == 1)
      img.AsSpan(1 * _W, _W).CopyTo(img.AsSpan(3 * _W));

    return img;
  }

  private static StarCraftGrpFile _Sheet(bool uncompressed) => new() {
    Width = _W,
    Height = _H,
    Uncompressed = uncompressed,
    Frames = [.. new[] { 0, 1, 0 }.Select(n => StarCraftGrpWriter.Crop(_Canvas(n), _W, _H))],
  };

  /// <summary>SHA-256 and length of the files PyMS (poiuyqwert/PyMS, GRP.save) wrote for these frames.</summary>
  [TestCase(false, 935, "ab95c6b11512d3c3d93d488ce4a0eaa2a924ae247d3b702833cf63381d0f86e3")]
  [TestCase(true, 1106, "d28d849b9e08b9f783453c1ed38e507cc264f9ca298f38a644ac52adf21de18c")]
  [Category("Unit")]
  public void Writer_IsByteIdenticalToPyMs(bool uncompressed, int length, string sha256) {
    var bytes = StarCraftGrpWriter.ToBytes(_Sheet(uncompressed));
    Assert.That(bytes.Length, Is.EqualTo(length));
    Assert.That(Convert.ToHexStringLower(SHA256.HashData(bytes)), Is.EqualTo(sha256));
  }

  [TestCase(false)]
  [TestCase(true)]
  [Category("Unit")]
  public void Reader_RecoversEveryFrameOnItsCanvas(bool uncompressed) {
    var file = StarCraftGrpReader.FromSpan(StarCraftGrpWriter.ToBytes(_Sheet(uncompressed)));
    Assert.Multiple(() => {
      Assert.That((file.Width, file.Height, file.Uncompressed), Is.EqualTo((_W, _H, uncompressed)));
      Assert.That(StarCraftGrpFile.ImageCount(file), Is.EqualTo(3));
      for (var i = 0; i < 3; ++i) {
        var raw = StarCraftGrpFile.ToRawImage(file, i);
        Assert.That(raw.PixelData, Is.EqualTo(_Canvas(i == 1 ? 1 : 0)), $"frame {i}");
      }
    });
  }

  [Test]
  [Category("Unit")]
  public void Header_AndFrameTable_AreParsed() {
    // 1 frame, 4x3 canvas, box at (1,1) 2x1, data at 14: one row offset, then a 2-pixel literal.
    byte[] data = [1, 0, 4, 0, 3, 0, 1, 1, 2, 1, 14, 0, 0, 0, 2, 0, 2, 9, 8];
    var file = StarCraftGrpReader.FromSpan(data);
    var frame = file.Frames[0];
    Assert.That((frame.X, frame.Y, frame.Width, frame.Height), Is.EqualTo((1, 1, 2, 1)));
    Assert.That(StarCraftGrpFile.ToRawImage(file).PixelData, Is.EqualTo(new byte[] { 0, 0, 0, 0, 0, 9, 8, 0, 0, 0, 0, 0 }));
    var info = StarCraftGrpFile.ReadImageInfo(data);
    Assert.That((info!.Value.Width, info.Value.Height, info.Value.FrameCount), Is.EqualTo((4, 3, 1)));
  }

  [Test]
  [Category("Unit")]
  public void EmptyFrame_IsKept() {
    var sheet = new StarCraftGrpFile { Width = 3, Height = 2, Frames = [StarCraftGrpWriter.Crop(new byte[6], 3, 2)] };
    var back = StarCraftGrpReader.FromSpan(StarCraftGrpWriter.ToBytes(sheet));
    Assert.That(back.Frames[0].Width, Is.Zero);
    Assert.That(StarCraftGrpFile.ToRawImage(back).PixelData, Is.All.Zero);
  }

  [Test]
  [Category("Unit")]
  public void IndexZero_IsTransparent() {
    var raw = StarCraftGrpFile.ToRawImage(StarCraftGrpReader.FromSpan(StarCraftGrpWriter.ToBytes(_Sheet(false))));
    Assert.That(raw.AlphaTable![0], Is.Zero);
    Assert.That(raw.AlphaTable[1], Is.EqualTo(255));
  }

  [TestCase(0, 4, 4)]
  [TestCase(2401, 4, 4)]
  [TestCase(1, 0, 4)]
  [TestCase(1, 257, 4)]
  [TestCase(1, 4, 300)]
  [Category("Unit")]
  public void ImplausibleHeader_IsRefused(int frames, int width, int height) {
    var data = new byte[64];
    BitConverter.TryWriteBytes(data.AsSpan(0), (ushort)frames);
    BitConverter.TryWriteBytes(data.AsSpan(2), (ushort)width);
    BitConverter.TryWriteBytes(data.AsSpan(4), (ushort)height);
    Assert.Throws<InvalidDataException>(() => StarCraftGrpReader.FromSpan(data));
    Assert.That(StarCraftGrpReader.IsValid(data), Is.False);
  }

  [Test]
  [Category("Unit")]
  public void Truncated_IsRefused() {
    var bytes = StarCraftGrpWriter.ToBytes(_Sheet(false));
    foreach (var length in (int[])[0, 5, 13, 30, 200, 600])
      Assert.Throws<InvalidDataException>(() => StarCraftGrpReader.FromSpan(bytes.AsSpan(0, length)), $"length {length}");
  }

  [Test]
  [Category("Unit")]
  public void FrameTablePastTheEnd_IsRefusedBeforeAllocating() {
    byte[] data = [0x60, 0x09, 0, 1, 0, 1, 0, 0, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF];
    var before = GC.GetAllocatedBytesForCurrentThread();
    Assert.Throws<InvalidDataException>(() => StarCraftGrpReader.FromSpan(data));
    Assert.That(GC.GetAllocatedBytesForCurrentThread() - before, Is.LessThan(1 << 20));
  }

  [Test]
  [Category("Integration")]
  public void RawImage_RoundTripsWithCompanionPalette() {
    var bgra = new byte[6 * 4 * 4];
    for (var i = 0; i < 24; ++i) {
      bgra[i * 4] = (byte)(i * 10);
      bgra[i * 4 + 1] = (byte)(i * 3);
      bgra[i * 4 + 2] = (byte)(255 - i * 10);
      bgra[i * 4 + 3] = i < 6 ? (byte)0 : (byte)255;
    }

    var image = new RawImage { Width = 6, Height = 4, Format = PixelFormat.Bgra32, PixelData = bgra };
    var root = Directory.CreateTempSubdirectory("grp");
    try {
      var target = new FileInfo(Path.Combine(root.FullName, "unit.grp"));
      FormatIO.WriteToFile<StarCraftGrpFile>(image, target);
      var back = StarCraftGrpReader.FromFile(target);
      Assert.That(back.Frames[0].Y, Is.EqualTo(1), "the transparent first row is outside the box");
      var raw = StarCraftGrpFile.ToRawImage(back).ToBgra32();
      Assert.That(raw, Is.EqualTo(bgra.Select((b, i) => i < 24 ? (byte)0 : b).ToArray()));
    } finally {
      root.Delete(true);
    }
  }

  [Test]
  [Category("Integration")]
  public void SharedExtension_TellsGrpFromMsxScreen2() {
    var root = Directory.CreateTempSubdirectory("grp");
    try {
      var grp = new FileInfo(Path.Combine(root.FullName, "unit.grp"));
      File.WriteAllBytes(grp.FullName, StarCraftGrpWriter.ToBytes(_Sheet(false)));
      Assert.That(FormatRegistry.DetectFromFile(grp), Is.EqualTo(ImageFormat.StarCraftGrp));

      var msx = new FileInfo(Path.Combine(root.FullName, "screen.grp"));
      var vram = new byte[7 + 14336];
      vram[0] = 0xFE;
      vram[3] = 0xFF;
      vram[4] = 0x37;
      for (var i = 7; i < vram.Length; ++i)
        vram[i] = (byte)(i * 31);
      File.WriteAllBytes(msx.FullName, vram);
      Assert.That(FormatRegistry.DetectFromFile(msx), Is.Not.EqualTo(ImageFormat.StarCraftGrp));
    } finally {
      root.Delete(true);
    }
  }
}
