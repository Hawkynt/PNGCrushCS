using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FileFormat.Core;
using FileFormat.Dsm;

namespace Hawkynt.FileFormats.Video.Tests.Formats.Dsm;

[TestFixture]
public sealed class DsmContainerTests {

  private static MediaStreamInfo _Video(int index = 0) => new() {
    Index = index, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("XVID"),
    Width = 64, Height = 48, BitsPerPixel = 12, FrameRate = new(25, 1), TimeBase = new(1, 25), Name = "picture",
  };

  private static MediaStreamInfo _Audio(int index = 1) => new() {
    Index = index, Kind = MediaStreamKind.Audio, Codec = new(1), SampleRate = 8000, Channels = 1, BitsPerSample = 16,
    TimeBase = new(1, 8000), Language = "eng",
  };

  private static List<CodedPacket> _Clip() {
    var packets = new List<CodedPacket>();
    for (var i = 0; i < 10; ++i) {
      packets.Add(new(0, Enumerable.Range(0, 50 + i).Select(k => (byte)(k + i)).ToArray(), i, i, 1, i % 4 == 0));
      packets.Add(new(1, new byte[640], i * 320L, i * 320L, 320, true));
    }

    return packets;
  }

  private static VideoMetadata _Metadata() => new() {
    Title = "A title",
    TextEntries = [new("AUTH", "Somebody")],
  };

  [Test]
  [Category("Unit")]
  public void HandBuiltFile_ParsesPerTheSpecification() {
    // FileInfo (version 1, TITL), a MediaType with a bare format, one sample with a three-byte
    // timestamp and a one-byte duration, Chapters and SyncPoints, laid out by hand from dsm.txt.
    var file = new List<byte>();
    void Packet(int type, params byte[] body) {
      file.AddRange("DSMS"u8.ToArray());
      file.Add((byte)(type << 3));
      file.Add((byte)body.Length);
      file.AddRange(body);
    }

    Packet(0, [1, (byte)'T', (byte)'I', (byte)'T', (byte)'L', (byte)'x', 0]);
    var mediaType = new byte[1 + 52];
    DsmContainer.MediaTypeText.TryWriteBytes(mediaType.AsSpan(1));
    DsmContainer.FormatNone.TryWriteBytes(mediaType.AsSpan(37));
    Packet(2, mediaType);
    var samplePosition = file.Count;
    Packet(4, [0, 0x80 | (3 << 3) | 1, 0x01, 0x02, 0x03, 0x10, (byte)'h', (byte)'i']);
    // Chapters: +100 ns "a", then -50 "b" (sign bit, one-byte delta).
    Packet(3, [0x10, 100, (byte)'a', 0, 0x90, 50, (byte)'b', 0]);
    // SyncPoints: (+0x010203, +samplePosition).
    Packet(5, [(3 << 4) | (1 << 1), 0x01, 0x02, 0x03, (byte)samplePosition]);

    var container = DsmContainer.FromBytes([.. file]);
    Assert.That(container.FileVersion, Is.EqualTo(1));
    Assert.That(DsmContainer.Metadata(container).Title, Is.EqualTo("x"));
    var stream = DsmContainer.Streams(container).Single();
    Assert.That(stream.Kind, Is.EqualTo(MediaStreamKind.Subtitle));
    Assert.That(stream.TimeBase, Is.EqualTo(new Rational(1, 10_000_000)));
    var packet = DsmContainer.ReadPackets(container).Single();
    Assert.That(packet.PresentationTimestamp, Is.EqualTo(0x010203));
    Assert.That(packet.Duration, Is.EqualTo(0x10));
    Assert.That(packet.IsKeyFrame, Is.True);
    Assert.That(packet.Data.ToArray(), Is.EqualTo("hi"u8.ToArray()));
    Assert.That(container.Chapters, Is.EqualTo(new[] { new DsmContainer.Chapter(100, "a"), new DsmContainer.Chapter(50, "b") }));
    Assert.That(container.SyncPoints, Is.EqualTo(new[] { new DsmContainer.SyncPoint(0x010203, samplePosition) }));
  }

  [Test]
  [Category("Unit")]
  public void UnknownTimestamp_IsSignWithZeroLength() {
    var writer = DsmWriter.Create([_Audio(0)], VideoMetadata.Empty);
    writer.WritePacket(new(0, new byte[] { 9 }, null, null, IsKeyFrame: false));
    var container = DsmContainer.FromBytes(writer.Finish());
    var packet = DsmContainer.ReadPackets(container).Single();
    Assert.That(packet.PresentationTimestamp, Is.Null);
    Assert.That(packet.Duration, Is.Null);
  }

