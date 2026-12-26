using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;

namespace FileFormat.Xisf.Tests;

/// <summary>Compares this reader with the xisf Python package on public XISF samples, which are not committed.</summary>
/// <remarks>
/// Expected values captured with xisf 1.0.1 (sergio-dr, CPython 3.11, numpy 2.4): <c>read_image(0)</c>,
/// channels last, little-endian, hashed with SHA-256. The files are the NGC3372 set of the nebulosa
/// samples and libXISF's test files (<c>test.xisf</c>, <c>test_lz4.xisf</c>,
/// <c>subblock-lz4hc-sh.xisf</c>, <c>bigendian.xisf</c>, <c>littleendian.xisf</c>). xisf cannot read
/// the last two; they are held to agree with each other. Point <c>XISF_CORPUS</c> at the folder.
/// </remarks>
[TestFixture]
[Explicit("Needs public XISF samples; set XISF_CORPUS.")]
[Category("Conformance")]
public sealed class XisfCorpusTests {

  private static string? _Path(string name) {
    var root = Environment.GetEnvironmentVariable("XISF_CORPUS");
    var path = string.IsNullOrEmpty(root) ? null : Path.Combine(root, name);
    return path != null && File.Exists(path) ? path : null;
  }

  /// <summary>The first image's samples, channels last, little-endian.</summary>
  private static byte[] _ChannelsLast(XisfImage image) {
    if (image.PixelStorage == XisfPixelStorage.Normal || image.Channels == 1)
      return image.Samples;

    var size = image.SampleSize;
    var pixels = image.Samples.Length / size / image.Channels;
    var output = new byte[image.Samples.Length];
    for (var c = 0; c < image.Channels; ++c)
      for (var p = 0; p < pixels; ++p)
        image.Samples.AsSpan((c * pixels + p) * size, size).CopyTo(output.AsSpan((p * image.Channels + c) * size));
    return output;
  }

  [TestCase("NGC3372-16.1.xisf", "1037x706x1", "3a7e8e92ffec64ad6b9a7f7127cfb556aa60e34752028c92b067a78fcef99de5")]
  [TestCase("NGC3372-16.3.xisf", "1037x706x3", "9eb76c8b0492107dff7b0ab827737f711a437ba60abd5b75b59603d7c4ba1514")]
  [TestCase("NGC3372-32.1.xisf", "1037x706x1", "8d53d365c32e9cf1e3a300814e33eeaf0de8db90c8063bba86c3fb526f8fc801")]
  [TestCase("NGC3372--32.3.xisf", "1037x706x3", "3b6e78717b16a3237babfe915b07ae39eda4530d62ff47dce8cb6095da155f36")]
  [TestCase("NGC3372--64.1.xisf", "1037x706x1", "fa1cc6cca3a15d8d1f24f475ab100bf8c2d524aee66ceb111b63bd662035781e")]
  [TestCase("NGC3372-8.1.xisf", "1037x706x1", "0e6e1166e9ff059b5434b3e90b9ed66b36d1a9faecdf093594d02fd39a57b3d2")]
  [TestCase("NGC3372-lz4-16.1.xisf", "1037x706x1", "3a7e8e92ffec64ad6b9a7f7127cfb556aa60e34752028c92b067a78fcef99de5")]
  [TestCase("NGC3372-lz4hc+sh-16.1.xisf", "1037x706x1", "3a7e8e92ffec64ad6b9a7f7127cfb556aa60e34752028c92b067a78fcef99de5")]
  [TestCase("NGC3372-zlib-16.1.xisf", "1037x706x1", "3a7e8e92ffec64ad6b9a7f7127cfb556aa60e34752028c92b067a78fcef99de5")]
  [TestCase("NGC3372-zstd+sh-16.1.xisf", "1037x706x1", "3a7e8e92ffec64ad6b9a7f7127cfb556aa60e34752028c92b067a78fcef99de5")]
  [TestCase("subblock-lz4hc-sh.xisf", "1449x1449x1", "f578d58d8ccf2509e7062751c947f377a59717ed1f87050fb8fd6b4c2d63a0b2")]
  [TestCase("test_lz4.xisf", "8x10x1", "a851db3d740c450356ce81711c8ec0b6b731e4ee245c07a4b306da80d3a0e2df")]
  [TestCase("test.xisf", "8x10x1", "a851db3d740c450356ce81711c8ec0b6b731e4ee245c07a4b306da80d3a0e2df")]
  public void SampleMatchesXisfPackage(string name, string geometry, string sha256) {
    var path = _Path(name) ?? throw new IgnoreException($"Set XISF_CORPUS to a folder holding {name}.");
    var image = XisfReader.FromFile(new FileInfo(path)).Images[0];
    Assert.That($"{image.Width}x{image.Height}x{image.Channels}", Is.EqualTo(geometry));
    Assert.That(Convert.ToHexStringLower(SHA256.HashData(_ChannelsLast(image))), Is.EqualTo(sha256));
    Assert.That(() => XisfFile.ToRawImage(XisfReader.FromFile(new FileInfo(path))), Throws.Nothing);
  }

  [Test]
  public void ByteOrdersAgree() {
    var big = _Path("bigendian.xisf");
    var little = _Path("littleendian.xisf");
    if (big == null || little == null)
      Assert.Ignore("Set XISF_CORPUS to a folder holding libXISF's bigendian.xisf and littleendian.xisf.");

    var a = XisfReader.FromFile(new FileInfo(big)).Images;
    var b = XisfReader.FromFile(new FileInfo(little)).Images;
    Assert.That(a[0].WasBigEndian, Is.True);
    Assert.That(a.Select(static i => i.Samples), Is.EqualTo(b.Select(static i => i.Samples)));
  }
}
