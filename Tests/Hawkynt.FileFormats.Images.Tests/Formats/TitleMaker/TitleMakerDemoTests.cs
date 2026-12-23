using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;

namespace FileFormat.TitleMaker.Tests;

/// <summary>The original DEMO.EXE from Oxford Computer Journals' TITLEMAK.ZIP (1991), where it is on the machine.</summary>
/// <remarks>
/// The shareware executable cannot be committed, so the test reads it from <c>TITLEMAKER_DEMO</c> and is ignored
/// without it. The expected values were captured by decoding each display with Pillow 13
/// (<c>Tools/parity/titlemaker_oracle.py</c>): geometry, the SHA-256 of the palette indices row by row, and the
/// palette. DEMO.EXE itself has SHA-256 bfcf5470…f18d32 and is 73,626 bytes.
/// </remarks>
[TestFixture]
[Category("Oracle")]
public sealed class TitleMakerDemoTests {

  private static readonly (int Width, int Height, string Pixels, string Palette)[] _Pillow = [
    (640, 480, "fec93f2faeadc8a545ceaaccfcf108df2450cb530fc31a1772e32aaf5e483779", "000000ffffffff0000ff8000ffff0080ff0000ff0000ff8000ffff0080ff0000ff8000ffff00ffff0080555555aaaaaa"),
    (640, 350, "378b7facfee4e1ff4379460e5c20092b09c4195c725b05c1229531c78333cc63", "000000ffffffff0000ff8000ffff0080ff0000ff0000ff8000ffff0080ff0000ff8000ffff00ffff0080555555aaaaaa"),
    (640, 200, "121bd821acc45c1b94c47072f92357c2c9d21fc726c55012503b31c5ff0ea82c", "000000ffffff"),
    (640, 350, "9210f8bc56eb9702fbd41cd57b08d04bbd16f2c6a84bbd935812d74aaf7f2aef", "000000ffffff"),
  ];

  [Test]
  public void DemoExe_DecodesLikePillow_AndWritesBackIdentically() {
    var path = Environment.GetEnvironmentVariable("TITLEMAKER_DEMO");
    if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
      Assert.Ignore("set TITLEMAKER_DEMO to DEMO.EXE from TITLEMAK.ZIP");

    var data = File.ReadAllBytes(path!);
    var file = TitleMakerReader.FromBytes(data);

    Assert.That(file.Stub.Length, Is.EqualTo(31521), "TITLEMAK.BIN is the stub");
    for (var i = 0; i < 4; ++i) {
      var image = TitleMakerFile.ToRawImage(file, i);
      var expected = _Pillow[i];
      Assert.That((image.Width, image.Height), Is.EqualTo((expected.Width, expected.Height)), $"display {i}");
      Assert.That(Convert.ToHexString(SHA256.HashData(image.PixelData)).ToLowerInvariant(), Is.EqualTo(expected.Pixels), $"display {i}");
      Assert.That(Convert.ToHexString(image.Palette!.AsSpan(0, image.PaletteCount * 3)).ToLowerInvariant(), Is.EqualTo(expected.Palette), $"display {i}");
    }

    Assert.That(TitleMakerWriter.ToBytes(file), Is.EqualTo(data));
    Assert.That(TitleMakerFile.ReadImageInfo(data)!.Value.BitsPerPixel, Is.EqualTo(4));
  }
}
