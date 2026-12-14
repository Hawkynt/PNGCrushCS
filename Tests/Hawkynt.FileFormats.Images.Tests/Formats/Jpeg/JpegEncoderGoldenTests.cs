using System;
using System.Security.Cryptography;

namespace FileFormat.Jpeg.Tests;

/// <summary>
/// The lossy encoder's output, held byte for byte to what it wrote before it was vectorised and
/// spread over threads.
/// </summary>
/// <remarks>
/// The hashes were taken from the scalar, single-threaded encoder. Colour conversion, downsampling,
/// the forward DCT, quantisation and Huffman coding were all rewritten for speed on the promise
/// that not one output byte moves; these hold them to it, on sizes that leave partial blocks and
/// MCUs at both edges, at the ends of the quality range, with both Huffman table kinds, in both
/// modes and every subsampling. The rest of the class checks each fast stage against the scalar
/// code it replaced, which stays as the reference.
/// </remarks>
[TestFixture]
public sealed class JpegEncoderGoldenTests {

  private static readonly string[] _Golden = [
    "7x5 q10 Chroma444 False False Baseline 34239E61C973D86DC478A5AE677EE757FB01B89BB0B667A34651678225C5F602",
    "7x5 q10 Chroma444 False False Progressive 1B1068116B4981B77483A88BADFA507A4F105840673913904E591AA93CBCDA12",
    "7x5 q10 Chroma444 False True Baseline 6665957FB3CC5C88AAE05DEC6B5634ECCFFB883C78EE55B9B6E4CFF9DC97EBC8",
    "7x5 q10 Chroma444 False True Progressive A5E326E11AB36119E3D176EBA1E7B84BB87799A82A770A86A9A1DA94F907033E",
    "7x5 q10 Chroma444 True False Baseline 6A3953CE80B12E881996240EF525CA26F5EE5B87EF7C69A3328586FDB27C0F1A",
    "7x5 q10 Chroma444 True False Progressive 2548D0AC53888F07AA7AF9E8E83350E5DBC5C8A350CD0D1791B8612A9AC0BB40",
    "7x5 q10 Chroma444 True True Baseline AEA36C792067A7862C091B7CF5C0FA0293AC87D96F130B6CDF2BEE25F16E117E",
    "7x5 q10 Chroma444 True True Progressive 7C72A2AD80342C50C92290AC7DAFF455E9BBE6C56039FDBA40D8F6CD543FD155",
    "7x5 q10 Chroma422 False False Baseline 01D402E91E25B85669699EF1D68DEBE375B76A9F4C966A6B099D0B26AF0A8BB4",
    "7x5 q10 Chroma422 False False Progressive AA4454A9D4C01A584B14C6BCF27090AF1056118C1F7006E2A0201DDDF61015F4",
    "7x5 q10 Chroma422 False True Baseline 3DB94A7666B2CB68D562723CB0A7DE0754E9537EDF858331E8CCF57BA345FE6E",
    "7x5 q10 Chroma422 False True Progressive EA84A83B91170786CB93A17FABD802AECAECF1470E3EB9BD65B962EC0FB81449",
    "7x5 q10 Chroma420 False False Baseline E6FA2FC99215B39CEC9FEF40939B8C00F805C03A77810E74A444CF0CE0179CEB",
    "7x5 q10 Chroma420 False False Progressive 28271205C1A62171179CFCAFC551F1169E5ACB7F204FAD590B3203B4606D34D9",
    "7x5 q10 Chroma420 False True Baseline BFC5964D14ED445C375D994C69FE1902BACB7A3A071701A6FEBEC219DFBF8668",
    "7x5 q10 Chroma420 False True Progressive F8FDFF45C8750542D4691375614A2984098B094BF5299CCB7E459412875F4944",
    "33x17 q100 Chroma444 False False Baseline C7C7CDE31AEF7C941D4F0588BB2B6ECD4A72D655F00AD854E4B0B07C4BEDEBBF",
    "33x17 q100 Chroma444 False False Progressive C2F092EE753871FE3164108E2EBDAC78BBD9CA631DC0B13B992D9A0E641E7313",
    "33x17 q100 Chroma444 False True Baseline 96EDF527D72775EFC084988B133FA75042FB391D27B99749E7D79DE592BEA8D2",
    "33x17 q100 Chroma444 False True Progressive CBEAF08179CC534BC3C9CEAE3A6A658F7723A86B8CDC5CC9041C47AE9EBF4E32",
    "33x17 q100 Chroma444 True False Baseline 4200CA13F7B93955D9DCA4793E19F115CF344FBBE3E89D7E7BF1E2FDA7AE62D8",
    "33x17 q100 Chroma444 True False Progressive 765468708A68AA96FDC3484C16158F8BC9410D7053FFEA7A8D0D6FF4B8FDA0A9",
    "33x17 q100 Chroma444 True True Baseline BFC7208CEE83126A9559C49EA2FA1033D44B9CA35C808C8E611D6EB430A79343",
    "33x17 q100 Chroma444 True True Progressive 7AF7B91797511BA821D2559E561BC72611CFDD81F143158C851B19E725118685",
    "33x17 q100 Chroma422 False False Baseline 4CD957AC636B75C32780C33A0E06E06F63039C178C03D2DE548C370CA2616553",
    "33x17 q100 Chroma422 False False Progressive 655653A56A4596BD834972919C4EEE15203251B598856C4AD0BBC1390E609F3A",
    "33x17 q100 Chroma422 False True Baseline C8D3A880F8C2B4463A2E49A3FEB36D68984DACC82C13FE997397D8CDA745D671",
    "33x17 q100 Chroma422 False True Progressive DAA9CC4D06C377FB229F6A56056870C816AB313C4F61356BFEEC46073907373A",
    "33x17 q100 Chroma420 False False Baseline 112AB39CB70D2FF29187AF05187D015FBDAEEAD8E2D93CB8026FEB1FE3909D20",
    "33x17 q100 Chroma420 False False Progressive 60A8B0507BAC077E5B653D1124D6254079A7FC9E8DE30019345D71AE4C5976CC",
    "33x17 q100 Chroma420 False True Baseline EDDB36BF513C6664DC0CB39147BF5209D42BF9A93F793D38EE332EA40C9FB6F3",
    "33x17 q100 Chroma420 False True Progressive B410998BCC31FCDBCB065CB31EDF397BCACC9CC086587745B1F986EC3DB1742E",
    "1023x769 q90 Chroma444 False False Baseline FCF70E637398DAD776FA032EDB8E2854B354CC954A1506EC25337E8A985B2671",
    "1023x769 q90 Chroma444 False False Progressive 02F2EC6F792B1864B7FF9D5E1BD2E9A96ABC4A9CA6EE78067567119076AD9F1E",
    "1023x769 q90 Chroma444 False True Baseline 90DABCD9F0E2FF039C2991B07CD4170507D6399BBA262DAE1BC2DF7850BBF918",
    "1023x769 q90 Chroma444 False True Progressive 4C2742D9F43DCA3F2819423030460D36F07A16ABCC50C860C0473BE031FB77A7",
    "1023x769 q90 Chroma444 True False Baseline 9C66ABF5A46136F3A392801A143ED453D88B5A5A15C99BDCDC720C84B22D61AC",
    "1023x769 q90 Chroma444 True False Progressive 29B177F9E808DDBBFC87DEB1DF8340C6621D74BC8B5FB83520626E91F04474E8",
    "1023x769 q90 Chroma444 True True Baseline 15057A12C0F6ABF47EF996ED972A5A13F14F270F3ADF88AD79C707756E9F4C30",
    "1023x769 q90 Chroma444 True True Progressive 84E83D6D100EDAD70861E1A886D71823C836FCAF90345DA16C52A81E83049863",
    "1023x769 q90 Chroma422 False False Baseline 009747AC085A7DE6155DF869E607DBA863A308B45936FDF93772B2989C6E5EE8",
    "1023x769 q90 Chroma422 False False Progressive 064FAEE5FE29B01AC0F936405D3F22AD1008D280BC532CAD58247FD7EE68B2C1",
    "1023x769 q90 Chroma422 False True Baseline 6A0AFAD67B4B8F97772590EB365FFA421282B22B0A6B5F27CDDC073CA0A8A881",
    "1023x769 q90 Chroma422 False True Progressive 480F13D8B421DD1812FC080F5DC466EE495070DA183DAAA62A248A32BCE319C3",
    "1023x769 q90 Chroma420 False False Baseline 278EE079FA2C6D70E0661FB10BDC7D267E61E385AE510DE18118461CCDFDE20F",
    "1023x769 q90 Chroma420 False False Progressive 5910F6B1E69B1E0B5E41B77574AAE99F4D71A3F04CAE273BE82DAD19DB3A2309",
    "1023x769 q90 Chroma420 False True Baseline 504B08C69744058B68A40565FDC9F465D064FE5866629C785D18A0388A9AFA92",
    "1023x769 q90 Chroma420 False True Progressive CC37FF00D22E8370A174EFB75AD8C492142FD8087633EA5C05F91F9545CD9CB4",
    "G 1023x769 q90 False Baseline 42451DF37D7F908E6A8EF7A9A7269A2E0620E051232998DD7F13A243E08D9BED",
    "G 1023x769 q90 False Progressive C067E19C439BDFE84EB0140FF4E513DCD111057FAF2AA21A7CD6EFB886BC3512",
    "G 1023x769 q90 True Baseline E240BFD04D10EF156363DEE0056B1C0CDB6B13B93EB979282C400FB7025C7705",
    "G 1023x769 q90 True Progressive D01151A7CC27B851B82E4F5F149E690FD1B87871715DD092E562B71C5A54780A"
  ];

