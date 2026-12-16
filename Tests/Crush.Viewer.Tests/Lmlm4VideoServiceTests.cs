using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FileFormat.Core;
using FileFormat.Mpeg4Video;
using Hawkynt.FileFormats.Video;

namespace Crush.Viewer.Tests;

[TestFixture]
public sealed class Lmlm4VideoServiceTests {

  [Test]
  public void ConstructedRecorderClipOpensStepsAndConvertsOutButIsNotWritable() {
    using var scratch = new ScratchFolder("lmlm4-video");
    var encoder = VideoFormatRegistry.CreateEncoder(new() {
      Index = 0,
      Kind = MediaStreamKind.Video,
      Codec = CodecTag.FromCharacters("mp4v"),
      Width = 32,
      Height = 24,
      FrameRate = new Rational(25, 1),
    });
    var packets = new List<CodedPacket>();
    for (var i = 0; i < 3; ++i)
      if (encoder.TryEncode(ViewerTestPictures.Flat(32, 24, (byte)(60 + i * 30), 120, 80), i, out var packet))
        packets.Add(packet);
    packets.AddRange(encoder.Flush());

    var raw = VideoFormatRegistry.Mux(VideoFormat.Mpeg4Video, [encoder.DescribeStream()], packets);
    var rawPackets = Mpeg4VideoContainer.ReadPackets(Mpeg4VideoContainer.FromBytes(raw)).ToArray();
    var recording = new MemoryStream();
    foreach (var packet in rawPackets) {
      var size = packet.Data.Length + 8;
      var record = new byte[(size + 511) & ~511];
      BinaryPrimitives.WriteUInt16BigEndian(record.AsSpan(2), packet.IsKeyFrame ? (ushort)0 : (ushort)1);
      BinaryPrimitives.WriteUInt32BigEndian(record.AsSpan(4), (uint)size);
      packet.Data.Span.CopyTo(record.AsSpan(8));
      recording.Write(record);
    }

    var file = new FileInfo(Path.Combine(scratch.Directory.FullName, "clip.lmlm4"));
    File.WriteAllBytes(file.FullName, recording.ToArray());
    Assert.That(VideoFormatRegistry.Detect(file), Is.EqualTo(VideoFormat.Lmlm4));
    var expected = VideoFormatRegistry.DecodeFrames(raw).Select(f => f.Image.ToRgb24()).ToArray();
    var video = VideoService.Open(file);
    Assert.That(video, Is.Not.Null);
    Assert.That(video!.FrameCount, Is.EqualTo(3));
    Assert.That(video.Frame(2)!.ToRgb24(), Is.EqualTo(expected[2]));
    Assert.That(video.Frame(0)!.ToRgb24(), Is.EqualTo(expected[0]));

    var target = new FileInfo(Path.Combine(scratch.Directory.FullName, "converted.m4v"));
    var result = VideoService.Convert(file, VideoFormat.Mpeg4Video, codec: null, target, overwrite: false);
    Assert.That(result.Succeeded, Is.True, result.Message);
    Assert.That(VideoFormatRegistry.DecodeFrames(new FileInfo(target.FullName)).Select(f => f.Image.ToRgb24()), Is.EqualTo(expected));
    Assert.That(VideoService.WritableContainers.Select(e => e.Format), Does.Not.Contain(VideoFormat.Lmlm4));
  }
}
