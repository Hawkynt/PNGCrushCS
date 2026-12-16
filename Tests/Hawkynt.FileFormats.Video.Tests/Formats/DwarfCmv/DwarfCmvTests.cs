using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using FileFormat.Core;
using FileFormat.DwarfCmv;

namespace Hawkynt.FileFormats.Video.Tests.Formats.DwarfCmv;

[TestFixture]
public sealed class DwarfCmvTests {
  private static byte[] _Zip(byte[] data) {
    using var output = new MemoryStream();
    using (var zlib = new ZLibStream(output, CompressionLevel.Optimal, true))
      zlib.Write(data);
    return output.ToArray();
  }

  private static byte[] _Fixture(int version, bool wrapped, byte[] grids, bool badLength = false) {
    using var output = new MemoryStream();
    using var writer = new BinaryWriter(output);
    writer.Write(version);
    writer.Write(2);
    writer.Write(2);
    writer.Write(0);
    if (version == 10001) {
      writer.Write(1);
      var name = new byte[50];
      "bell"u8.CopyTo(name);
      writer.Write(name);
      for (var i = 0; i < 3200; ++i)
        writer.Write(i == 16 ? 0 : -1);
    }
    var compressed = _Zip(grids);
    writer.Write(compressed.Length + (badLength ? 1 : 0));
    writer.Write(compressed);
    return wrapped ? _Zip(output.ToArray()) : output.ToArray();
  }

  [TestCase(10000, false)]
  [TestCase(10001, false)]
  [TestCase(10000, true)]
  [TestCase(10001, true)]
  [TestCase(10005, false)]
  public void GridsTimingAndHeaderSurviveRemux(int version, bool wrapped) {
    byte[] grids = [65, 66, 67, 68, 0x41, 0x10, 0x02, 0x3f, 69, 70, 71, 72, 1, 2, 3, 4];
    var file = _Fixture(version, wrapped, grids);
    Assert.That(VideoFormatRegistry.Detect(file), Is.EqualTo(VideoFormat.DwarfCmv));
    var stream = VideoFormatRegistry.ReadStreams(file).Single();
    Assert.That(stream.Width, Is.EqualTo(16));
    Assert.That(stream.Height, Is.EqualTo(24));
    Assert.That(stream.TimeBase, Is.EqualTo(new Rational(2, 100)));
    var packets = VideoFormatRegistry.ReadPackets(file).ToArray();
    Assert.That(packets.SelectMany(p => p.Data.ToArray()), Is.EqualTo(grids));
    Assert.That(packets.Select(p => p.PresentationTimestamp), Is.EqualTo(new long?[] { 0, 1 }));
    Assert.That(packets.All(p => p.IsKeyFrame && p.Duration == 1 && p.DecodeTimestamp == p.PresentationTimestamp), Is.True);
    var remux = VideoFormatRegistry.Mux(VideoFormat.DwarfCmv, [stream], packets);
    Assert.That(VideoFormatRegistry.ReadStreams(remux).Single().ContainerPrivateData.ToArray(), Is.EqualTo(stream.ContainerPrivateData.ToArray()));
    Assert.That(VideoFormatRegistry.ReadPackets(remux).SelectMany(p => p.Data.ToArray()), Is.EqualTo(grids));
    Assert.That(VideoFormatRegistry.DecodeFrames(remux).First().Image.Height, Is.EqualTo(24));
    var grid = FileFormat.Codecs.DwarfCmvVideoDecoder.Create(stream).ReadGrid(packets[0]);
    Assert.That(grid.GetCell(1, 0).CodePoint, Is.EqualTo(67));
    Assert.That(grid.GetCell(0, 1).CodePoint, Is.EqualTo(66));
    Assert.That(grid.GetCell(0, 0).Foreground, Is.EqualTo(9));
    Assert.That(grid.GetCell(0, 1).Background, Is.EqualTo(2));
    Array.Clear(file, 0, Math.Min(16, file.Length));
    Assert.That(DwarfCmvContainer.MatchesSignature(file), Is.Not.True);
  }


