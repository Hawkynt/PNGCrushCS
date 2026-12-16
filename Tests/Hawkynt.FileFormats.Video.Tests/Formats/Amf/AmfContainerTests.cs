using System;
using System.IO;
using System.Linq;
using FileFormat.Core;
using FileFormat.Codecs;
using Hawkynt.FileFormats.Video;

namespace FileFormat.Amf.Tests;

[TestFixture]
public sealed class AmfContainerTests {

  internal static byte[] Chunk(byte type, params byte[] payload) => [type, (byte)payload.Length, (byte)(payload.Length >> 8), .. payload];

  private static byte[] _Palette(byte red = 63) {
    var payload = new byte[577];
    payload[0] = 64;
    payload[1] = red;
    payload[5] = 63;
    return Chunk(0x3e, payload);
  }

  internal static byte[] Fixture() => [
    2, 0, 4, 0, 1, 0, 2, 0,
    .. _Palette(), .. Chunk(0x3f, 64, 33, 65, 64),
    .. Chunk(0x3d, 1, 2, 3, 4, 5, 6, 128, 255),
    .. Chunk(0x50, 9), .. _Palette(0), .. Chunk(0x3f, 2, 64, 1),
    66, 77, 9, 0,
  ];

  [Test]
  public void GivenInterleavedRecords_WhenRemuxed_ThenAllBytesAndTimestampsSurvive() {
    var bytes = Fixture();
    var container = AmfContainer.FromBytes(bytes);
    var streams = AmfContainer.Streams(container);
    var packets = AmfContainer.ReadPackets(container).ToArray();
    Assert.That(streams.Select(s => s.Kind), Is.EqualTo(new[] { MediaStreamKind.Video, MediaStreamKind.Audio, MediaStreamKind.Data }));
    Assert.That(packets.Select(p => p.StreamIndex), Is.EqualTo(new[] { 0, 0, 1, 2, 0, 0 }));
    Assert.That(packets[2].Data.ToArray(), Is.EqualTo(new byte[] { 128, 255 }));
    Assert.That(packets[2].ContainerPrivateData.ToArray(), Is.EqualTo(new byte[] { 1, 2, 3, 4, 5, 6 }));
    Assert.That(packets[2].Duration, Is.EqualTo(2));
    Assert.That(packets[5].PresentationTimestamp, Is.EqualTo(1));
    Assert.That(VideoIO.Mux<AmfWriter>(streams, packets), Is.EqualTo(bytes));
    Assert.That(VideoFormatRegistry.Detect(bytes).ToString(), Is.EqualTo("Amf"));
    bytes[6] ^= 1;
    Assert.That(AmfContainer.MatchesSignature(bytes), Is.Not.True);
  }

  [Test]
  public void GivenPaletteAndDelta_WhenDecoded_ThenHistoryAndPaletteAreUpdated() {
    var container = AmfContainer.FromBytes(Fixture());
    var decoder = AmfVideoDecoder.Create(AmfContainer.Streams(container)[0]);
    var pictures = new System.Collections.Generic.List<RawImage>();
    foreach (var packet in AmfContainer.ReadPackets(container).Where(p => p.StreamIndex == 0))
      if (decoder.TryDecode(packet, out var image))
        pictures.Add(image);
    Assert.That(pictures, Has.Count.EqualTo(2));
    Assert.That(pictures[0].PixelData, Is.EqualTo(new byte[] { 64, 65, 65, 64 }));
    Assert.That(pictures[1].PixelData, Is.EqualTo(new byte[] { 64, 65, 64, 64 }));
    Assert.That(pictures[0].Palette![192], Is.EqualTo(255));
    Assert.That(pictures[1].Palette![192], Is.Zero);
  }

  [Test]
  public void GivenExtendedCommands_WhenDecoded_ThenLengthIncludesAllContinuationBytes() {
    byte[] bytes = [2, 0, 64, 1, 1, 0, 2, 0, .. _Palette(), .. Chunk(0x3f, 63, 255, 33, 65), .. Chunk(0x3f, 32, 255, 32, 64)];
    var container = AmfContainer.FromBytes(bytes);
    var decoder = AmfVideoDecoder.Create(AmfContainer.Streams(container)[0]);
    var packets = AmfContainer.ReadPackets(container).ToArray();
    Assert.That(decoder.TryDecode(packets[0], out _), Is.False);
    Assert.That(decoder.TryDecode(packets[1], out var first), Is.True);
    Assert.That(first.PixelData, Is.All.EqualTo(65));
    Assert.That(decoder.TryDecode(packets[2], out var second), Is.True);
    Assert.That(second.PixelData[319], Is.EqualTo(64));
    Assert.That(second.PixelData.Take(319), Is.All.EqualTo(65));
    Assert.Throws<InvalidDataException>(() => decoder.TryDecode(new(0, Chunk(0x3f, 63, 255)), out _));
    Assert.Throws<InvalidDataException>(() => decoder.TryDecode(new(0, Chunk(0x3f, 63, 255, 34, 65)), out _));
  }

  [Test]
  public void GivenTwoPcmRecords_WhenDemuxed_ThenSampleClockIsCumulative() {
    byte[] bytes = [1, 0, 1, 0, 1, 0, 2, 0, .. _Palette(),
      .. Chunk(0x3d, 0, 0, 0, 0, 0, 0, 1, 2),
      .. Chunk(0x3f, 64),
      .. Chunk(0x3d, 0, 0, 0, 0, 0, 0, 3, 4, 5)];
    var container = AmfContainer.FromBytes(bytes);
    var streams = AmfContainer.Streams(container);
    var packets = AmfContainer.ReadPackets(container).ToArray();
    var audio = packets.Where(p => p.StreamIndex == 1).ToArray();
    Assert.That(audio.Select(p => p.PresentationTimestamp), Is.EqualTo(new long?[] { 0, 2 }));
    Assert.That(audio.Select(p => p.Duration), Is.EqualTo(new long?[] { 2, 3 }));
    Assert.That(VideoIO.Mux<AmfWriter>(streams, packets), Is.EqualTo(bytes));
  }

  [Test]
  public void GivenUnsupportedStream_WhenCreatingWriter_ThenItIsRefusedByName() {
    var video = AmfContainer.Streams(AmfContainer.FromBytes(Fixture()))[0];
    var unsupported = new MediaStreamInfo { Index = 1, Kind = MediaStreamKind.Subtitle, Codec = CodecTag.FromCharacters("TEST") };
    var failure = Assert.Throws<NotSupportedException>(() => AmfWriter.Create([video, unsupported], VideoMetadata.Empty));
    Assert.That(failure!.Message, Does.Contain("TEST"));
  }

  [Test]
  public void GivenInvalidPalette_WhenOpening_ThenItIsRefused() {
    var bytes = Fixture();
    bytes[12] = 64;
    Assert.That(AmfContainer.MatchesSignature(bytes), Is.Not.True);
    Assert.Throws<InvalidDataException>(() => AmfContainer.FromBytes(bytes));
  }

  [Test]
  public void GivenTruncatedLastPicture_WhenEnumerated_ThenCompleteRecordsPrecedeError() {
    var container = AmfContainer.FromBytes(Fixture()[..^5]);
    using var packets = AmfContainer.ReadPackets(container).GetEnumerator();
    for (var i = 0; i < 5; ++i)
      Assert.That(packets.MoveNext(), Is.True);
    Assert.Throws<InvalidDataException>(() => packets.MoveNext());
  }
}
