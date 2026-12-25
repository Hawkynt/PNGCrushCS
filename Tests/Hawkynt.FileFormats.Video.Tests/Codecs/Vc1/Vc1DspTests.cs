using FileFormat.Codecs.Vc1;

namespace FileFormat.Codecs.Vc1.Tests;

/// <summary>
/// The VC-1 pixel kernels against fixed vectors.
/// </summary>
/// <remarks>
/// Every expected array here was produced by running the same input through FFmpeg's plain C implementation
/// of the function named in the test (libavcodec vc1dsp.c, simple_idct_template.c, videodsp_template.c), so a
/// mismatch is a departure from FFmpeg rather than from a hand calculation. The inputs are generated from
/// small formulas so that the test states them in one line.
/// </remarks>
[TestFixture]
public sealed class Vc1DspTests {

  /// <summary>Coefficients <c>((k * mul + add) % mod) - half</c> in the top-left 4x4 of an 8x8 block, zero elsewhere.</summary>
  private static short[] _Coefficients(int mul, int add, int mod) {
    var block = new short[64];
    for (var k = 0; k < 32; ++k)
      if ((k & 7) < 4)
        block[k] = (short)((k * mul + add) % mod - mod / 2);
    return block;
  }

  [Test]
  [Category("Unit")]
  public void InvTrans8X8MatchesFfmpeg() {
    // FFmpeg vc1_inv_trans_8x8_c
    var block = _Coefficients(97, 13, 401);
    Vc1Dsp.InvTrans8X8(block, 0);
    short[] expected = [
      -34, 1, 17, 1, -40, -61, -51, -21, -76, -43, -20, -23, -49, -65, -57, -37,
      -51, -54, -58, -58, -56, -55, -56, -57, 32, -20, -69, -79, -57, -35, -46, -66,
      158, 49, -59, -88, -52, -9, -31, -67, 201, 80, -44, -82, -49, -2, -25, -61,
      179, 65, -52, -85, -50, -6, -28, -64, 98, 17, -63, -83, -55, -22, -38, -66,
    ];
    Assert.That(block, Is.EqualTo(expected));
  }

  [Test]
  [Category("Unit")]
  public void InvTrans4X4MatchesFfmpeg() {
    // FFmpeg vc1_inv_trans_4x4_c
    var block = _Coefficients(53, 7, 301);
    var dest = new byte[16];
    for (var k = 0; k < 16; ++k)
      dest[k] = (byte)((k * 29 + 40) & 255);
    Vc1Dsp.InvTrans4X4(dest, 0, 4, block, 0);
    byte[] expected = [0, 0, 176, 137, 171, 128, 143, 174, 0, 0, 0, 6, 0, 255, 223, 255];
    Assert.That(dest, Is.EqualTo(expected));
  }

  [Test]
  [Category("Unit")]
  public void SimpleIdctInt16MatchesFfmpeg() {
    // FFmpeg ff_simple_idct_int16_8bit
    var block = _Coefficients(97, 13, 401);
    Vc1Dsp.SimpleIdctInt16(block, 0);
    short[] expected = [
      -35, -59, -50, 30, 134, 183, 149, 94, -5, -36, -51, -16, 44, 75, 54, 20,
      17, -16, -52, -64, -53, -42, -47, -58, 2, -21, -52, -73, -79, -77, -76, -77,
      -36, -44, -50, -49, -42, -37, -40, -45, -57, -57, -50, -31, -10, -2, -8, -18,
      -44, -49, -50, -40, -26, -19, -23, -31, -21, -35, -51, -59, -59, -56, -57, -59,
    ];
    Assert.That(block, Is.EqualTo(expected));
  }