  // Captured from BenLubar/df2014 a0f82c11e11636a6116051cf6c79675b51845874:
  // Go's NewCompression1Writer emits two separate chunks, then NewReader reports
  // a 2x2 grid, 30 ms per frame, and the cells below (termbox colours mapped to EGA).
  // The harness wrote the documented headers and used Go's zlib for the CCMV wrapper.
  [TestCase(10000, false, "ECcAAAIAAAACAAAAAwAAABQAAAB4nHJ0cnZxFGCyBwQAAP//CDsBnRQAAAB4nHJ1c/dgZGJmAQQAAP//B0ABJQ==")]
  [TestCase(10000, true, "eJwSUGdgYGKAYGYGBgYRBgaGijlFJUVlhSIJm9hZGBj+/+ewZpwLFS8t/p6QkpTGCBZnd2BUBQQAAP//cwsPKw==")]
  [TestCase(10001, true, "eJzszD0OAXEAxNH5I1mtZK8gDqFxlM0G1TbWRxyGS7icciVoFUL5XjLNr5jZIhnltXGSkqTddF2+MvzoHx8AAAAAAAAAAAAAAAB8Vic5X/pDf9rVza2aJMMwXZbrux/392bdbsuzV6syfwQAAP//8rrdrw==")]
  public void CapturedGoReferenceGridsAndSoundHeader(int version, bool wrapped, string base64) {
    var file = Convert.FromBase64String(base64);
    Assert.That(VideoFormatRegistry.Detect(file), Is.EqualTo(VideoFormat.DwarfCmv));
    var stream = VideoFormatRegistry.ReadStreams(file).Single();
    Assert.That((stream.Width, stream.Height), Is.EqualTo((16, 24)));
    Assert.That(stream.TimeBase, Is.EqualTo(new Rational(3, 100)));
    Assert.That(stream.FrameRate, Is.EqualTo(new Rational(100, 3)));
    var header = stream.ContainerPrivateData.ToArray();
    Assert.That(header[0], Is.EqualTo(wrapped ? 1 : 0));
    Assert.That(System.Buffers.Binary.BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(1)), Is.EqualTo(version));
    if (version == 10001) {
      Assert.That(header.Length, Is.EqualTo(1 + 20 + 50 + 200 * 16 * 4));
      Assert.That(System.Buffers.Binary.BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(17)), Is.EqualTo(1));
      Assert.That(header.AsSpan(21, 4).ToArray(), Is.EqualTo("bell"u8.ToArray()));
      Assert.That(System.Buffers.Binary.BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(71)), Is.EqualTo(-1));
      Assert.That(System.Buffers.Binary.BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(71 + 16 * 4)), Is.Zero);
    }
    var packets = VideoFormatRegistry.ReadPackets(file).ToArray();
    Assert.That(packets.Length, Is.EqualTo(2));
    Assert.That(packets.Select(p => p.PresentationTimestamp), Is.EqualTo(new long?[] { 0, 1 }));
    Assert.That(packets.All(p => p.IsKeyFrame && p.Duration == 1 && p.DecodeTimestamp == p.PresentationTimestamp), Is.True);
    var decoder = FileFormat.Codecs.DwarfCmvVideoDecoder.Create(stream);
    // Captured row-major cells: character, EGA foreground (including intensity), EGA background.
    (int Code, int Foreground, int Background)[][] expected = [
      [(65, 9, 0), (67, 2, 0), (66, 0, 2), (68, 7, 7)],
      [(69, 1, 0), (71, 3, 0), (70, 2, 0), (72, 4, 0)],
    ];
    void CheckGrids(CodedPacket[] frames) {
      Assert.That(frames.Length, Is.EqualTo(expected.Length));
      for (var n = 0; n < frames.Length; ++n) {
        var grid = decoder.ReadGrid(frames[n]);
        var cells = Enumerable.Range(0, 4).Select(i => grid.GetCell(i % 2, i / 2))
          .Select(c => ((int)c.CodePoint, (int)c.Foreground, (int)c.Background));
        Assert.That(cells, Is.EqualTo(expected[n]));
      }
    }
    CheckGrids(packets);
    var remux = VideoFormatRegistry.Mux(VideoFormat.DwarfCmv, [stream], packets);
    Assert.That(VideoFormatRegistry.ReadStreams(remux).Single().ContainerPrivateData.ToArray(), Is.EqualTo(header));
    var remuxed = VideoFormatRegistry.ReadPackets(remux).ToArray();
    Assert.That(remuxed.SelectMany(p => p.Data.ToArray()), Is.EqualTo(packets.SelectMany(p => p.Data.ToArray())));
    CheckGrids(remuxed);
  }

  [Test]
  public void TruncatedChunkAndPartialGridAreRejected() {
    Assert.Throws<InvalidDataException>(() => VideoFormatRegistry.ReadPackets(_Fixture(10000, false, new byte[8], true)).ToArray());
    Assert.Throws<InvalidDataException>(() => VideoFormatRegistry.ReadPackets(_Fixture(10000, false, new byte[7])).ToArray());
  }
}