  [Test]
  [Category("Unit")]
  public void WrittenClip_ReadsBackPacketForPacket() {
    var packets = _Clip();
    var file = VideoIO.Mux<DsmWriter>([_Video(), _Audio()], packets, _Metadata());
    var container = DsmContainer.FromBytes(file);

    var metadata = DsmContainer.Metadata(container);
    Assert.That(metadata.Title, Is.EqualTo("A title"));
    Assert.That(container.FileInfo, Does.Contain(("AUTH", "Somebody")));

    var streams = DsmContainer.Streams(container);
    Assert.That(streams[0].Kind, Is.EqualTo(MediaStreamKind.Video));
    Assert.That(streams[0].Codec, Is.EqualTo(CodecTag.FromCharacters("XVID")));
    Assert.That((streams[0].Width, streams[0].Height), Is.EqualTo((64, 48)));
    Assert.That(streams[0].FrameRate, Is.EqualTo(new Rational(10_000_000, 400_000)));
    Assert.That(streams[0].Name, Is.EqualTo("picture"));
    Assert.That(streams[1].Kind, Is.EqualTo(MediaStreamKind.Audio));
    Assert.That(streams[1].Codec, Is.EqualTo(new CodecTag(1)));
    Assert.That((streams[1].SampleRate, streams[1].Channels, streams[1].BitsPerSample), Is.EqualTo((8000, 1, 16)));
    Assert.That(streams[1].Language, Is.EqualTo("eng"));

    var back = DsmContainer.ReadPackets(container).ToList();
    Assert.That(back.Select(static p => p.Data.ToArray()), Is.EqualTo(packets.Select(static p => p.Data.ToArray())));
    Assert.That(back.Select(static p => p.IsKeyFrame), Is.EqualTo(packets.Select(static p => p.IsKeyFrame)));
    Assert.That(back.Where(static p => p.StreamIndex == 0).Select(static p => p.PresentationTimestamp),
      Is.EqualTo(Enumerable.Range(0, 10).Select(static i => (long?)(i * 400_000L))));
    Assert.That(back.Where(static p => p.StreamIndex == 1).Select(static p => p.Duration), Is.All.EqualTo(400_000L));

    // Every key sample later than the last entry adds one (all sound packets are key samples here),
    // pointing at the earliest of the latest key samples of both streams.
    Assert.That(container.SyncPoints.Select(static s => s.Time), Is.EqualTo(Enumerable.Range(0, 10).Select(static i => i * 400_000L)));
    foreach (var point in container.SyncPoints) {
      var first = DsmContainer.ReadPacketsFrom(container, point.Time).First();
      Assert.That(first.IsKeyFrame, Is.True);
    }

    // Read back and written again, with the media types travelling as container data: the same file.
    Assert.That(VideoIO.Mux<DsmWriter>(streams, back, metadata), Is.EqualTo(file));
  }

  [Test]
  [Category("Unit")]
  public void Detection_ClaimsDsmOnlyBySignature() {
    var file = VideoIO.Mux<DsmWriter>([_Video(), _Audio()], _Clip(), VideoMetadata.Empty);
    Assert.That(VideoFormatRegistry.Detect(file), Is.EqualTo(VideoFormat.Dsm));
    // The sync word followed by any packet type but FileInfo is not the start of a file.
    Assert.That(DsmContainer.MatchesSignature("DSMS\x20\x01\x00"u8), Is.Null);
    Assert.That(DsmContainer.MatchesSignature("DSMX\x00\x01\x00"u8), Is.Null);
  }

  [Test]
  [Category("Unit")]
  public void ForeignTruncatedAndDamagedInput_IsRefused() {
    Assert.Throws<NotSupportedException>(() => DsmContainer.FromBytes(new byte[32]));
    var file = VideoIO.Mux<DsmWriter>([_Video(), _Audio()], _Clip(), _Metadata());
    Assert.Throws<InvalidDataException>(() => DsmContainer.FromBytes(file.AsSpan(0, file.Length - 3).ToArray()));

    // A version newer than the one implemented is refused, as dsm.txt asks of parsers.
    var newer = (byte[])file.Clone();
    newer[6] = 2;
    Assert.Throws<NotSupportedException>(() => DsmContainer.FromBytes(newer));

    MalformedInputProbe.Run(file, static bytes => {
      var container = DsmContainer.FromBytes(bytes);
      _ = DsmContainer.Streams(container);
      _ = DsmContainer.Metadata(container);
      foreach (var _ in DsmContainer.ReadPackets(container)) { }
    });
  }

  [Test]
  [Category("Unit")]
  public void AbsurdPacketSize_IsRefusedBeforeAllocating() {
    // A FileInfo packet whose eight-byte size field claims an exabyte.
    byte[] file = [.. "DSMS"u8, 0x07, 0x0F, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 1];
    Assert.Throws<InvalidDataException>(() => DsmContainer.FromBytes(file));
  }

  [Test]
  [Category("Unit")]
  public void Writer_RefusesWhatDsmCannotState() {
    Assert.Throws<NotSupportedException>(() => DsmWriter.Create([_Video(3)], VideoMetadata.Empty));
    Assert.Throws<NotSupportedException>(() => DsmWriter.Create([new MediaStreamInfo { Index = 0, Kind = MediaStreamKind.Data }], VideoMetadata.Empty));
    var writer = DsmWriter.Create([_Video()], VideoMetadata.Empty);
    Assert.Throws<NotSupportedException>(() => writer.WritePacket(new(0, new byte[1], null, null, IsKeyFrame: true)), "a sync point needs a time");
  }
}
