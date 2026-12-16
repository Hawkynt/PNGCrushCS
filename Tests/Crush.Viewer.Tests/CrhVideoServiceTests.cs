using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FileFormat.Core;
using Hawkynt.FileFormats.Video;

namespace Crush.Viewer.Tests;

[TestFixture]
public sealed class CrhVideoServiceTests {

  [Test]
  public void CrhOpensStepsCopiesAndConverts() {
    using var scratch = new ScratchFolder("video-crh");
    var file = new FileInfo(Path.Combine(scratch.Directory.FullName, "clip.crh"));
    var data = _Clip();
    File.WriteAllBytes(file.FullName, data);
    var document = VideoService.Open(file);
    Assert.That(document, Is.Not.Null);
    Assert.That(document!.FrameCount, Is.EqualTo(2));
    var second = document.Frame(1)!.ToRgb24();
    Assert.That(second[2], Is.EqualTo(255));
    Assert.That(document.Frame(0)!.ToRgb24()[2], Is.Zero);

    var copy = new FileInfo(Path.Combine(scratch.Directory.FullName, "copy.crh"));
    var remux = VideoService.Convert(file, VideoFormat.Crh, null, copy, overwrite: false);
    Assert.That(remux.Succeeded, Is.True, remux.Message);
    Assert.That(File.ReadAllBytes(copy.FullName), Is.EqualTo(data));

    var avi = new FileInfo(Path.Combine(scratch.Directory.FullName, "copy.avi"));
    var converted = VideoService.Convert(file, VideoFormat.Avi, CodecTag.FromCharacters("ZMBV"), avi, overwrite: false);
    Assert.That(converted.Succeeded, Is.True, converted.Message);
    var frames = VideoFormatRegistry.DecodeFrames(avi).ToArray();
    Assert.That(frames, Has.Length.EqualTo(2));
    Assert.That(frames[1].Image.ToRgb24(), Is.EqualTo(second));
  }

  private static byte[] _Clip() {
    using var output = new MemoryStream();
    var header = new byte[54];
    BinaryPrimitives.WriteUInt16LittleEndian(header, 1);
    BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(2), 15000);
    BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(16), 1);
    BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(26), 16);
    BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(50), 2);
    BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(52), 15);
    output.Write(header);
    for (var frame = 0; frame < 2; ++frame) {
      output.Write(new byte[1002]);
      var planes = new[] { _Plane(16), _Plane(16), _Plane(frame * 31) };
      var map = new byte[362];
      map[0] = map[1] = 0x28;
      var prefix = new byte[16];
      BinaryPrimitives.WriteInt32LittleEndian(prefix, 20 + planes.Sum(p => p.Length) + map.Length);
      for (var i = 0; i < 3; ++i)
        BinaryPrimitives.WriteInt32LittleEndian(prefix.AsSpan(4 + 4 * i), planes[i].Length);
      output.Write(prefix);
      foreach (var plane in planes)
        output.Write(plane);
      var tileLength = new byte[4];
      BinaryPrimitives.WriteInt32LittleEndian(tileLength, map.Length);
      output.Write(tileLength);
      output.Write(map);
    }
    return output.ToArray();
  }

  private static byte[] _Plane(int value) {
    var bytes = new List<byte>();
    var position = 0;
    for (var remaining = 64000; remaining > 0;) {
      var count = Math.Min(255, remaining);
      var command = value << 1 | count << 6;
      for (var i = 0; i < 14; ++i, ++position) {
        if ((position & 7) == 0)
          bytes.Add(0);
        bytes[^1] |= (byte)((command >> i & 1) << (position & 7));
      }
      remaining -= count;
    }
    return bytes.ToArray();
  }
}
