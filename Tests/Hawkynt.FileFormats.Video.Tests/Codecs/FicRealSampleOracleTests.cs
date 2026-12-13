using System;
using System.IO;
using System.Linq;
using FileFormat.Avi.Tests;
using FileFormat.Core;
using Hawkynt.FileFormats.Video.Tests;

namespace FileFormat.Codecs.Tests;

/// <summary>Compares FIC's native YUV samples, including the default cursor overlay.</summary>
[TestFixture]
[Category("Conformance")]
[Category("ExternalTool")]
public sealed class FicRealSampleOracleTests {

  [TestCase(true)]
  [TestCase(false)]
  public void ConstructedCoefficientsAndSkippedPictureMatchFFmpeg(bool highQuality) {
    FFmpegOracle.RequireAvailable();

    static string Golomb(int value) {
      var binary = Convert.ToString((value > 0 ? 2 * value - 1 : -2 * value) + 1, 2);
      return new string('0', binary.Length - 1) + binary;
    }

    var bits = "00000010" + Golomb(1024) + Golomb(-16);
    for (var block = 1; block < 6; ++block)
      bits += "00000001" + Golomb(1024);
    bits = bits.PadRight((bits.Length + 7) & ~7, '0');

    var intra = new byte[31 + bits.Length / 8];
    new byte[] { 0, 0, 1, 70, 73, 67, 86 }.CopyTo(intra, 0);
    intra[13] = 1;
    intra[23] = highQuality ? (byte)1 : (byte)0;
    for (var i = 0; i < bits.Length / 8; ++i)
      intra[31 + i] = Convert.ToByte(bits.Substring(i * 8, 8), 2);

    var skipped = intra[..33];
    skipped[31] = 0xFC;
    skipped[32] = 0;
    var path = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName() + ".avi");
    try {
      File.WriteAllBytes(path, AviTestContainer.Build("FICV", 16, 16, 24, [intra, skipped]));
      var stream = new MediaStreamInfo {
        Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("FICV"), Width = 16, Height = 16,
      };
      var decoder = FicVideoDecoder.Create(stream);
      Assert.That(decoder.TryDecode(new(0, intra), out var first), Is.True);
      Assert.That(decoder.TryDecode(new(0, skipped), out var second), Is.True);

      var (decoded, detail, pictures) = FFmpegOracle.TryDecodePicturesAs(path, 16, 16, 2, "yuv420p", 384);
      Assert.That(decoded, Is.True, detail);
      Assert.That(pictures, Is.EqualTo(first.PixelData.Concat(second.PixelData).ToArray()));
    } finally {
      File.Delete(path);
    }
  }

  [Test]
  [Explicit("Set FIC_SAMPLES to a directory containing fic-partial-2MB.avi and ficv.avi.")]
  public void RealFicPicturesMatchFFmpeg()
    => RealSampleComparison.Run("FIC_SAMPLES", FicVideoDecoder.Accepts, "yuv420p");
}
