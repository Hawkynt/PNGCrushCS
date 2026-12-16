using System;
using System.Buffers.Binary;
using System.IO;
using FileFormat.Core;
using Hawkynt.FileFormats.Images;
using Hawkynt.FileFormats.Video;

namespace Crush.Viewer.Tests;

[TestFixture]
public sealed class MuxVideoServiceTests {

  [Test]
  public void IndexedMovieStepsBackwardsAndRemuxesWithoutChangingBytes() {
    using var scratch = new ScratchFolder("mux-viewer");
    var file = new FileInfo(Path.Combine(scratch.Directory.FullName, "clip.mux"));
    var original = _Movie();
    File.WriteAllBytes(file.FullName, original);
    Assert.That(VideoFormatRegistry.Detect(file), Is.EqualTo(VideoFormat.Mux));
    var opened = VideoService.Open(file);
    Assert.That(opened, Is.Not.Null);
    Assert.That(opened!.FrameCount, Is.EqualTo(2), "Only sync commands represent displayed frames.");
    var first = new byte[] { 10, 0, 0, 10, 0, 0, 10, 0, 0, 10, 0, 0 };
    var second = new byte[] { 20, 0, 0, 20, 0, 0, 20, 0, 0, 20, 0, 0 };
    Assert.That(opened!.Frame(1)!.ToRgb24(), Is.EqualTo(second));
    Assert.That(opened.Frame(0)!.ToRgb24(), Is.EqualTo(first));
    Assert.That(opened.Frame(2), Is.Null);
    Assert.That(opened.FrameCount, Is.EqualTo(2));

    var copy = new FileInfo(Path.Combine(scratch.Directory.FullName, "copy.mux"));
    var remux = VideoService.Convert(file, VideoFormat.Mux, null, copy, overwrite: false);
    Assert.That(remux.Succeeded, Is.True, remux.Message);
    Assert.That(File.ReadAllBytes(copy.FullName), Is.EqualTo(original));

    var png = new FileInfo(Path.Combine(scratch.Directory.FullName, "first.png"));
    var convert = ConversionService.Convert(file, FormatRegistry.GetEntry(ImageFormat.Png)!, png, overwrite: false);
    Assert.That(convert.Succeeded, Is.True, convert.Message);
    png.Refresh();
    Assert.That(png.Exists, Is.True, "The converted PNG must exist on disk.");
    var decoded = FormatRegistry.Read(png);
    Assert.That(decoded, Is.Not.Null, "The converted PNG must be readable.");
    Assert.That(decoded!.ToRgb24(), Is.EqualTo(first));
  }

  private static byte[] _Movie() {
    using var stream = new MemoryStream();
    var header = new byte[44];
    BinaryPrimitives.WriteUInt32LittleEndian(header, 0xAA07);
    BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(4), 44);
    BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(6), 2);
    BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(28), 2);
    BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(30), 2);
    BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(40), uint.MaxValue);
    stream.Write(header);
    for (var frame = 0; frame < 2; ++frame) {
      BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(32 + frame * 4), (uint)stream.Position);
      var palette = new byte[768];
      palette[3] = (byte)(10 * (frame + 1));
      _Chunk(stream, 0x70, palette);
      var picture = new byte[21];
      BinaryPrimitives.WriteUInt32LittleEndian(picture.AsSpan(5), 4);
      BinaryPrimitives.WriteUInt32LittleEndian(picture.AsSpan(9), 4);
      picture.AsSpan(17).Fill(1);
      _Chunk(stream, 0x6F, picture);
      _Chunk(stream, 5, [(byte)frame, 0]);
    }
    _Chunk(stream, 4, []);
    stream.Position = 0;
    stream.Write(header);
    return stream.ToArray();
  }

  private static void _Chunk(Stream stream, byte type, byte[] payload) {
    Span<byte> header = stackalloc byte[6];
    header.Clear();
    header[0] = type;
    BinaryPrimitives.WriteUInt32LittleEndian(header[2..], (uint)payload.Length);
    stream.Write(header);
    stream.Write(payload);
  }
}