  private static byte[] _Picture(int width, int height) {
    var pixels = new byte[width * height * 3];
    new Random(width * 31 + height).NextBytes(pixels);
    for (var i = 0; i < pixels.Length; i += 7)
      pixels[i] = (byte)(i / 13);
    return pixels;
  }

  private static string _Hash(byte[] data) => Convert.ToHexString(SHA256.HashData(data));

  [Test]
  [Category("Unit")]
  public void LossyEncode_WritesTheBytesTheScalarEncoderWrote() {
    Assert.Multiple(() => {
      foreach (var line in _Golden) {
        var fields = line.Split(' ');
        if (fields[0] == "G") {
          // Single-channel input, taken as the green of the same picture.
          var (gw, gh) = _Size(fields[1]);
          var rgb = _Picture(gw, gh);
          var grey = new byte[gw * gh];
          for (var i = 0; i < grey.Length; ++i)
            grey[i] = rgb[i * 3 + 1];
          var greyBytes = JpegWriter.LossyEncode(
            grey, gw, gh, int.Parse(fields[2][1..]), Enum.Parse<JpegMode>(fields[4]), JpegSubsampling.Chroma444,
            bool.Parse(fields[3]), isGrayscale: true);
          Assert.That(_Hash(greyBytes), Is.EqualTo(fields[5]), line);
          continue;
        }

        var (width, height) = _Size(fields[0]);
        var bytes = JpegWriter.LossyEncode(
          _Picture(width, height), width, height, int.Parse(fields[1][1..]), Enum.Parse<JpegMode>(fields[5]),
          Enum.Parse<JpegSubsampling>(fields[2]), bool.Parse(fields[4]), bool.Parse(fields[3]));
        Assert.That(_Hash(bytes), Is.EqualTo(fields[6]), line);
      }
    });
  }

