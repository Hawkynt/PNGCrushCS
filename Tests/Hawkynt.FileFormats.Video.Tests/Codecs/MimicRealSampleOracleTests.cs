using System;
using System.Buffers.Binary;
using System.IO;
using FileFormat.Core;
using Hawkynt.FileFormats.Video.Tests;

namespace FileFormat.Codecs.Tests;

/// <summary>Compares the published MSN webcam corpus without depending on the separate CAM container implementation.</summary>
[TestFixture]
[Category("Conformance")]
public sealed class MimicRealSampleOracleTests {

  [TestCase("ML20.cam")]
  [TestCase("libmimic-sample.cam")]
  [TestCase("mimic1-womenloveffmpeg.cam")]
  [TestCase("mimic2-womanloveffmpeg.cam")]
  [Explicit("Download the ML20 corpus from samples.ffmpeg.org/V-codecs/ML20/ to MIMIC_SAMPLES.")]
  public void NativePlanesMatchFFmpeg(string name) {
    var path = _SamplePath(name);
    FFmpegOracle.RequireAvailable();

    var expected = _Decode(path, out var count);
    // FFmpeg also hands out a concealed picture for ML20.cam's cut-off last record; compare the
    // complete ones.
    var (decoded, detail, samples) = FFmpegOracle.TryDecodeUnscaled(path, "yuv420p", maxFrames: count, tolerateDiagnostics: true, withoutSimd: true);
    Assert.That(decoded, Is.True, detail);
    Assert.That(samples, Is.EqualTo(expected), $"{count} pictures");
  }

  [Test]
  [Explicit("Needs the FATE mimic2-womanloveffmpeg.cam sample in MIMIC_SAMPLES.")]
  public void EveryFatePictureMatchesPublishedFramecrc() {
    // FFmpeg tests/ref/fate/mimic, generated with -idct simple, Adler-32
    // initialised with zero (framecrc, not the zlib initial value).
    uint[] checksums = [
      0xa974d407u, 0x72618b84u, 0x87768573u, 0x5d218e3eu, 0x0c0db41cu, 0xb777fd48u,
      0x40765de7u, 0x370a3c90u, 0xc605785au, 0x49468b23u, 0x986b6fd4u, 0x30f22ef8u,
      0xa90bd608u, 0x9cf36518u, 0x4ef1a679u, 0x0df65873u, 0xfecd4233u, 0xee2f26cbu,
      0x795f612du, 0xbbb90125u, 0x9230fb6eu, 0x11869996u, 0x6b5c892bu, 0x88bdb9cdu,
      0x364bc5a0u, 0x6b66d817u, 0xd3a41252u, 0x0cf5612fu, 0x9752d055u, 0x486e9f6fu,
      0x3eab62f8u, 0xa7f52762u, 0xfd4c4bbcu, 0x194023f6u, 0xd4668dadu, 0x6b20d64bu,
      0xf2572aaeu, 0xc3554f25u, 0xeeb5073au, 0xbd46291fu, 0x0526838du, 0x85b2e864u,
      0xcfd894bcu, 0x644f10fbu, 0x556e4d88u, 0x93243614u, 0x754275c5u, 0x7f648bf3u,
      0xece18c9bu, 0x385d52c1u, 0xafc58e4au, 0x50daf750u, 0xf6bc67d1u, 0xb64b6e07u,
      0x8751ed15u, 0x329ce803u, 0x40b2cb05u, 0x60f3517du, 0xe0d46fdfu, 0x204529fau,
      0xd5afaf22u, 0xd3cb3d4cu, 0x87973a79u, 0xe3b2f917u, 0xf1923238u, 0x51494d71u,
      0x58bc59bbu, 0xd0273fdbu, 0x6cc79700u, 0xc8172d31u, 0x8eb037efu, 0xc0bc2d76u,
      0x663c467au, 0xd085e950u, 0x7d198d72u, 0x6ebacda0u,
    ];
    const int frameBytes = 320 * 240 * 3 / 2;
    var pixels = _Decode(_SamplePath("mimic2-womanloveffmpeg.cam"), out var count);
    Assert.That(count, Is.EqualTo(checksums.Length));
    Assert.That(pixels.Length, Is.EqualTo(frameBytes * checksums.Length));
    for (var index = 0; index < count; ++index) {
      uint a = 0, c = 0;
      foreach (var value in pixels.AsSpan(index * frameBytes, frameBytes)) {
        a = (a + value) % 65521;
        c = (c + a) % 65521;
      }
      Assert.That((c << 16) | a, Is.EqualTo(checksums[index]), $"FATE picture {index}");
    }
  }

  private static string _SamplePath(string name) {
    var root = Environment.GetEnvironmentVariable("MIMIC_SAMPLES");
    if (string.IsNullOrEmpty(root))
      Assert.Inconclusive("Set MIMIC_SAMPLES to the ML20 sample directory.");
    var path = Path.Combine(root!, name);
    if (!File.Exists(path))
      Assert.Inconclusive($"Missing sample {path}.");
    return path;
  }

  private static byte[] _Decode(string path, out int count) {
    var bytes = File.ReadAllBytes(path);
    var decoder = MimicVideoDecoder.Create(new() {
      Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("ML20"),
    });
    using var expected = new MemoryStream();
    count = 0;
    var at = 0;

    // Fixture-only packet extraction, using the documented 24-byte transport envelope in
    // FFmpeg libavformat/msnwc_tcp.c. A connection banner may precede the first record.
    while (at + 24 <= bytes.Length) {
      var header = bytes.AsSpan(at, 24);
      if (BinaryPrimitives.ReadUInt16LittleEndian(header) != 24 || !header.Slice(12, 4).SequenceEqual("ML20"u8)) {
        if (count != 0)
          Assert.Fail($"Unexpected CAM envelope at {at}.");
        ++at;
        continue;
      }

      var size = BinaryPrimitives.ReadUInt32LittleEndian(header[8..]);
      Assert.That(size, Is.GreaterThanOrEqualTo(20u));
      // ML20.cam is cut off inside its last record, which FFmpeg flags corrupt; the comparison
      // ends with the last complete record.
      if (size > (uint)(bytes.Length - at - 24))
        break;
      var data = bytes.AsMemory(at + 24, (int)size);
      at += 24 + (int)size;
      var key = BinaryPrimitives.ReadUInt32LittleEndian(data.Span[12..]) == 0;
      if (count == 0 && !key)
        continue;
      Assert.That(decoder.TryDecode(new(0, data, IsKeyFrame: key), out var picture), Is.True);
      expected.Write(picture.PixelData);
      ++count;
    }

    Assert.That(count, Is.GreaterThan(0));
    return expected.ToArray();
  }

  [Test]
  [Category("ExternalTool")]
  [Explicit("Download the ML20 corpus from samples.ffmpeg.org/V-codecs/ML20/ to MIMIC_SAMPLES.")]
  public void EveryPictureReadThroughTheCamContainerMatchesFFmpeg()
    => RealSampleComparison.Run("MIMIC_SAMPLES", MimicVideoDecoder.Accepts, "yuv420p");
}
