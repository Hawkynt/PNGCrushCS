using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using FileFormat.Core;
using FileFormat.Ubb2;

namespace Hawkynt.FileFormats.Video.Tests.Formats.Ubb2;

[TestFixture]
public sealed class Ubb2ContainerTests {

  internal static byte[] Fixture() {
    // Two groups: palette, picture, audio lookup, audio; then palette and picture.
    byte[] groups = [
      41, 0, 0, 0x80,
      10, 0, 0, 0, 80, 76, 1, 0, 255, 255,
      9, 0, 0, 0, 73, 86, 0, 0, 7,
      9, 0, 0, 0, 68, 68, 0, 0, 8,
      9, 0, 0, 0, 83, 68, 0, 0, 9,
      24, 0, 0, 0,
      10, 0, 0, 0, 80, 76, 0, 0, 255, 255,
      10, 0, 0, 0, 73, 86, 2, 0, 224, 1,
      0, 0, 0, 0,
    ];
    var file = new byte[64 + groups.Length];
    "UBB2"u8.CopyTo(file);
    BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(8), 320);
    BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(10), 200);
    BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(12), (uint)file.Length);
    BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(16), 2);
    BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(26), 2);
    BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(28), 64000);
    groups.CopyTo(file, 64);
    return file;
  }

  [Test]
  public void GivenInterleavedGroups_WhenDemuxed_ThenPayloadsAndMetadataArePreserved() {
    var file = Fixture();
    Assert.That(VideoFormatRegistry.Detect(file), Is.EqualTo(VideoFormat.Ubb2));
    var container = Ubb2Container.FromBytes(file);
    var streams = Ubb2Container.Streams(container);
    var packets = Ubb2Container.ReadPackets(container).ToArray();
    Assert.Multiple(() => {
      Assert.That(streams.Count, Is.EqualTo(2));
      Assert.That(streams[0].Codec, Is.EqualTo(CodecTag.FromCharacters("hnm5")));
      Assert.That(streams[0].Width, Is.EqualTo(320));
      Assert.That(streams[0].Height, Is.EqualTo(200));
      Assert.That(streams[0].DeclaredFrameCount, Is.EqualTo(2));
      Assert.That(streams[0].TimeBase.IsKnown, Is.False);
      Assert.That(streams[1].SampleRate, Is.EqualTo(22050));
      Assert.That(packets.Select(p => p.StreamIndex), Is.EqualTo(new[] { 0, 0, 1, 1, 0, 0 }));
      Assert.That(packets.Select(p => p.PresentationTimestamp), Is.EqualTo(new long?[] { 0, 0, 0, 0, 1, 1 }));
      Assert.That(packets[1].Data.ToArray(), Is.EqualTo(new byte[] { 7 }));
      Assert.That(packets[1].ContainerPrivateData.ToArray(), Is.EqualTo(new byte[] { 128, 73, 86, 0, 0 }));
      Assert.That(packets.All(p => !p.IsKeyFrame), Is.True);
    });
  }

  [Test]
  public void GivenPackets_WhenRemuxed_ThenTheCanonicalFileIsIdentical() {
    var file = Fixture();
    var container = Ubb2Container.FromBytes(file);
    var result = VideoIO.Mux<Ubb2Writer>(Ubb2Container.Streams(container), Ubb2Container.ReadPackets(container));
    Assert.That(result, Is.EqualTo(file));
  }

  [Test]
  public void GivenTruncatedSecondGroup_WhenEnumerated_ThenFirstGroupSurvives() {
    var container = Ubb2Container.FromBytes(Fixture()[..^6]);
    using var packets = Ubb2Container.ReadPackets(container).GetEnumerator();
    for (var i = 0; i < 4; ++i)
      Assert.That(packets.MoveNext(), Is.True);
    Assert.Throws<InvalidDataException>(() => packets.MoveNext());
  }

  [Test]
  public void GivenWrongMagicOrUnknownChild_WhenRead_ThenRejected() {
    var file = Fixture();
    file[0] ^= 1;
    Assert.That(Ubb2Container.MatchesSignature(file), Is.Not.True);
    file[0] ^= 1;
    file[72] = 88;
    Assert.Throws<NotSupportedException>(() => Ubb2Container.ReadPackets(Ubb2Container.FromBytes(file)).ToArray());
  }

  [Test]
  public void GivenPrematureTerminator_WhenEnumerated_ThenDeclaredMissingFramesAreReported() {
    var file = Fixture();
    BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(16), 3);
    Assert.Throws<InvalidDataException>(() => Ubb2Container.ReadPackets(Ubb2Container.FromBytes(file)).ToArray());
  }

  [Test]
  public void GivenDamagedChild_WhenEnumerated_ThenNoPartialGroupIsExposed() {
    var file = Fixture();
    BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(78), uint.MaxValue);
    using var packets = Ubb2Container.ReadPackets(Ubb2Container.FromBytes(file)).GetEnumerator();
    Assert.Throws<InvalidDataException>(() => packets.MoveNext());
  }

  [Test]
  public void GivenMismatchedGroupFlags_WhenMuxed_ThenRefused() {
    var container = Ubb2Container.FromBytes(Fixture());
    var packets = Ubb2Container.ReadPackets(container).ToArray();
    var writer = Ubb2Writer.Create(Ubb2Container.Streams(container), Ubb2Container.Metadata(container));
    writer.WritePacket(packets[0]);
    var altered = packets[1].ContainerPrivateData.ToArray();
    altered[0] ^= 1;
    Assert.Throws<InvalidDataException>(() => writer.WritePacket(packets[1] with { ContainerPrivateData = altered }));
  }

  [Test]
  public void GivenTabOffset_WhenRemuxed_ThenSequentialPacketsRemainAndIndexIsOmitted() {
    var original = Fixture();
    var file = new byte[original.Length + 8];
    original.CopyTo(file, 0);
    BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(12), (uint)file.Length);
    BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(20), (uint)original.Length);
    var container = Ubb2Container.FromBytes(file);
    Assert.That(VideoIO.Mux<Ubb2Writer>(Ubb2Container.Streams(container), Ubb2Container.ReadPackets(container)), Is.EqualTo(original));
  }

  [TestCase(0)]
  [TestCase(2)]
  public void GivenSilentClip_WhenReadingStreams_ThenOnlyVideoUsesThe80MillisecondInterval(int soundFormat) {
    var file = BlackClip();
    BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(26), (ushort)soundFormat);
    var container = Ubb2Container.FromBytes(file);
    var streams = Ubb2Container.Streams(container);
    Assert.That(streams.Count, Is.EqualTo(1));
    Assert.Multiple(() => {
      Assert.That(streams[0].TimeBase, Is.EqualTo(new Rational(2, 25)));
      Assert.That(streams[0].FrameRate, Is.EqualTo(new Rational(25, 2)));
      Assert.That(VideoIO.Mux<Ubb2Writer>(streams, Ubb2Container.ReadPackets(container)), Is.EqualTo(file));
    });
  }

  [Test]
  public void GivenUndeclaredAudio_WhenReadingStreams_ThenItIsNotDropped() {
    var file = Fixture();
    BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(26), 0);
    var container = Ubb2Container.FromBytes(file);
    var streams = Ubb2Container.Streams(container);
    Assert.That(streams.Count, Is.EqualTo(2));
    Assert.That(VideoIO.Mux<Ubb2Writer>(streams, Ubb2Container.ReadPackets(container)), Is.EqualTo(file));
  }

  [Test]
  public void GivenSignature_WhenProbed_ThenOnlyUbb2ClaimsIt() {
    var file = Fixture();
    Assert.That(VideoFormatRegistry.AllFormats.Where(f => f.MatchesSignature?.Invoke(file) == true
      || f.MagicSignatures.Any(m => file.Length >= m.MinHeaderLength
        && file.AsSpan(m.Offset, m.Signature.Length).SequenceEqual(m.Signature))).Select(f => f.Name),
      Is.EqualTo(new[] { "Ubb2" }));
    file[0] ^= 1;
    Assert.That(VideoFormatRegistry.Detect(file), Is.Not.EqualTo(VideoFormat.Ubb2));
  }

  [Test]
  public void GivenTrailingPalette_WhenDecoded_ThenPictureUsesItAndPacketCopyKeepsOrder() {
    var source = Ubb2Container.FromBytes(BlackClip());
    var streams = Ubb2Container.Streams(source);
    var packets = Ubb2Container.ReadPackets(source).ToArray();
    var picture = new byte[] { 0xe0, 2, 0xe0, 0, 159, 1, 0xe0, 0, 159, 1, 0xe0, 1 };
    var palette = new byte[] { 1, 1, 63, 0, 0, 255, 255 };
    var file = VideoIO.Mux<Ubb2Writer>(streams, [
      packets[1] with { Data = picture },
      packets[0] with { Data = palette },
    ]);
    var container = Ubb2Container.FromBytes(file);
    var children = Ubb2Container.ReadPackets(container).ToArray();
    Assert.That(children.Select(p => p.ContainerPrivateData.Span[1]), Is.EqualTo(new byte[] { 73, 80 }));
    var frame = VideoFormatRegistry.DecodeFrames(file).Single();
    Assert.That(frame.Image.Palette!.Skip(3).Take(3), Is.EqualTo(new byte[] { 252, 0, 0 }));
    Assert.That(frame.Image.PixelData[0], Is.EqualTo(1));
    Assert.That(VideoIO.Mux<Ubb2Writer>(Ubb2Container.Streams(container), children), Is.EqualTo(file));
  }

  [Test]
  public void GivenAudioBuffers_WhenDemuxed_ThenSampleTimingDoesNotChangeRemuxGrouping() {
    var source = Ubb2Container.FromBytes(BlackClip());
    var video = Ubb2Container.Streams(source)[0];
    var picture = Ubb2Container.ReadPackets(source).First(p => p.ContainerPrivateData.Span[1] == 73);
    var audio = new MediaStreamInfo { Index = 1, Kind = MediaStreamKind.Audio, Codec = CodecTag.FromCharacters("HNDA") };
    var file = VideoIO.Mux<Ubb2Writer>([video, audio], [
      new CodedPacket(1, new byte[515], 0, 0, ContainerPrivateData: new byte[] { 0, 83, 68, 0, 0 }),
      picture,
      new CodedPacket(1, new byte[2], 1, 1, ContainerPrivateData: new byte[] { 0, 83, 68, 0, 0 }),
      picture with { PresentationTimestamp = 1, DecodeTimestamp = 1 },
      picture with { PresentationTimestamp = 2, DecodeTimestamp = 2 },
    ]);
    var container = Ubb2Container.FromBytes(file);
    var streams = Ubb2Container.Streams(container);
    var packets = Ubb2Container.ReadPackets(container).ToArray();
    Assert.Multiple(() => {
      Assert.That(streams.Select(s => s.TimeBase), Is.EqualTo(new[] { new Rational(1, 22050), new Rational(1, 22050) }));
      Assert.That(packets.Where(p => p.StreamIndex == 1).Select(p => p.PresentationTimestamp), Is.EqualTo(new long?[] { 0, 3 }));
      Assert.That(packets.Where(p => p.StreamIndex == 0).Select(p => p.PresentationTimestamp), Is.EqualTo(new long?[] { 0, 0, 3 }));
      Assert.That(packets.Where(p => p.StreamIndex == 0).Select(p => p.Duration), Is.EqualTo(new long?[] { 0, 3, 2 }));
      Assert.That(VideoIO.Mux<Ubb2Writer>(streams, packets), Is.EqualTo(file));
    });
  }

  // A full picture of palette index zero using only the documented two-row fill mode.
  // This is a coded fixture, not an encoder API. All palette entries are black, avoiding
  // differences in six-bit to eight-bit palette expansion between playback implementations.
  internal static byte[] BlackClip() {
    const int width = 320, height = 200;
    var header = new byte[64];
    "UBB2"u8.CopyTo(header);
    BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(8), width);
    BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(10), height);
    BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(28), width * height);

    var stream = new MediaStreamInfo {
      Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("hnm5"),
      Width = width, Height = height, ContainerPrivateData = header,
    };
    var picture = new byte[height / 2 * 10 + 2];
    for (var i = 0; i < height / 2; ++i) {
      byte[] row = [0xe0, 2, 0xe0, 0, 159, 0, 0xe0, 0, 159, 0];
      row.CopyTo(picture, i * row.Length);
    }
    picture[^2] = 0xe0;
    picture[^1] = 1;

    var palette = new byte[2 + 768 + 2];
    palette[^2] = palette[^1] = 255;
    return VideoIO.Mux<Ubb2Writer>([stream], [
      new CodedPacket(0, palette, 0, 0, ContainerPrivateData: new byte[] { 0, 80, 76, 0, 0 }),
      new CodedPacket(0, picture, 0, 0, ContainerPrivateData: new byte[] { 0, 73, 86, 0, 0 }),
      new CodedPacket(0, picture, 1, 1, ContainerPrivateData: new byte[] { 0, 73, 86, 0, 0 }),
    ]);
  }
}
