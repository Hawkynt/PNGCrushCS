using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using FileFormat.Core;
using Hawkynt.FileFormats.Video;

namespace Crush.Viewer.Tests;

[TestFixture]
public sealed class IngenientVideoTests {

  [Test]
  public void CameraRecordingOpensStepsAndConvertsButIsNotWritable() {
    using var scratch = new ScratchFolder("ingenient-video");
    var file = new FileInfo(Path.Combine(scratch.Directory.FullName, "camera.cgi"));
    var target = new FileInfo(Path.Combine(scratch.Directory.FullName, "camera.mjpg"));
    var refused = new FileInfo(Path.Combine(scratch.Directory.FullName, "copy.cgi"));
    var encoder = VideoFormatRegistry.CreateEncoder(new() {
      Index = 0,
      Kind = MediaStreamKind.Video,
      Codec = CodecTag.FromCharacters("MJPG"),
      Width = 16,
      Height = 8,
      FrameRate = new Rational(25, 1),
      TimeBase = new Rational(1, 25),
    });

    using (var output = file.Create())
      for (var i = 0; i < 3; ++i) {
        Assert.That(encoder.TryEncode(ViewerTestPictures.Flat(16, 8, (byte)(40 * i), 120, 80), i, out var packet), Is.True);
        var header = new byte[48];
        "MJPG"u8.CopyTo(header);
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(4), (uint)packet.Data.Length);
        BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(8), 16);
        BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(10), 8);
        output.Write(header);
        output.Write(packet.Data.Span);
      }

    var video = VideoService.Open(file);
    Assert.That(video, Is.Not.Null);
    Assert.That(video!.FrameCount, Is.EqualTo(3));
    Assert.That(video.FramesPerSecond, Is.EqualTo(25));
    var last = video.Frame(2)!.ToRgb24();
    Assert.That(video.Frame(0)!.ToRgb24(), Is.Not.EqualTo(last));
    Assert.That(video.Frame(2)!.ToRgb24(), Is.EqualTo(last));

    var conversion = VideoService.Convert(file, VideoFormat.Mjpeg, null, target, overwrite: false);
    Assert.That(conversion.Succeeded, Is.True, conversion.Message);
    Assert.That(VideoFormatRegistry.DecodeFrames(target).Select(f => f.Image.ToRgb24()).Last(), Is.EqualTo(last));

    Assert.That(VideoService.WritableContainers.Select(e => e.Format), Does.Not.Contain(VideoFormat.Ingenient));
    Assert.That(VideoService.Convert(file, VideoFormat.Ingenient, null, refused, overwrite: false).Succeeded, Is.False);
    Assert.That(File.Exists(refused.FullName), Is.False);
  }
}