  private static (int Width, int Height) _Size(string text) {
    var parts = text.Split('x');
    return (int.Parse(parts[0]), int.Parse(parts[1]));
  }

  [Test]
  [Category("Unit")]
  public void ConvertRow_MatchesTheScalarConversion() {
    var random = new Random(5);
    foreach (var width in new[] { 1, 7, 15, 16, 17, 31, 32, 33, 100, 1001 }) {
      var rgb = new byte[width * 3];
      random.NextBytes(rgb);
      rgb[0] = 255; rgb[^1] = 0; // the corners of the range, where the clamps bite

      var expected = JpegColorConverter.RgbToYCbCr(rgb, width, 1);
      var y = new byte[width];
      var cb = new byte[width];
      var cr = new byte[width];
      JpegForwardTransform.ConvertRow(rgb, y, cb, cr);

      Assert.That(y, Is.EqualTo(expected[0]), $"Y, {width} wide");
      Assert.That(cb, Is.EqualTo(expected[1]), $"Cb, {width} wide");
      Assert.That(cr, Is.EqualTo(expected[2]), $"Cr, {width} wide");
    }
  }

  [Test]
  [Category("Unit")]
  public void ForwardDctQuantize_MatchesTheScalarTransformAndQuantiser() {
    var random = new Random(11);
    var samples = new byte[8 * 13];
    var actual = new short[64];
    var scratch = new int[64];
    for (var trial = 0; trial < 2000; ++trial) {
      switch (trial % 4) {
        case 0: random.NextBytes(samples); break;
        case 1: Array.Fill(samples, (byte)(trial % 3 == 0 ? 0 : 255)); break;
        case 2: for (var i = 0; i < samples.Length; ++i) samples[i] = (byte)((i ^ (i / 13)) % 2 * 255); break;
        default: for (var i = 0; i < samples.Length; ++i) samples[i] = (byte)(i * 7 + trial); break;
      }

      var quality = 1 + trial % 100;
      var quant = JpegQuantizer.BuildQuantTable(isLuminance: trial % 2 == 0, quality);

      var block = new int[64];
      for (var row = 0; row < 8; ++row)
        for (var col = 0; col < 8; ++col)
          block[row * 8 + col] = samples[row * 13 + col] - 128;
      JpegDct.ForwardDct(block);
      var expected = new short[64];
      for (var k = 0; k < 64; ++k)
        expected[k] = JpegQuantizer.QuantizeDctOutput(block[JpegZigZag.Order[k]], quant[JpegZigZag.Order[k]]);

      JpegForwardTransform.ForwardDctQuantize(samples, 13, new JpegForwardTransform.Divisors(quant), actual, scratch);
      Assert.That(actual, Is.EqualTo(expected), $"trial {trial}, quality {quality}");
    }
  }

