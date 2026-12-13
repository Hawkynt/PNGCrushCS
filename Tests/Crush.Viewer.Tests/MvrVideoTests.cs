using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FileFormat.Core;
using Hawkynt.FileFormats.Video;

namespace Crush.Viewer.Tests;

[TestFixture]
public sealed class MvrVideoTests {

  [Test]
  public void IndexedH264RecordingOpensStepsAndConvertsToAnnexB() {
    using var scratch = new ScratchFolder("mvr-viewer");
    var stream = new MediaStreamInfo {
      Index = 0,
      Kind = MediaStreamKind.Video,
      Codec = CodecTag.FromCharacters("avc1"),
      Width = 32,
      Height = 32,
      TimeBase = new Rational(1, 25),
      FrameRate = new Rational(25, 1),
      BitsPerPixel = 12,
    };

    var gops = new List<byte[]>();
    for (var i = 0; i < 2; ++i) {
      var encoder = VideoFormatRegistry.CreateEncoder(stream);
      var packets = new List<CodedPacket>();
      if (encoder.TryEncode(ViewerTestPictures.Flat(32, 32, (byte)(i * 80), 100, 150), 0, out var packet))
        packets.Add(packet);
      packets.AddRange(encoder.Flush());
      gops.Add(VideoFormatRegistry.Mux(VideoFormat.H264Video, [encoder.DescribeStream()], packets));
    }

    var bytes = new byte[528 + gops.Sum(gop => 16 + gop.Length)];
    _Put(bytes, 0, 4);
    _Put(bytes, 4, 32);
    _Put(bytes, 8, 32);
    _Put(bytes, 0x30, 80);
    _Put(bytes, 0x34, 16);
    _Put(bytes, 0x38, 2);
    _Put(bytes, 0x3c, 2);
    var at = 528;
    for (var i = 0; i < gops.Count; ++i) {
      _Put(bytes, 512 + 8 * i, (uint)(40 * i));
      _Put(bytes, 516 + 8 * i, (uint)at);
      gops[i].CopyTo(bytes, at + 16);
      at += 16 + gops[i].Length;
    }

    var file = new FileInfo(Path.Combine(scratch.Directory.FullName, "clip.mvr"));
    File.WriteAllBytes(file.FullName, bytes);
    var expected = gops.Select(gop => VideoFormatRegistry.DecodeFrames(gop).Single().Image.ToRgb24()).ToArray();

    var video = VideoService.Open(file);
    Assert.That(video, Is.Not.Null);
    Assert.That(video!.FrameCount, Is.EqualTo(2));
    Assert.That(video.Frame(0)!.ToRgb24(), Is.EqualTo(expected[0]));
    Assert.That(video.Frame(1)!.ToRgb24(), Is.EqualTo(expected[1]));
    Assert.That(video.Frame(0)!.ToRgb24(), Is.EqualTo(expected[0]));

    var target = new FileInfo(Path.Combine(scratch.Directory.FullName, "clip.264"));
    var result = VideoService.Convert(file, VideoFormat.H264Video, codec: null, target, overwrite: false);
    Assert.That(result.Succeeded, Is.True, result.Message);
    Assert.That(File.ReadAllBytes(target.FullName), Is.EqualTo(gops.SelectMany(gop => gop).ToArray()));
  }

  private static void _Put(byte[] bytes, int at, uint value)
    => BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(at), value);
}
