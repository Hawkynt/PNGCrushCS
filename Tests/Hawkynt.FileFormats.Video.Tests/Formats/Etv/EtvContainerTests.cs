using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using FileFormat.Core;
using FileFormat.Etv;

namespace Hawkynt.FileFormats.Video.Tests.Formats.Etv;

[TestFixture]
public sealed class EtvContainerTests {

  private static byte[] _Fixture() {
    // Two pictures in the first second, one in the last; two PCM bytes per second.
    var palette = new byte[1 + 768 + 8192 + 4 + 2];
    palette[0] = 1;
    palette[1] = 42;
    palette[769] = 73;
    BinaryPrimitives.WriteInt32LittleEndian(palette.AsSpan(palette.Length - 6), 99); // inner length disagrees
    palette[^2] = 0x52;
    palette[^1] = 0x4e;
    byte[] plain = [0, 2, 0, 0, 0, 0x52, 0x4e];
    var firstSize = 2 + 4 + plain.Length + 4 + palette.Length;
    var secondSize = 2 + 4 + plain.Length;
    var data = new byte[840 + firstSize + secondSize];
    "ETV\n"u8.CopyTo(data);
    int[] words = [4, 8, 3, 2, 1, 2, 8, 123, 456, firstSize, secondSize];
    for (var i = 0; i < words.Length; ++i)
      BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(4 + i * 4), words[i]);
    data[839] = 19; // unknown unused index entry
    var at = 840;
    data[at++] = 10;
    data[at++] = 11;
    _Chunk(plain);
    _Chunk(palette);
    data[at++] = 12;
    data[at++] = 13;
    _Chunk(plain);
    return data;

    void _Chunk(byte[] packet) {
      BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(at), packet.Length + 4);
      packet.CopyTo(data, at + 4);
      at += packet.Length + 4;
    }
  }

  [Test]
  [Category("Unit")]
  public void GivenTwoSeconds_WhenDemuxed_ThenAudioAndPalettePacketsKeepTheirTiming() {
    var file = _Fixture();
    var container = EtvContainer.FromBytes(file);
    var streams = EtvContainer.Streams(container);
    var packets = EtvContainer.ReadPackets(container).ToArray();
    Assert.Multiple(() => {
      Assert.That(VideoFormatRegistry.Detect(file), Is.EqualTo(VideoFormat.Etv));
      Assert.That(streams.Count, Is.EqualTo(2));
      Assert.That(streams[0].CodecId, Is.EqualTo("etv"));
      Assert.That(streams[0].Width, Is.EqualTo(4));
      Assert.That(streams[0].Height, Is.EqualTo(8));
      Assert.That(streams[0].FrameRate, Is.EqualTo(new Rational(2, 1)));
      Assert.That(streams[0].DeclaredFrameCount, Is.EqualTo(3));
      Assert.That(streams[1].TimeBase, Is.EqualTo(new Rational(1, 2)));
      Assert.That(packets.Select(p => p.StreamIndex), Is.EqualTo(new[] { 1, 0, 0, 1, 0 }));
      Assert.That(packets.Select(p => p.PresentationTimestamp), Is.EqualTo(new long?[] { 0, 0, 1, 2, 2 }));
      Assert.That(packets[0].Data.ToArray(), Is.EqualTo(new byte[] { 10, 11 }));
      Assert.That(packets[2].Data.Length, Is.EqualTo(8967));
      Assert.That(packets[2].Data.Span[1], Is.EqualTo(42));
      Assert.That(packets[2].Data.Span[769], Is.EqualTo(73));
      Assert.That(packets[2].IsKeyFrame, Is.False);
      Assert.That(EtvContainer.ReadPackets(container, 0).Count(), Is.EqualTo(3));
    });
    file[0] ^= 1;
    Assert.That(EtvContainer.MatchesSignature(file), Is.Not.True);
  }

  [Test]
  [Category("Unit")]
  public void GivenCodedPackets_WhenRemuxed_ThenOriginalFileIsReproduced() {
    var file = _Fixture();
    var container = EtvContainer.FromBytes(file);
    var copy = VideoIO.Mux<EtvWriter>(EtvContainer.Streams(container),
      EtvContainer.ReadPackets(container), EtvContainer.Metadata(container));
    Assert.That(copy, Is.EqualTo(file));
  }

  [Test]
  [Category("Unit")]
  public void GivenTruncatedLastPicture_WhenWalking_ThenEarlierPacketsSurvive() {
    var container = EtvContainer.FromBytes(_Fixture()[..^1]);
    using var packets = EtvContainer.ReadPackets(container).GetEnumerator();
    for (var i = 0; i < 4; ++i)
      Assert.That(packets.MoveNext(), Is.True);
    Assert.Throws<InvalidDataException>(() => packets.MoveNext());
  }

  [Test]
  [Category("Unit")]
  public void GivenInvalidChunkSize_WhenWalking_ThenItIsRejected() {
    var file = _Fixture();
    BinaryPrimitives.WriteInt32LittleEndian(file.AsSpan(842), int.MaxValue);
    Assert.Throws<InvalidDataException>(() => EtvContainer.ReadPackets(EtvContainer.FromBytes(file)).ToArray());
  }

  [Test]
  [Category("Unit")]
  public void GivenSilentVideo_WhenRemuxed_ThenUnusedAudioWordsSurvive() {
    var file = new byte[840 + 11];
    "ETV\n"u8.CopyTo(file);
    int[] words = [4, 4, 1, 25, 0, 22050, 16, 5, 6, 11];
    for (var i = 0; i < words.Length; ++i)
      BinaryPrimitives.WriteInt32LittleEndian(file.AsSpan(4 + i * 4), words[i]);
    BinaryPrimitives.WriteInt32LittleEndian(file.AsSpan(840), 11);
    new byte[] { 0, 2, 0, 0, 0, 0x52, 0x4e }.CopyTo(file, 844);
    var container = EtvContainer.FromBytes(file);
    Assert.That(EtvContainer.Streams(container), Has.Count.EqualTo(1));
    Assert.That(EtvContainer.Metadata(container).Duration, Is.EqualTo(TimeSpan.FromMilliseconds(40)));
    Assert.That(VideoIO.Mux<EtvWriter>(EtvContainer.Streams(container),
      EtvContainer.ReadPackets(container), EtvContainer.Metadata(container)), Is.EqualTo(file));
  }

  [Test]
  [Category("Unit")]
  public void GivenMoreThan200Seconds_WhenOpened_ThenHeaderIsRejected() {
    var file = _Fixture();
    BinaryPrimitives.WriteInt32LittleEndian(file.AsSpan(12), 401);
    Assert.Throws<InvalidDataException>(() => EtvContainer.FromBytes(file));
  }

  [Test]
  [Category("Unit")]
  public void GivenTruncatedPalette_WhenWalking_ThenItIsRejected() {
    var file = _Fixture();
    file[846] = 1;
    Assert.Throws<InvalidDataException>(() => EtvContainer.ReadPackets(EtvContainer.FromBytes(file)).ToArray());
  }

  [Test]
  [Category("Unit")]
  public void GivenMissingAudioPacket_WhenMuxing_ThenItIsRejected() {
    var container = EtvContainer.FromBytes(_Fixture());
    var writer = EtvWriter.Create(EtvContainer.Streams(container), EtvContainer.Metadata(container));
    Assert.Throws<InvalidDataException>(() => writer.WritePacket(EtvContainer.ReadPackets(container).Skip(1).First()));
  }
}