  /// <summary>
  /// The vector quantiser divides in single precision. For a dividend below 2^24 and a divisor
  /// below 2^11 the correctly rounded quotient never reaches the next integer, so truncating it is
  /// the integer division; this walks every case the transform and an 8-bit table can produce.
  /// </summary>
  [Test]
  [Category("Unit")]
  public void SinglePrecisionDivision_IsExactForEveryQuantiserInput() {
    for (var step = 1; step <= 255; ++step) {
      var divisor = step * JpegQuantizer.ForwardDctScale;
      var half = divisor >> 1;
      for (var magnitude = 0; magnitude <= short.MaxValue; ++magnitude) {
        var dividend = magnitude + half;
        if ((int)((float)dividend / divisor) != dividend / divisor)
          Assert.Fail($"{dividend} / {divisor}");
      }
    }
  }

  [Test]
  [Category("Unit")]
  public void BuildComponents_MatchesThePlaneByPlaneReference(
    [Values(JpegSubsampling.Chroma444, JpegSubsampling.Chroma422, JpegSubsampling.Chroma420)] JpegSubsampling subsampling
  ) {
    foreach (var (width, height) in new[] { (1, 1), (2, 3), (15, 9), (17, 17), (33, 31), (300, 290) }) {
      var rgb = _Picture(width, height);
      var (h, v) = JpegColorConverter.GetChromaFactors(subsampling);
      var lumaQuant = JpegQuantizer.BuildQuantTable(true, 75);
      var chromaQuant = JpegQuantizer.BuildQuantTable(false, 75);

      var actual = JpegForwardTransform.BuildComponents(rgb, width, height, false, h, v, lumaQuant, chromaQuant);

      var planes = JpegColorConverter.RgbToYCbCr(rgb, width, height);
      var mcuCols = (width + h * 8 - 1) / (h * 8);
      var mcuRows = (height + v * 8 - 1) / (v * 8);
      var cw = (width + h - 1) / h;
      var ch = (height + v - 1) / v;
      var expected = new[] {
        _Reference(planes[0], width, height, mcuCols * h, mcuRows * v, lumaQuant),
        _Reference(JpegColorConverter.Downsample(planes[1], width, height, h, v), cw, ch, mcuCols, mcuRows, chromaQuant),
        _Reference(JpegColorConverter.Downsample(planes[2], width, height, h, v), cw, ch, mcuCols, mcuRows, chromaQuant),
      };

      for (var c = 0; c < 3; ++c)
        Assert.That(actual[c].Coefficients, Is.EqualTo(expected[c]), $"{width}x{height} {subsampling}, component {c}");
    }
  }

  /// <summary>The block split the encoder used before: whole planes, edges replicated per sample.</summary>
  private static short[] _Reference(byte[] plane, int planeWidth, int planeHeight, int blocksWide, int blocksHigh, int[] quant) {
    var result = new short[blocksWide * blocksHigh * 64];
    var block = new int[64];
    for (var by = 0; by < blocksHigh; ++by)
      for (var bx = 0; bx < blocksWide; ++bx) {
        for (var py = 0; py < 8; ++py)
          for (var px = 0; px < 8; ++px)
            block[py * 8 + px] = plane[Math.Min(by * 8 + py, planeHeight - 1) * planeWidth + Math.Min(bx * 8 + px, planeWidth - 1)] - 128;

        JpegDct.ForwardDct(block);
        for (var k = 0; k < 64; ++k)
          result[(by * blocksWide + bx) * 64 + k] = JpegQuantizer.QuantizeDctOutput(block[JpegZigZag.Order[k]], quant[JpegZigZag.Order[k]]);
      }

    return result;
  }
}
