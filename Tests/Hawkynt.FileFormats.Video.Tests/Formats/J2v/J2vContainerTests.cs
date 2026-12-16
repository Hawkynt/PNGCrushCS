using System;
using System.Buffers.Binary;
using System.IO;
using System.IO.Compression;
using System.Linq;
using FileFormat.Core;
using FileFormat.J2v;
using Hawkynt.FileFormats.Video;

namespace Hawkynt.FileFormats.Video.Tests.Formats.J2v;

[TestFixture]
public sealed class J2vContainerTests {

  [Test]
  [Category("Unit")]
  public void InterleavedStreamsYieldTimedFramesAndPaletteChanges() {
    var file = Fixture();
    var container = J2vContainer.FromBytes(file);
    var stream = J2vContainer.Streams(container).Single();
    var packets = J2vContainer.ReadPackets(container).ToArray();
    Assert.Multiple(() => {
      Assert.That(VideoFormatRegistry.Detect(file), Is.EqualTo(VideoFormat.J2v));
      Assert.That(stream.CodecId, Is.EqualTo("jazz2"));
      Assert.That(stream.Width, Is.EqualTo(24));
      Assert.That(stream.Height, Is.EqualTo(1));
      Assert.That(stream.TimeBase, Is.EqualTo(new Rational(40, 1000)));
      Assert.That(stream.DeclaredFrameCount, Is.EqualTo(3));
      Assert.That(packets.Select(p => p.PresentationTimestamp), Is.EqualTo(new long?[] { 0, 1, 2 }));
      Assert.That(packets.Select(p => p.IsKeyFrame), Is.EqualTo(new[] { true, false, false }));
      Assert.That(packets[0].Fragments, Is.EqualTo(new[] { 0, 3, 3, 3 }));
      Assert.That(packets[1].Fragments, Is.EqualTo(new[] { 0, 3, 5, 6 }));
    });
    var decoder = VideoFormatRegistry.CreateDecoder(stream);
    byte[][] expected = [new byte[] { 10, 20, 30 }, new byte[] { 40, 50, 60 }, new byte[] { 40, 50, 60 }];
    for (var i = 0; i < packets.Length; ++i) {
      Assert.That(decoder.TryDecode(packets[i], out var picture), Is.True);
      Assert.That(picture.PixelData.ToArray(), Is.EqualTo(Enumerable.Range(0, 24).SelectMany(_ => expected[i]).ToArray()));
    }
  }

  [Test]
  [Category("Unit")]
  public void PacketCopyPreservesAllFourFragmentsAndTiming() {
    var container = J2vContainer.FromBytes(Fixture());
    var packets = J2vContainer.ReadPackets(container).ToArray();
    var remux = VideoIO.Mux<J2vWriter>(J2vContainer.Streams(container), packets, J2vContainer.Metadata(container));
    var second = J2vContainer.FromBytes(remux);
    var actual = J2vContainer.ReadPackets(second).ToArray();
    Assert.That(actual, Has.Length.EqualTo(packets.Length));
    for (var i = 0; i < actual.Length; ++i) {
      Assert.That(actual[i].Data.ToArray(), Is.EqualTo(packets[i].Data.ToArray()));
      Assert.That(actual[i].Fragments, Is.EqualTo(packets[i].Fragments));
      Assert.That(actual[i].PresentationTimestamp, Is.EqualTo(packets[i].PresentationTimestamp));
      Assert.That(actual[i].IsKeyFrame, Is.EqualTo(packets[i].IsKeyFrame));
    }
    Assert.That(J2vContainer.Streams(second).Single().ContainerPrivateData.ToArray(),
      Is.EqualTo(J2vContainer.Streams(container).Single().ContainerPrivateData.ToArray()));
  }

