using System;
using System.IO;
using System.Linq;
using FileFormat.Core;
using Hawkynt.FileFormats.Video;

namespace Crush.Viewer.Tests;

[TestFixture]
public sealed class Escape122VideoServiceTests {

  [Test]
  public void OpensStepsRemuxesAndConvertsAnIndexedEscape122Film() {
    using var scratch = new ScratchFolder("escape122-video");
    var stream = new MediaStreamInfo {
      Index = 0, Kind = MediaStreamKind.Video, Codec = new CodecTag(122),
      Width = 8, Height = 8, BitsPerPixel = 8,
      TimeBase = new Rational(1, 25), FrameRate = new Rational(25, 1),
    };
    // Two palette entries (black, red), then a solid index-one superblock.
    byte[] first = [0x16, 1, 0, 0, 20, 0, 0, 0, 6, 0, 0, 0, 0, 63, 0, 0, 0x3C, 0xE0, 0xFF, 0x7F];
    // No palette update; one skipped superblock.
    byte[] second = [0x16, 1, 0, 0, 11, 0, 0, 0, 0, 0, 1];
    var source = new FileInfo(Path.Combine(scratch.Directory.FullName, "source.rpl"));
    File.WriteAllBytes(source.FullName, VideoFormatRegistry.Mux(VideoFormat.Rpl, [stream],
      [new CodedPacket(0, first, 0, 0, IsKeyFrame: true), new CodedPacket(0, second, 1, 1)]));
    var expected = new byte[8 * 8 * 3];
    for (var i = 0; i < expected.Length; i += 3)
      expected[i] = 255;

    var opened = VideoService.Open(source);
    Assert.That(opened, Is.Not.Null);
    Assert.That(opened!.FrameCount, Is.EqualTo(2));
    Assert.That(opened.Frame(1)!.ToRgb24(), Is.EqualTo(expected));
    Assert.That(opened.Frame(0)!.ToRgb24(), Is.EqualTo(expected));

    var copy = new FileInfo(Path.Combine(scratch.Directory.FullName, "copy.rpl"));
    var remux = VideoService.Convert(source, VideoFormat.Rpl, null, copy, overwrite: false);
    Assert.That(remux.Succeeded, Is.True, remux.Message);
    Assert.That(VideoFormatRegistry.DecodeFrames(copy).Select(f => f.Image.ToRgb24()),
      Is.EqualTo(new[] { expected, expected }));

    var converted = new FileInfo(Path.Combine(scratch.Directory.FullName, "converted.avi"));
    var transcode = VideoService.Convert(source, VideoFormat.Avi, CodecTag.FromCharacters("ZMBV"), converted, overwrite: false);
    Assert.That(transcode.Succeeded, Is.True, transcode.Message);
    Assert.That(VideoFormatRegistry.DecodeFrames(converted).Select(f => f.Image.ToRgb24()),
      Is.EqualTo(new[] { expected, expected }));
  }
}
