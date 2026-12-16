using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using FileFormat.Core;
using FileFormat.Cyclemania;
using Hawkynt.FileFormats.Video;

namespace FileFormat.Cyclemania.Tests;

[TestFixture]
public sealed class CyclemaniaTests {
  private static (byte[] Hed, byte[] Col, byte[] Frm, byte[] Vid) _Film() {
    byte[] hed = [3, 0, 0, 0, 4, 0, 1, 0, 7, 0, 0, 0, 3, 0, 0, 0, 1, 0, 0, 0];
    var col = new byte[776];
    BinaryPrimitives.WriteInt32LittleEndian(col, 768);
    col[11] = 63;
    byte[] frm = [5, 0, 0, 0, 4, 1, 2, 3, 4];
    byte[] vid = [0x82, 0x42, 5, 0x84];
    return (hed, col, frm, vid);
  }

  [Test]
  public void IndexedQuartetPreservesPacketsAndConfiguration() {
    var (hed, col, frm, vid) = _Film();
    var film = CyclemaniaContainer.Open(hed, col, frm, vid);
    var stream = CyclemaniaContainer.Streams(film).Single();
    var packets = CyclemaniaContainer.ReadPackets(film).ToArray();
    Assert.Multiple(() => {
      Assert.That((stream.Width, stream.Height, stream.BitsPerPixel), Is.EqualTo((4, 1, 8)));
      Assert.That(stream.CodecId, Is.EqualTo("cyclemania"));
      Assert.That(stream.DeclaredFrameCount, Is.EqualTo(3));
      Assert.That(packets.Select(p => p.Data.ToArray()), Is.EqualTo(new byte[][] { [4, 1, 2, 3, 4], [0x82, 0x42, 5], [0x84] }));
      Assert.That(packets.Select(p => p.IsKeyFrame), Is.EqualTo(new[] { true, false, false }));
    });
    var writer = CyclemaniaWriter.Create([stream], VideoMetadata.Empty);
    foreach (var packet in packets)
      writer.WritePacket(packet);
    var files = writer.FinishFiles("Film.HED");
    Assert.That(files.Select(f => f.Data), Is.EqualTo(new[] { hed, col, frm, vid }));
  }

  [Test]
  public void TruncatedVidReturnsCompleteFramesBeforeError() {
    var (hed, col, frm, vid) = _Film();
    var film = CyclemaniaContainer.Open(hed, col, frm, vid[..2]);
    using var packets = CyclemaniaContainer.ReadPackets(film).GetEnumerator();
    Assert.That(packets.MoveNext(), Is.True);
    Assert.Throws<InvalidDataException>(() => packets.MoveNext());
  }

  [Test]
  public void FileRegistryReadsCaseInsensitiveCompanions() {
    var (hed, col, frm, vid) = _Film();
    var directory = Directory.CreateTempSubdirectory();
    try {
      var file = new FileInfo(Path.Combine(directory.FullName, "Film.HED"));
      File.WriteAllBytes(file.FullName, hed);
      File.WriteAllBytes(Path.Combine(directory.FullName, "film.COL"), col);
      File.WriteAllBytes(Path.Combine(directory.FullName, "FILM.frm"), frm);
      File.WriteAllBytes(Path.Combine(directory.FullName, "Film.vid"), vid);
      var bytes = VideoFormatRegistry.ReadFile(file);
      Assert.That(VideoFormatRegistry.ReadPackets(bytes).Count(), Is.EqualTo(3));
      File.Delete(Path.Combine(directory.FullName, "film.COL"));
      Assert.That(Assert.Throws<FileNotFoundException>(() => CyclemaniaContainer.FromFile(file))!.Message, Does.Contain(".col"));
    } finally {
      directory.Delete(true);
    }
  }

  [Test]
  public void RleCopiesRepeatsAndSkipsPreviousIndices() {
    byte[] raster = [1, 2, 3, 4, 5, 6];
    CyclemaniaRle.Apply([2, 8, 9, 0x82, 0x42, 7], raster);
    Assert.That(raster, Is.EqualTo(new byte[] { 8, 9, 3, 4, 7, 7 }));
  }

  [TestCase(new byte[] { 2, 1 })]
  [TestCase(new byte[] { 0x41 })]
  [TestCase(new byte[] { 0x85 })]
  public void RleRejectsTruncationOrRasterOverrun(byte[] data)
    => Assert.Throws<InvalidDataException>(() => CyclemaniaRle.Apply(data, new byte[4]));

  [Test]
  public void MissingIndexIsRefused() {
    var (hed, col, frm, vid) = _Film();
    Assert.Throws<NotSupportedException>(() => CyclemaniaContainer.Open(hed[..12], col, frm, vid));
  }
}
