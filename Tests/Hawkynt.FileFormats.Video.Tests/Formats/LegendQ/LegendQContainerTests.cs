using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using FileFormat.Core;
using Hawkynt.FileFormats.Video;

namespace FileFormat.LegendQ.Tests;

[TestFixture]
public sealed class LegendQContainerTests {

  [TestCase(3, 22)]
  [TestCase(4, 26)]
  [TestCase(5, 26)]
  [TestCase(7, 26)]
  [Category("Unit")]
  public void GivenKnownVersion_WhenOpened_ThenDimensionsAndClockAreExposed(int version, int headerSize) {
    var file = _File(version, 1, _Chunk(2, [1, 1]), _Chunk(0xffff, []));
    var stream = LegendQContainer.Streams(LegendQContainer.FromBytes(file)).Single();
    Assert.That(stream.Width, Is.EqualTo(8));
    Assert.That(stream.Height, Is.EqualTo(4));
    Assert.That(stream.FrameRate, Is.EqualTo(new Rational(10, 1)));
    Assert.That(stream.TimeBase, Is.EqualTo(new Rational(1, 10)));
    Assert.That(stream.DeclaredFrameCount, Is.EqualTo(1));
    Assert.That(stream.ContainerPrivateData.Length, Is.EqualTo(headerSize));
    Assert.That(VideoFormatRegistry.Detect(file), Is.EqualTo(VideoFormat.LegendQ));
    file[0] ^= 1;
    Assert.That(LegendQContainer.MatchesSignature(file), Is.Not.True);
  }

  [Test]
  [Category("Unit")]
  public void GivenPaletteAndMethodUpdates_WhenDemuxed_ThenTheyAccompanyTheNextPicture() {
    var palette = _Chunk(1, [1, 2, 3]);
    var method = _Chunk(7, []);
    BinaryPrimitives.WriteUInt32LittleEndian(method.AsSpan(2), uint.MaxValue);
    var first = _Chunk(2, [1, 1, 2, 2]);
    var update = _Chunk(1, [3, 2, 1]);
    var second = _Chunk(3, [0, 0, 0, 0]);
    var file = _File(4, 2, palette, method, first, update, second, _Chunk(0xffff, []));
    var packets = LegendQContainer.ReadPackets(LegendQContainer.FromBytes(file)).ToArray();
    Assert.That(packets, Has.Length.EqualTo(2));
    Assert.That(packets[0].Data.ToArray(), Is.EqualTo(palette.Concat(method).Concat(first).ToArray()));
    Assert.That(packets[1].Data.ToArray(), Is.EqualTo(update.Concat(second).ToArray()));
    Assert.That(packets.Select(p => p.PresentationTimestamp), Is.EqualTo(new long?[] { 0, 1 }));
    Assert.That(packets.Select(p => p.IsKeyFrame), Is.EqualTo(new[] { true, false }));
  }

  [Test]
  [Category("Unit")]
  public void GivenInterleavedFieldsAndPcm_WhenRemuxed_ThenTheOriginalOrderAndBytesSurvive() {
    var wave = new byte[44];
    "RIFF"u8.CopyTo(wave);
    "WAVEfmt "u8.CopyTo(wave.AsSpan(8));
    BinaryPrimitives.WriteUInt32LittleEndian(wave.AsSpan(16), 16);
    BinaryPrimitives.WriteUInt16LittleEndian(wave.AsSpan(20), 1);
    BinaryPrimitives.WriteUInt16LittleEndian(wave.AsSpan(22), 2);
    BinaryPrimitives.WriteUInt32LittleEndian(wave.AsSpan(24), 22050);
    BinaryPrimitives.WriteUInt32LittleEndian(wave.AsSpan(28), 88200);
    BinaryPrimitives.WriteUInt16LittleEndian(wave.AsSpan(32), 4);
    BinaryPrimitives.WriteUInt16LittleEndian(wave.AsSpan(34), 16);
    "data"u8.CopyTo(wave.AsSpan(36));
    var firstField = _Chunk(9, [1, 1]);
    var secondField = _Chunk(11, [2, 2]);
    var file = _File(5, 1, _Chunk(8, wave), firstField, _Chunk(0, [1, 2, 3, 4]),
      secondField, _Chunk(0, [5, 6, 7, 8]), _Chunk(0xffff, []));
    var container = LegendQContainer.FromBytes(file);
    var streams = LegendQContainer.Streams(container);
    var packets = LegendQContainer.ReadPackets(container).ToArray();
    Assert.That(streams, Has.Count.EqualTo(2));
    Assert.That(streams[1].SampleRate, Is.EqualTo(22050));
    Assert.That(streams[1].Channels, Is.EqualTo(2));
    Assert.That(streams[1].BitsPerSample, Is.EqualTo(16));
    Assert.That(packets.Where(p => p.StreamIndex == 1).Select(p => p.PresentationTimestamp),
      Is.EqualTo(new long?[] { 0, 1 }));
    Assert.That(packets.Single(p => p.StreamIndex == 0).Duration, Is.EqualTo(1));
    Assert.That(VideoFormatRegistry.Mux(VideoFormat.LegendQ, streams, packets), Is.EqualTo(file));
  }

  [Test]
  [Category("Unit")]
  public void GivenTruncatedChunk_WhenEnumerated_ThenCompletePicturesPrecedeTheError() {
    var file = _File(3, 2, _Chunk(2, [1, 1]), _Chunk(2, [2, 2]))[..^1];
    using var packets = LegendQContainer.ReadPackets(LegendQContainer.FromBytes(file)).GetEnumerator();
    Assert.That(packets.MoveNext(), Is.True);
    Assert.That(packets.Current.PresentationTimestamp, Is.Zero);
    Assert.Throws<InvalidDataException>(() => packets.MoveNext());
  }

  [Test]
  [Category("Unit")]
  public void GivenPacketWithoutQFraming_WhenMuxed_ThenItIsRefused() {
    var file = _File(3, 1, _Chunk(2, [1, 1]), _Chunk(0xffff, []));
    var container = LegendQContainer.FromBytes(file);
    var writer = LegendQWriter.Create(LegendQContainer.Streams(container), new());
    Assert.Throws<InvalidDataException>(() => writer.WritePacket(new(0, new byte[] { 1, 1 })));
  }

  private static byte[] _Chunk(ushort kind, byte[] payload) {
    var chunk = new byte[6 + payload.Length];
    BinaryPrimitives.WriteUInt16LittleEndian(chunk, kind);
    BinaryPrimitives.WriteUInt32LittleEndian(chunk.AsSpan(2), (uint)payload.Length);
    payload.CopyTo(chunk, 6);
    return chunk;
  }

  private static byte[] _File(int version, ushort pictures, params byte[][] chunks) {
    var header = new byte[version == 3 ? 22 : 26];
    BinaryPrimitives.WriteUInt16LittleEndian(header, 0x6839);
    header[2] = (byte)version;
    BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(4), (ushort)(version == 3 ? 8 : 2));
    BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(6), (ushort)(version == 3 ? 4 : 1));
    header[8] = header[9] = 4;
    BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(10), pictures);
    BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(12), (uint)header.Length);
    header[16] = 10;
    return header.Concat(chunks.SelectMany(c => c)).ToArray();
  }
}
