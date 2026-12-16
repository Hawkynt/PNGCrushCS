using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FileFormat.Core;
using Hawkynt.FileFormats.Video;

namespace Crush.Viewer.Tests;

[TestFixture]
public sealed class SwfVideoTests {

  [Test]
  public void ScreenVideoOpensStepsRemuxesAndConverts() {
    using var scratch = new ScratchFolder("swf-video");
    var encoder = VideoFormatRegistry.CreateEncoder(new MediaStreamInfo {
      Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("FSV1"),
      Width = 16, Height = 16, TimeBase = new Rational(1, 25), FrameRate = new Rational(25, 1),
    });
    var packets = new List<CodedPacket>();
    var expected = new List<byte[]>();
    for (var i = 0; i < 3; ++i) {
      var picture = ViewerTestPictures.Flat(16, 16, (byte)(40 + i * 60), 100, 120);
      expected.Add(picture.ToRgb24());
      Assert.That(encoder.TryEncode(picture, i, out var packet), Is.True);
      packets.Add(packet);
    }
    var file = new FileInfo(Path.Combine(scratch.Directory.FullName, "clip.swf"));
    File.WriteAllBytes(file.FullName, VideoFormatRegistry.Mux(VideoFormat.Swf, [encoder.DescribeStream()], packets));
    var opened = VideoService.Open(file);
    Assert.That(opened, Is.Not.Null);
    Assert.That(opened!.FrameCount, Is.EqualTo(3));
    Assert.That(opened.FramesPerSecond, Is.EqualTo(25));
    Assert.That(opened.Frame(2)!.ToRgb24(), Is.EqualTo(expected[2]));
    Assert.That(opened.Frame(0)!.ToRgb24(), Is.EqualTo(expected[0]));

    var copy = new FileInfo(Path.Combine(scratch.Directory.FullName, "copy.swf"));
    var remux = VideoService.Convert(file, VideoFormat.Swf, null, copy, overwrite: false);
    Assert.That(remux.Succeeded, Is.True, remux.Message);
    Assert.That(VideoFormatRegistry.DecodeFrames(copy).Select(f => f.Image.ToRgb24()), Is.EqualTo(expected));

    var avi = new FileInfo(Path.Combine(scratch.Directory.FullName, "converted.avi"));
    var converted = VideoService.Convert(copy, VideoFormat.Avi, CodecTag.FromCharacters("ZMBV"), avi, overwrite: false);
    Assert.That(converted.Succeeded, Is.True, converted.Message);
    Assert.That(VideoFormatRegistry.DecodeFrames(avi).Select(f => f.Image.ToRgb24()), Is.EqualTo(expected));
    var back = new FileInfo(Path.Combine(scratch.Directory.FullName, "converted.swf"));
    var toSwf = VideoService.Convert(avi, VideoFormat.Swf, CodecTag.FromCharacters("FSV1"), back, overwrite: false);
    Assert.That(toSwf.Succeeded, Is.True, toSwf.Message);
    Assert.That(VideoFormatRegistry.DecodeFrames(back).Select(f => f.Image.ToRgb24()), Is.EqualTo(expected));
  }
}
