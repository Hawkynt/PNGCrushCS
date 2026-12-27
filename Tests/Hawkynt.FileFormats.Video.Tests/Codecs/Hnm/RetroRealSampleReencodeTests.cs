using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FileFormat.Codecs;
using FileFormat.Core;
using FileFormat.Hnm;
using FileFormat.Hnm4;
using FileFormat.Rpl;

namespace Hawkynt.FileFormats.Video.Tests.Codecs.Hnm;

/// <summary>
/// Decodes original films, encodes their pictures again and checks that independent readers get the
/// same pictures back, and that the new film is not much larger than the original.
/// </summary>
/// <remarks>The films are commercial and are not distributed; each test names its environment variable.</remarks>
[TestFixture]
[Category("Conformance")]
public sealed class RetroRealSampleReencodeTests {

  private static string _Sample(string variable, string name) {
    var root = Environment.GetEnvironmentVariable(variable);
    var path = string.IsNullOrWhiteSpace(root) ? null : File.Exists(root) ? root : Path.Combine(root, name);
    if (path == null || !File.Exists(path))
      Assert.Inconclusive($"Set {variable} to a directory holding {name}.");
    return path!;
  }

  private static List<RawImage> _Pictures(byte[] file)
    => VideoFormatRegistry.DecodeFrames(file).Where(f => f.StreamIndex == 0).Select(f => f.Image).ToList();

  private static List<CodedPacket> _Encode(IVideoPacketEncoder encoder, IEnumerable<RawImage> pictures) {
    var packets = new List<CodedPacket>();
    var index = 0L;
    foreach (var picture in pictures)
      packets.AddRange(encoder.EncodePackets(picture, index++));
    packets.AddRange(encoder.Flush());
    return packets;
  }

  [TestCase("CUBE.HNM")]
  [TestCase("BROCIME.HNM")]
  [TestCase("PLAQUE0.HNM")]
  [Explicit("Set HNM4_SAMPLES to a directory of Lost Eden HNM4 films.")]
  public void Hnm4FilmsSurviveReencodingThroughFFmpeg(string name) {
    FFmpegOracle.RequireAvailable();
    var original = File.ReadAllBytes(_Sample("HNM4_SAMPLES", name));
    var source = Hnm4Container.Streams(Hnm4Container.FromBytes(original))[0];
    var pictures = _Pictures(original);
    var encoder = Hnm4VideoEncoder.Create(new() {
      Index = 0, Kind = MediaStreamKind.Video, Codec = Hnm4Container.VideoCodec, Width = source.Width, Height = source.Height,
    });
    var packets = _Encode(encoder, pictures);
    var file = VideoIO.Mux<Hnm4Writer>([encoder.DescribeStream()], packets);
    var path = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName() + ".hnm");
    try {
      File.WriteAllBytes(path, file);
      var result = FFmpegOracle.TryDecodePictures(path, source.Width, source.Height, pictures.Count, "hnm");
      Assert.That(result.Decoded, Is.True, result.Output);
      Assert.That(result.Pictures, Is.EqualTo(pictures.SelectMany(p => p.ToRgb24()).ToArray()));
    } finally {
      File.Delete(path);
    }
    var originalVideo = Hnm4Container.ReadPackets(Hnm4Container.FromBytes(original)).Where(p => p.StreamIndex == 0).Sum(p => (long)p.Data.Length);
    var reencoded = packets.Sum(p => (long)p.Data.Length);
    TestContext.Out.WriteLine($"{name}: {pictures.Count} pictures, original video {originalVideo} bytes, re-encoded {reencoded} bytes");
    Assert.That(reencoded, Is.LessThan(originalVideo * 3 / 2));
  }

  [Test]
  [Explicit("Set CRYO_HNM0_SAMPLE to LOGO.HNM.")]
  public void Hnm0FilmSurvivesReencodingThroughNaGameTool() {
    var path = _Sample("CRYO_HNM0_SAMPLE", "LOGO.HNM");
    var original = File.ReadAllBytes(path);
    var pictures = _Pictures(original);
    var encoder = HnmVideoEncoder.Create(new() {
      Index = 0, Kind = MediaStreamKind.Video, Codec = HnmContainer.Hnm0, Width = 320, Height = 200,
    });
    var packets = _Encode(encoder, pictures);
    var file = VideoIO.Mux<HnmWriter>([encoder.DescribeStream()], packets);
    var temporary = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName() + ".hnm");
    try {
      File.WriteAllBytes(temporary, file);
      var decoded = RetroClip.DecodeWithGameTool(temporary, "hnm0", fullDepth: true);
      Assert.That(decoded, Has.Count.EqualTo(pictures.Count));
      for (var i = 0; i < decoded.Count; ++i)
        Assert.That(decoded[i], Is.EqualTo(pictures[i].ToRgb24()), $"picture {i}");
    } finally {
      File.Delete(temporary);
    }
    TestContext.Out.WriteLine($"LOGO.HNM: {pictures.Count} pictures, original {original.Length} bytes, re-encoded {file.Length} bytes");
    Assert.That(file.Length, Is.LessThan(original.Length * 3 / 2));
  }

  [Test]
  [Explicit("Set ESCAPE122_SAMPLES to a directory containing INTROSND.RPL.")]
  public void Escape122FilmSurvivesReencodingExactlyThroughNihav() {
    var original = File.ReadAllBytes(_Sample("ESCAPE122_SAMPLES", "INTROSND.RPL"));
    var source = VideoFormatRegistry.ReadStreams(original).Single(static s => s.Kind == MediaStreamKind.Video);
    var pictures = _Pictures(original);
    var encoder = Escape122VideoEncoder.Create(new() {
      Index = 0, Kind = MediaStreamKind.Video, Codec = new CodecTag(122), Width = source.Width, Height = source.Height,
      TimeBase = source.TimeBase, FrameRate = source.FrameRate,
    });
    var packets = _Encode(encoder, pictures);

    // Every original block holds at most two indices, so the second encoding is exact.
    var decoder = Escape122VideoDecoder.Create(encoder.DescribeStream());
    for (var i = 0; i < packets.Count; ++i) {
      Assert.That(decoder.TryDecode(packets[i], out var frame), Is.True);
      Assert.That(frame.PixelData, Is.EqualTo(pictures[i].PixelData), $"indices of picture {i}");
      Assert.That(frame.Palette![..(3 * 256)], Is.EqualTo(pictures[i].Palette![..(3 * 256)]), $"palette of picture {i}");
    }

    var file = VideoIO.Mux<RplWriter>([encoder.DescribeStream()], packets);
    var path = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName() + ".rpl");
    try {
      File.WriteAllBytes(path, file);
      var decoded = RetroClip.DecodeWithNihav(path);
      Assert.That(decoded, Has.Count.EqualTo(pictures.Count));
      for (var i = 0; i < decoded.Count; ++i)
        Assert.That(decoded[i], Is.EqualTo(RetroClip.SixBitRgb(pictures[i])), $"picture {i}");
    } finally {
      File.Delete(path);
    }
    var originalVideo = VideoFormatRegistry.ReadPackets(original, source.Index).Sum(p => (long)p.Data.Length);
    var reencoded = packets.Sum(p => (long)p.Data.Length);
    TestContext.Out.WriteLine($"INTROSND.RPL: {pictures.Count} pictures, original video {originalVideo} bytes, re-encoded {reencoded} bytes");
    Assert.That(reencoded, Is.LessThan(originalVideo * 3 / 2));
  }
}
