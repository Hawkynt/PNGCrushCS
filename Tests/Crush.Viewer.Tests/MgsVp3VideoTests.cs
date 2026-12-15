using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FileFormat.Core;
using Hawkynt.FileFormats.Video;

namespace Crush.Viewer.Tests;

[TestFixture]
public sealed class MgsVp3VideoTests {

  [Test]
  public void ExtractedVp3MovieOpensStepsAndConvertsButCannotBeWritten() {
    using var scratch = new ScratchFolder("mgsts-viewer");
    const int width = 32;
    const int height = 32;
    const int count = 3;
    var encoder = VideoFormatRegistry.CreateEncoder(new MediaStreamInfo {
      Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("VP31"),
      Width = width, Height = height, FrameRate = new(25, 1), TimeBase = new(1, 25),
    });
    var packets = new List<CodedPacket>();
    for (var i = 0; i < count; ++i) {
      Assert.That(encoder.TryEncode(ViewerTestPictures.Flat(width, height, (byte)(50 + i * 30), 80, 120), i, out var packet), Is.True);
      packets.Add(packet);
    }
    var decoder = VideoFormatRegistry.CreateDecoder(encoder.DescribeStream());
    var expected = new List<byte[]>();
    foreach (var packet in packets) {
      Assert.That(decoder.TryDecode(packet, out var frame), Is.True);
      expected.Add(frame.ToRgb24());
    }

    var file = new FileInfo(Path.Combine(scratch.Directory.FullName, "clip.vp3"));
    using (var output = file.Create()) {
      var header = new byte[80];
      _Write(header, 0, 14);
      _Write(header, 4, 80);
      _Write(header, 12, 52);
      _Write(header, 28, count);
      _Write(header, 32, 0x41c80000);
      _Write(header, 36, width);
      _Write(header, 40, height);
      "13PV"u8.CopyTo(header.AsSpan(56));
      output.Write(header);
      foreach (var packet in packets) {
        var chunk = new byte[(16 + packet.Data.Length + 15) & ~15];
        _Write(chunk, 0, 14);
        _Write(chunk, 4, (uint)chunk.Length);
        _Write(chunk, 12, (uint)packet.Data.Length);
        packet.Data.Span.CopyTo(chunk.AsSpan(16));
        output.Write(chunk);
      }
    }

    var document = VideoService.Open(file);
    Assert.That(document, Is.Not.Null);
    Assert.That(document!.FrameCount, Is.EqualTo(count));
    Assert.That(document.FramesPerSecond, Is.EqualTo(25).Within(0.001));
    for (var i = count - 1; i >= 0; --i)
      Assert.That(document.Frame(i)!.ToRgb24(), Is.EqualTo(expected[i]));

    var avi = new FileInfo(Path.Combine(scratch.Directory.FullName, "copy.avi"));
    var remux = VideoService.Convert(file, VideoFormat.Avi, null, avi, overwrite: false);
    Assert.That(remux.Succeeded, Is.True, remux.Message);
    Assert.That(VideoFormatRegistry.ReadPackets(File.ReadAllBytes(avi.FullName)).Select(p => p.Data.ToArray()),
      Is.EqualTo(packets.Select(p => p.Data.ToArray())));

    var converted = new FileInfo(Path.Combine(scratch.Directory.FullName, "lossless.avi"));
    var result = VideoService.Convert(file, VideoFormat.Avi, CodecTag.FromCharacters("ZMBV"), converted, overwrite: false);
    Assert.That(result.Succeeded, Is.True, result.Message);
    Assert.That(VideoFormatRegistry.DecodeFrames(new FileInfo(converted.FullName)).Select(f => f.Image.ToRgb24()).ToArray(),
      Is.EqualTo(expected));

    var unsupported = new FileInfo(Path.Combine(scratch.Directory.FullName, "copy.vp3"));
    result = VideoService.Convert(file, VideoFormat.MgsVp3, null, unsupported, overwrite: false);
    Assert.That(result.Succeeded, Is.False);
    Assert.That(result.Message, Does.Contain("No muxer"));
  }

  private static void _Write(byte[] data, int offset, uint value)
    => BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(offset), value);
}
