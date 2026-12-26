using System;
using System.IO;
using FileFormat.Jpeg2000.Codec;

namespace FileFormat.Jpeg2000.Tests;

/// <summary>
/// A 16-bit unsigned reversible codestream shaped like the Kakadu frames of pre-3.0 Nikon ND2 files:
/// six resolutions, twelve quality layers, 64x64 code-blocks, samples using only the low 14 bits.
/// </summary>
/// <remarks>
/// <para>Every sample of such a picture lies below half the 16-bit range, so every value of the
/// decoder's planes is negative: the planes hold the samples before the DC level shift (T.800 G.1.2).
/// A caller that clamps them to 0..65535 without adding 32768 first sees an all-zero picture, which is
/// how the ND2 work reported a Kakadu file as decoding to zeros. The decoder itself agrees with
/// OpenJPEG 2.5.4 on all ten frames of that file, bit for bit.</para>
/// <para>The fixture was written by <c>opj_compress -n 6 -b 64,64 -r 512,256,…,1.5,1</c> from
/// <c>grey16.pgm</c>; <c>opj_decompress</c> returns that picture unchanged.</para>
/// </remarks>
[TestFixture]
public sealed class SixteenBitLosslessTests {

  private static byte[] _Fixture(string name) {
    var path = Path.Combine(TestContext.CurrentContext.TestDirectory, "Fixtures", "Jpeg2000", name);
    Assert.That(File.Exists(path), Is.True, $"Test fixture missing: {path}");
    return File.ReadAllBytes(path);
  }

  /// <summary>The 96x80 16-bit samples of <c>grey16.pgm</c> (a binary PGM with a three-line header).</summary>
  private static int[] _Source() {
    var pgm = _Fixture("grey16.pgm");
    const int count = 96 * 80;
    var samples = new int[count];
    var start = pgm.Length - count * 2;
    for (var i = 0; i < count; ++i)
      samples[i] = pgm[start + i * 2] << 8 | pgm[start + i * 2 + 1];
    return samples;
  }

  [Test]
  [Category("Unit")]
  public void Planes_AreTheSamplesBeforeTheLevelShift() {
    var codestream = _Fixture("grey16-layers.j2k");
    var decoded = Jp2CodestreamDecoder.Decode(codestream, 0, codestream.Length);
    var source = _Source();

    Assert.Multiple(() => {
      Assert.That(decoded.Components[0].Precision, Is.EqualTo(16));
      Assert.That(decoded.Components[0].Signed, Is.False);
      Assert.That(Array.ConvertAll(decoded.Planes[0], v => v + 32768), Is.EqualTo(source));
    });
  }

  [Test]
  [Category("Unit")]
  public void PublicReader_NarrowsTheLevelShiftedSamples() {
    var file = Jpeg2000Reader.FromBytes(_Fixture("grey16-layers.j2k"));
    var expected = Array.ConvertAll(_Source(), v => (byte)(v >> 8));

    Assert.Multiple(() => {
      Assert.That(file.BitsPerComponent, Is.EqualTo(16));
      Assert.That(file.PixelData, Is.EqualTo(expected));
    });
  }
}
