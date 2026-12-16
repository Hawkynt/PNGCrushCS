using System;
using System.Buffers.Binary;
using System.IO;
using FileFormat.Core;
using Hawkynt.FileFormats.Video.Tests;

namespace FileFormat.Codecs.Tests;

/// <summary>Compares complete packets from the published JV corpus, independently of the native container.</summary>
[TestFixture]
[Category("Conformance")]
[Category("ExternalTool")]
public sealed class JvRealSampleOracleTests {

  [TestCase("intro.jv")]
  [TestCase("E_INTRO.JV")]
  [Explicit("Download the FATE and samples.ffmpeg.org JV files to JV_SAMPLES.")]
  public void CompletePicturesMatchFFmpeg(string name) {
    var path = _SamplePath(name);
    FFmpegOracle.RequireAvailable();
    var expected = _DecodeCompletePackets(path, out var count);
    // FATE's intro.jv is an excerpt. Do not compare any partial trailing packet.
    var (decoded, detail, pictures) = FFmpegOracle.TryDecodeUnscaled(path, "rgb24", maxFrames: count);
    Assert.That(decoded, Is.True, detail);
    Assert.That(pictures, Is.EqualTo(expected), $"{count} complete pictures");
  }

  private static string _SamplePath(string name) {
    var root = Environment.GetEnvironmentVariable("JV_SAMPLES");
    if (string.IsNullOrEmpty(root))
      Assert.Inconclusive("Set JV_SAMPLES to the directory containing the published JV samples.");
    var path = Path.Combine(root!, name);
    if (!File.Exists(path))
      Assert.Inconclusive($"Missing sample {path}.");
    return path;
  }

  private static byte[] _DecodeCompletePackets(string path, out int count) {
    var bytes = File.ReadAllBytes(path);
    Assert.That(bytes.Length, Is.GreaterThanOrEqualTo(104));
    Assert.That(bytes.AsSpan(0, 2).SequenceEqual("JV"u8), Is.True);
    var width = BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(80));
    var height = BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(82));
    var frames = BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(84));
    var position = 104 + 16 * frames;
    Assert.That(position, Is.LessThanOrEqualTo(bytes.Length));
    var decoder = JvVideoDecoder.Create(new() {
      Index = 0, Kind = MediaStreamKind.Video, CodecId = "jv", Width = width, Height = height, BitsPerPixel = 8,
    });
    using var expected = new MemoryStream();
    count = 0;
    for (var i = 0; i < frames; ++i) {
      var index = bytes.AsSpan(104 + 16 * i, 16);
      var chunk = BinaryPrimitives.ReadInt32LittleEndian(index);
      var audio = BinaryPrimitives.ReadInt32LittleEndian(index[4..]);
      var video = BinaryPrimitives.ReadInt32LittleEndian(index[8..]);
      var palette = index[12] == 0 ? 0 : 768;
      Assert.That(audio, Is.InRange(0, 0xFFFFFF));
      Assert.That(video, Is.InRange(0, 0xFFFFFF));
      Assert.That(chunk, Is.GreaterThanOrEqualTo(audio + video + palette));
      if ((long)position + audio + video + palette > bytes.Length)
        break;
      if (video != 0 || palette != 0) {
        var packet = new byte[5 + video + palette];
        BinaryPrimitives.WriteInt32LittleEndian(packet, video);
        packet[4] = index[14];
        bytes.AsSpan(position + audio, video + palette).CopyTo(packet.AsSpan(5));
        if (decoder.TryDecode(new(0, packet, PresentationTimestamp: i), out var frame)) {
          expected.Write(frame.ToRgb24());
          ++count;
        }
      }
      if (chunk > bytes.Length - position)
        break;
      position += chunk;
    }
    Assert.That(count, Is.GreaterThan(0));
    return expected.ToArray();
  }
}