  [Test]
  [Category("Unit")]
  public void ProbeAndMalformedLengthsAreRejected() {
    var file = Fixture();
    file[0] ^= 1;
    Assert.That(J2vContainer.MatchesSignature(file), Is.Not.True);
    file[0] ^= 1;
    BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(52), uint.MaxValue);
    Assert.Throws<InvalidDataException>(() => J2vContainer.ReadPackets(J2vContainer.FromBytes(file)).ToArray());
  }

  [Test]
  [Category("Unit")]
  public void CompleteFramesPrecedeTruncationError() {
    var file = Fixture();
    Array.Resize(ref file, file.Length + 5);
    BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(file.Length - 5), 10);
    using var packets = J2vContainer.ReadPackets(J2vContainer.FromBytes(file)).GetEnumerator();
    for (var i = 0; i < 3; ++i)
      Assert.That(packets.MoveNext(), Is.True);
    Assert.Throws<InvalidDataException>(() => packets.MoveNext());
  }

  [Test]
  [Category("Unit")]
  public void LongRunsAndUnfinishedSplitZlibStreamsDecode() {
    var file = Fixture(longRuns: true, split: true, unfinished: true);
    var container = J2vContainer.FromBytes(file);
    var decoder = VideoFormatRegistry.CreateDecoder(J2vContainer.Streams(container).Single());
    var packets = J2vContainer.ReadPackets(container).ToArray();
    Assert.That(packets, Has.Length.EqualTo(3));
    Assert.That(packets[0].Fragments, Is.EqualTo(new[] { 0, 5, 5, 5 }));
    Assert.That(packets[1].Fragments, Is.EqualTo(new[] { 0, 5, 7, 8 }));
    byte[][] expected = [[10, 20, 30], [40, 50, 60], [40, 50, 60]];
    for (var i = 0; i < packets.Length; ++i) {
      Assert.That(decoder.TryDecode(packets[i], out var picture), Is.True);
      Assert.That(picture.ToRgb24(), Is.EqualTo(Enumerable.Range(0, 24).SelectMany(_ => expected[i]).ToArray()));
    }
  }

  [Test]
  [Category("Unit")]
  public void CuttingInsideSecondColorChunkKeepsFirstFrame() {
    var original = J2vContainer.FromBytes(Fixture());
    var file = VideoIO.Mux<J2vWriter>(J2vContainer.Streams(original), J2vContainer.ReadPackets(original));
    var offset = 52;
    // The writer sync-flushes all four logical streams for every packet.
    for (var i = 0; i < 7; ++i)
      offset += 4 + BinaryPrimitives.ReadInt32LittleEndian(file.AsSpan(offset));
    Assert.That(BinaryPrimitives.ReadInt32LittleEndian(file.AsSpan(offset)), Is.GreaterThan(2));
    Array.Resize(ref file, offset + 6);
    using var packets = J2vContainer.ReadPackets(J2vContainer.FromBytes(file)).GetEnumerator();
    Assert.That(packets.MoveNext(), Is.True);
    Assert.That(packets.Current.IsKeyFrame, Is.True);
    Assert.Throws<InvalidDataException>(() => packets.MoveNext());
  }

  [Test]
  [Category("Unit")]
  public void MuxRefusesAudioAndInvalidReferences() {
    var container = J2vContainer.FromBytes(Fixture());
    var stream = J2vContainer.Streams(container).Single();
    Assert.Throws<NotSupportedException>(() => VideoIO.Mux<J2vWriter>([stream,
      new MediaStreamInfo { Index = 1, Kind = MediaStreamKind.Audio }], []));
    var packet = J2vContainer.ReadPackets(container).Skip(1).First();
    var corrupt = packet.Data.ToArray();
    corrupt[packet.Fragments[1]] = 255;
    var decoder = VideoFormatRegistry.CreateDecoder(stream);
    Assert.Throws<InvalidDataException>(() => decoder.TryDecode(packet with { Data = corrupt }, out _));
  }

  internal static byte[] Fixture(bool longRuns = false, bool split = false, bool unfinished = false) {
    var palette = new byte[1024];
    palette[4] = 10; palette[5] = 20; palette[6] = 30;
    var replacement = (byte[])palette.Clone();
    replacement[4] = 40; replacement[5] = 50; replacement[6] = 60;
    byte[][] logical = [
      longRuns ? [1, 0, 24, 0, 128, 1, 129, 24, 0, 128, 0, 128] : [1, 24, 128, 1, 130, 128, 0, 128],
      [0, 0],
      [127],
      [..palette, ..Enumerable.Repeat((byte)1, 24), ..replacement],
    ];
    using var output = new MemoryStream();
    using var writer = new BinaryWriter(output);
    writer.Write("CineFeed"u8);
    writer.Write(0); writer.Write(0x12345678);
    writer.Write(24); writer.Write(1); writer.Write((ushort)8); writer.Write((ushort)40); writer.Write(3);
    foreach (var bytes in logical)
      writer.Write(bytes.Length);
    writer.Write(4096);
    var encoded = logical.Select(bytes => {
      using var compressed = new MemoryStream();
      using (var zlib = new ZLibStream(compressed, CompressionLevel.Optimal, true)) {
        zlib.Write(bytes);
        if (unfinished) {
          zlib.Flush();
          return compressed.ToArray();
        }
      }
      return compressed.ToArray();
    }).ToArray();
    foreach (var bytes in encoded) {
      var count = split ? bytes.Length / 2 : bytes.Length;
      writer.Write(count);
      writer.Write(bytes.AsSpan(0, count));
    }
    if (split)
      foreach (var bytes in encoded) {
        var offset = bytes.Length / 2;
        writer.Write(bytes.Length - offset);
        writer.Write(bytes.AsSpan(offset));
      }
    var file = output.ToArray();
    BinaryPrimitives.WriteInt32LittleEndian(file.AsSpan(8), file.Length);
    return file;
  }
}
