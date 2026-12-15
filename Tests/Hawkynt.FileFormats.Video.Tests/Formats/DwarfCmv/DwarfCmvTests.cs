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

  [Test]
  public void TruncatedChunkAndPartialGridAreRejected() {
    Assert.Throws<InvalidDataException>(() => VideoFormatRegistry.ReadPackets(_Fixture(10000, false, new byte[8], true)).ToArray());
    Assert.Throws<InvalidDataException>(() => VideoFormatRegistry.ReadPackets(_Fixture(10000, false, new byte[7])).ToArray());
  }
}