  [Test]
  [Category("Unit")]
  public void VLoopFilter4MatchesFfmpeg() {
    // FFmpeg vc1_v_loop_filter4_c: a step of 20 between rows 3 and 4 of a 4 wide area, pq 10
    var pixels = new byte[32];
    for (var k = 0; k < 32; ++k)
      pixels[k] = (byte)((k < 16 ? 100 : 120) + k * 7 % 5);
    Vc1Dsp.VLoopFilter4(pixels, 16, 4, 10);
    byte[] expected = [
      100, 102, 104, 101, 103, 100, 102, 104, 101, 103, 100, 102, 107, 101, 105, 100,
      119, 124, 119, 123, 120, 122, 124, 121, 123, 120, 122, 124, 121, 123, 120, 122,
    ];
    Assert.That(pixels, Is.EqualTo(expected));
  }

  [Test]
  [Category("Unit")]
  public void PutVc1MspelDxy5MatchesFfmpeg() {
    // FFmpeg put_vc1_mspel_mc11_c (put_vc1_mspel_pixels_tab[1][5]), rnd 0
    var src = new byte[256];
    for (var k = 0; k < 256; ++k)
      src[k] = (byte)((k * 37 + 11) & 255);
    var dst = new byte[128];
    Vc1Dsp.PutVc1Mspel(1, 5, dst, 0, src, 17, 16, 0);
    byte[] expected = [
      173, 189, 177, 159, 19, 73, 127, 176, 0, 0, 0, 0, 0, 0, 0, 0,
      183, 165, 25, 83, 143, 182, 198, 186, 0, 0, 0, 0, 0, 0, 0, 0,
      31, 89, 152, 167, 145, 196, 174, 34, 0, 0, 0, 0, 0, 0, 0, 0,
      158, 173, 161, 143, 4, 53, 98, 161, 0, 0, 0, 0, 0, 0, 0, 0,
      167, 149, 9, 63, 117, 166, 182, 170, 0, 0, 0, 0, 0, 0, 0, 0,
      15, 69, 123, 172, 188, 176, 158, 18, 0, 0, 0, 0, 0, 0, 0, 0,
      139, 178, 194, 182, 164, 24, 82, 142, 0, 0, 0, 0, 0, 0, 0, 0,
      141, 192, 170, 30, 88, 151, 166, 144, 0, 0, 0, 0, 0, 0, 0, 0,
    ];
    Assert.That(dst, Is.EqualTo(expected));
  }

  [Test]
  [Category("Unit")]
  public void PutNoRndVc1ChromaMatchesFfmpeg() {
    // FFmpeg put_no_rnd_vc1_chroma_mc4_c (put_no_rnd_vc1_chroma_pixels_tab[1]), h 4, x 3, y 5
    var src = new byte[64];
    for (var k = 0; k < 64; ++k)
      src[k] = (byte)((k * 41 + 3) & 255);
    var dst = new byte[32];
    Vc1Dsp.PutNoRndVc1Chroma(1, dst, 0, src, 0, 8, 4, 3, 5);
    byte[] expected = [
      63, 104, 145, 186, 0, 0, 0, 0, 135, 176, 157, 98, 0, 0, 0, 0,
      147, 88, 93, 74, 0, 0, 0, 0, 83, 64, 105, 146, 0, 0, 0, 0,
    ];
    Assert.That(dst, Is.EqualTo(expected));
  }

  [Test]
  [Category("Unit")]
  public void EmulatedEdgeMcMatchesFfmpeg() {
    // FFmpeg emulated_edge_mc_8: a 6x6 block at (-2, -1) of a 4x4 plane
    var plane = new byte[16];
    for (var k = 0; k < 16; ++k)
      plane[k] = (byte)(10 * (k + 1));
    var buffer = new byte[36];
    Vc1Dsp.EmulatedEdgeMc(buffer, 0, plane, -1 * 4 - 2, 6, 4, 6, 6, -2, -1, 4, 4);
    byte[] expected = [
      10, 10, 10, 20, 30, 40, 10, 10, 10, 20, 30, 40, 50, 50, 50, 60, 70, 80,
      90, 90, 90, 100, 110, 120, 130, 130, 130, 140, 150, 160, 130, 130, 130, 140, 150, 160,
    ];
    Assert.That(buffer, Is.EqualTo(expected));
  }
}
