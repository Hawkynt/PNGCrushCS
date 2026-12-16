using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FileFormat.Core;
using Hawkynt.FileFormats.Images;
using Hawkynt.FileFormats.Video;

namespace Crush.Viewer.Tests;

[TestFixture]
public sealed class KsvVideoConversionTests {

  [Test]
  public void KsvOpensStepsAndExtractsPicturesButIsNotAnOutputFormat() {
    using var scratch = new ScratchFolder("video-ksv");
    const int width = 32, height = 16;
    var encoder = VideoFormatRegistry.CreateEncoder(new MediaStreamInfo {
      Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("mp4v"),
      Width = width, Height = height, FrameRate = new Rational(20, 1),
    });
    var packets = new List<CodedPacket>();
    for (var i = 0; i < 2; ++i)
      if (encoder.TryEncode(ViewerTestPictures.Flat(width, height, (byte)(80 + i * 40), 90, 100), i, out var packet))
        packets.Add(packet);
    packets.AddRange(encoder.Flush());
    Assert.That(packets, Has.Count.EqualTo(2));

    var elementary = VideoFormatRegistry.Mux(VideoFormat.Mpeg4Video, [encoder.DescribeStream()], packets);
    var expected = VideoFormatRegistry.DecodeFrames(elementary).Select(f => f.Image.ToRgb24()).ToArray();
    Assert.That(expected, Has.Length.EqualTo(2));
    var pictures = VideoFormatRegistry.ReadPackets(elementary).ToArray();

    using var movie = new MemoryStream();
    var header = new byte[64];
    "KSV1"u8.CopyTo(header);
    BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(4), 256);
    header[7] = 16;
    BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(8), width);
    BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(10), height);
    BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(16), (uint)pictures.Length);
    BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(24), 10);
    BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(26), 2);
    BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(28), width * height * 2);
    movie.Write(header);

    foreach (var picture in pictures) {
      var length = 8 + picture.Data.Length;
      var aligned = (length + 3) & ~3;
      var block = new byte[4 + aligned];
      BinaryPrimitives.WriteUInt32LittleEndian(block, (uint)block.Length);
      BinaryPrimitives.WriteUInt32LittleEndian(block.AsSpan(4), (uint)length);
      "XV"u8.CopyTo(block.AsSpan(8));
      block[11] = (byte)(picture.Data.Length & 3);
      picture.Data.Span.CopyTo(block.AsSpan(12));
      movie.Write(block);
    }
    movie.Write(new byte[4]);
    var bytes = movie.ToArray();
    BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(12), (uint)bytes.Length);
    var source = new FileInfo(Path.Combine(scratch.Directory.FullName, "clip.ksv"));
    File.WriteAllBytes(source.FullName, bytes);

    var document = VideoService.Open(source);
    Assert.That(document, Is.Not.Null);
    Assert.That(document!.FrameCount, Is.EqualTo(2));
    Assert.That(document.FramesPerSecond, Is.EqualTo(20).Within(0.001));
    Assert.That(document.Frame(1)!.ToRgb24(), Is.EqualTo(expected[1]));
    Assert.That(document.Frame(0)!.ToRgb24(), Is.EqualTo(expected[0]));

    var target = new FileInfo(Path.Combine(scratch.Directory.FullName, "clip.m4v"));
    var result = VideoService.Convert(source, VideoFormat.Mpeg4Video, null, target, overwrite: false);
    Assert.That(result.Succeeded, Is.True, result.Message);
    Assert.That(File.ReadAllBytes(target.FullName), Is.EqualTo(elementary));
    Assert.That(VideoService.WritableContainers.Select(e => e.Format), Does.Not.Contain(VideoFormat.Ksv));
  }
}
