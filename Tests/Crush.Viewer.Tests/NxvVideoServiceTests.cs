using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using FileFormat.Core;
using Hawkynt.FileFormats.Images;
using Hawkynt.FileFormats.Video;

namespace Crush.Viewer.Tests;

[TestFixture]
public sealed class NxvVideoServiceTests {

  [Test]
  public void NxvOpensStepsBackwardRemuxesAndExportsAPicture() {
    using var scratch = new ScratchFolder("nxv-video");
    var file = new FileInfo(Path.Combine(scratch.Directory.FullName, "clip.nxv"));
    var data = new byte[512 + 2 * (512 + 8)];
    "NXV File"u8.CopyTo(data);
    "1.0.0"u8.CopyTo(data.AsSpan(12));
    data[20] = 2;
    data[21] = 2;
    data[23] = 0x87;
    data[0x87] = 1;
    "RIFF"u8.CopyTo(data.AsSpan(512));
    "WAVEfmt "u8.CopyTo(data.AsSpan(520));
    BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(528), 16);
    BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(532), 0x55);
    BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(534), 1);
    BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(536), 22050);
    BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(540), 5000);
    for (var i = 0; i < 2; ++i) {
      var at = 512 + i * 520;
      BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(at + 504), (uint)i);
      BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(at + 508), 8);
      for (var pixel = 0; pixel < 4; ++pixel)
        BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(at + 512 + pixel * 2), i == 0 ? (ushort)0xF800 : (ushort)0x001F);
    }
    File.WriteAllBytes(file.FullName, data);

    var red = Enumerable.Range(0, 4).SelectMany(_ => new byte[] { 255, 0, 0 }).ToArray();
    var blue = Enumerable.Range(0, 4).SelectMany(_ => new byte[] { 0, 0, 255 }).ToArray();
    var video = VideoService.Open(file);
    Assert.That(video, Is.Not.Null);
    Assert.That(video!.FrameCount, Is.EqualTo(2));
    Assert.That(video.FramesPerSecond, Is.EqualTo(10).Within(0.001));
    Assert.That(video.Frame(1)!.ToRgb24(), Is.EqualTo(blue));
    Assert.That(video.Frame(0)!.ToRgb24(), Is.EqualTo(red));
    Assert.That(VideoService.WritableContainers.Any(e => e.Name == "Nxv"), Is.True);

    var recording = new FileInfo(Path.Combine(scratch.Directory.FullName, "copy.nxv"));
    var remux = VideoService.Convert(file, VideoFormat.Nxv, codec: null, recording, overwrite: false);
    Assert.That(remux.Succeeded, Is.True, remux.Message);
    Assert.That(File.ReadAllBytes(recording.FullName), Is.EqualTo(data));

    var target = new FileInfo(Path.Combine(scratch.Directory.FullName, "first.png"));
    var result = ConversionService.Convert(file, FormatRegistry.GetEntry(ImageFormat.Png)!, target, overwrite: false);
    Assert.That(result.Succeeded, Is.True, result.Message);
    Assert.That(FormatRegistry.Read(new FileInfo(target.FullName))!.ToRgb24(), Is.EqualTo(red));
  }
}
