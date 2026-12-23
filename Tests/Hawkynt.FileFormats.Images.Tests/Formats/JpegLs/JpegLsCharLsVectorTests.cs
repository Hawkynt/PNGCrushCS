using System;
using System.Linq;

namespace FileFormat.JpegLs.Tests;

/// <summary>Streams written by CharLS 2.4.5 (BSD-3-Clause, through imagecodecs 2026.11.11; the line-interleaved one through
/// CharLS's C API, as imagecodecs does not offer that mode) and the samples CharLS
/// decodes from them, captured once: the reader must agree with them exactly.</summary>
[TestFixture]
[Category("Unit")]
public sealed class JpegLsCharLsVectorTests {

  private static readonly (string Name, int Width, int Height, int Components, int Near, string Hex, int[] Values)[] _Vectors = [
    ("Grey8Ramp", 9, 6, 1, 0,
      "ffd8fff7000b080006000901011100ffda000801010000000080a0502aeaa68fc0c0661651243c06e6b18477731d9999998b655555552955b6db24ffd9",
      [0,13,26,39,52,65,78,91,104,13,26,39,52,65,78,91,104,117,26,39,52,65,78,91,104,117,130,39,52,65,78,91,104,117,130,143,52,65,78,91,104,117,130,143,156,65,78,91,104,117,130,143,156,169]),
    ("Grey8Flat", 5, 4, 1, 0,
      "ffd8fff7000b080004000501011100ffda0008010100000000000001c6959ff8ffd9",
      [100,100,100,100,100,100,100,100,100,100,100,100,100,100,100,100,100,100,100,100]),
    ("Grey16NearFive", 7, 5, 1, 5,
      "ffd8fff7000b100005000701011100fff8000d01ffff0021005c01370040ffda00080101000500000000050c10e7d93f0f3d3299d9b8a045b4d7496726345c490b7d0dafbf864620ce2b3ba5030e7f04ffd9",
      [14267,14256,15597,15003,15178,15200,15421,14058,14971,14299,14805,15860,15090,14145,15081,14255,15511,15896,15959,15244,15740,14738,14291,15027,14884,15321,15985,14555,15716,14279,14696,15576,14498,15339,14919]),
    ("Grey12Noise", 6, 4, 1, 0,
      "ffd8fff7000b100004000601011100fff8000d01ffff0012004301140040ffda0008010100000000046316e6ff516e54a176c6fe0388638d377d85117f30b2230b4a66563f4bbfca4c395a5389a5cd00ffd9",
      [2098,3855,3345,3437,2249,4023,4017,553,837,1263,2268,3374,1980,4029,1447,3802,2423,2952,963,2424,3285,3631,3552,3962]),
    ("Rgb8SampleInterleaved", 4, 3, 3, 0,
      "ffd8fff70011080003000403011100021100031100ffda000c03010002000300000200000041880b8000007847f7433534000278ba55a600702e0000038c00002800000d79aad0f40000064800000756c01c0000074ce00000039850a847e000001f40000a1d800000bc00ffd9",
      [32,199,119,175,70,3,21,249,229,77,110,61,37,219,172,19,51,144,230,254,55,156,8,44,51,113,88,186,120,86,231,160,178,190,86,228]),
    ("Rgb8Planar", 4, 3, 3, 0,
      "ffd8fff70011080003000403011100021100031100ffda0008010100000000000001a70000515800000b6800000b20004000001c6000001f5000001fa00619eeffda0008010200000000000001d90000040b34000000ed038120180000057c000007b458000005e4ffda00080103000000000000018e000014e8340005000001ddc80001407000001e1000001770000038ffd9",
      [171,146,72,206,104,111,5,33,67,206,11,249,120,0,45,131,12,229,161,38,204,73,255,216,250,48,29,13,167,100,71,192,160,98,60,126]),
    ("Grey10Ramp", 5, 4, 1, 0,
      "ffd8fff7000b0a0004000501011100ffda000801010000000083e1f0f9682008171602094908c885c8481fbe1600ffd9",
      [0,40,80,120,160,40,80,120,160,200,80,120,160,200,240,120,160,200,240,280]),
    ("Rgb8LineInterleaved", 3, 2, 3, 0,
      "ffd8fff70011080002000303011100021100031100ffda000c03010002000300000100000001d400004023213e9b948f15400000658000006bfd500000198000009e00008000003360ffd9",
      [107,222,246,73,29,154,170,199,164,183,234,234,237,220,184,235,3,6]),
  ];

  private static System.Collections.Generic.IEnumerable<TestCaseData> _Cases() => _Vectors.Select(v => new TestCaseData(v.Name).SetName($"CharLs_{v.Name}"));

  [TestCaseSource(nameof(_Cases))]
  public void Reader_DecodesCharLsStreamsExactly(string name) {
    var v = _Vectors.Single(e => e.Name == name);
    var file = JpegLsReader.FromBytes(Convert.FromHexString(v.Hex));
    Assert.Multiple(() => {
      Assert.That((file.Width, file.Height, file.ComponentCount, file.NearLossless), Is.EqualTo((v.Width, v.Height, v.Components, v.Near)));
      Assert.That(_Samples(file), Is.EqualTo(v.Values));
    });
  }

  [TestCaseSource(nameof(_Cases))]
  public void Writer_ReencodesCharLsLosslessStreamsByteForByte(string name) {
    var v = _Vectors.Single(e => e.Name == name);
    var stored = Convert.FromHexString(v.Hex);
    var file = JpegLsReader.FromBytes(stored);
    if (v.Near != 0 || stored.AsSpan().IndexOf(new byte[] { 0xFF, 0xF8 }) >= 0)
      Assert.Ignore("CharLS wrote preset parameters or near-lossless data; only the decoded samples are compared.");
    if (v.Components > 1 && _Interleave(stored) != 2)
      Assert.Ignore("The writer interleaves samples; this stream holds another interleave mode.");
    Assert.That(JpegLsWriter.ToBytes(file), Is.EqualTo(stored));
  }

  private static int _Interleave(byte[] stream) {
    var sos = stream.AsSpan().IndexOf(new byte[] { 0xFF, 0xDA });
    return stream[sos + 4 + 1 + 2 * stream[sos + 4] + 1];
  }

  private static int[] _Samples(JpegLsFile file) {
    var wide = file.BitsPerSample > 8;
    var count = file.Width * file.Height * file.ComponentCount;
    return Enumerable.Range(0, count).Select(i => wide ? (file.PixelData[i * 2] << 8) | file.PixelData[i * 2 + 1] : file.PixelData[i]).ToArray();
  }
}
