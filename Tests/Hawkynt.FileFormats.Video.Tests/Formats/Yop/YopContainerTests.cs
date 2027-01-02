using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using FileFormat.Core;
using FileFormat.Yop;

namespace Hawkynt.FileFormats.Video.Tests.Formats.Yop;

[TestFixture]
[Category("Unit")]
public sealed class YopContainerTests {

  [Test]
  public void AFilmIsReadFieldByFieldAndWrittenBackByteForByte() {
    var file = YopFilms.Small();
    Assert.That(VideoFormatRegistry.Detect(file).ToString(), Is.EqualTo("Yop"));
    var container = YopContainer.FromBytes(file);
    var streams = YopContainer.Streams(container);
    var packets = YopContainer.ReadPackets(container).ToArray();
    Assert.Multiple(() => {
      Assert.That(streams.Select(static s => s.CodecId), Is.EqualTo(new[] { "yop", "adpcm_ima_apc" }));
      Assert.That((streams[0].Width, streams[0].Height, streams[0].DeclaredFrameCount), Is.EqualTo((4, 2, (long?)3)));
      Assert.That(streams[0].FrameRate, Is.EqualTo(new Rational(12, 1)));
      Assert.That((streams[1].SampleRate, streams[1].Channels), Is.EqualTo((22050, 1)));
      Assert.That(packets.Select(static p => p.StreamIndex), Is.EqualTo(new[] { 1, 0, 1, 0, 1, 0 }));
      Assert.That(packets.Select(static p => p.PresentationTimestamp), Is.EqualTo(new long?[] { 0, 0, 1840, 1, 3680, 2 }));
      Assert.That(packets[2].Data.ToArray(), Is.EqualTo(file[(4096 + 10)..(4096 + 930)]));
      Assert.That(packets[3].Data.ToArray(), Is.EqualTo(new byte[] { 1, 0, 0, 0, 63, 0, 0, 0, 20, 63, 0xBD, 136, 137, 137 }), "padding left out, parity in the first byte");
      Assert.That(YopContainer.ReadVideoFrame(container, 1).Data.ToArray(), Is.EqualTo(packets[3].Data.ToArray()));
      Assert.That(YopContainer.Metadata(container).Duration, Is.EqualTo(TimeSpan.FromSeconds(0.25)));
      Assert.That(VideoIO.Mux<YopWriter>(streams, packets), Is.EqualTo(file));
    });
  }

  /// <summary>Given pictures without sound, when they are written, then the header says so and no sound stream appears.</summary>
  [Test]
  public void SilentFilmsStaySilent() {
    var container = YopContainer.FromBytes(YopFilms.Small());
    var pictures = YopContainer.ReadPackets(container, 0).ToArray();
    MediaStreamInfo stream = new() {
      Index = 0, Kind = MediaStreamKind.Video, CodecId = "yop", Width = 4, Height = 2, TimeBase = new(40, 1000), CodecPrivateData = new byte[] { 2, 16, 136 },
    };
    var file = VideoIO.Mux<YopWriter>([stream], pictures);
    var copy = YopContainer.FromBytes(file);
    Assert.Multiple(() => {
      Assert.That(file[..22], Is.EqualTo(new byte[] { 0x59, 0x4F, 1, 0, 3, 0, 25, 1, 4, 0, 2, 0, 2, 16, 136, 0, 0, 0, 0, 4, 0, 0 }));
      Assert.That(YopContainer.Streams(copy), Has.Count.EqualTo(1));
      Assert.That(file[(2048 + 10)..(2048 + 1034)], Is.EqualTo(new byte[1024]));
      Assert.That(YopContainer.ReadPackets(copy).Select(static p => p.Data.ToArray()), Is.EqualTo(pictures.Select(static p => p.Data.ToArray())));
    });
  }

  [Test]
  public void ALongPictureEnlargesAllBlocks() {
    var container = YopContainer.FromBytes(YopFilms.Small());
    var packets = YopContainer.ReadPackets(container, 0).ToArray();
    packets[1] = packets[1] with { Data = (byte[])[.. packets[1].Data.Span, .. new byte[1014 - 4 + 1]] };
    var file = VideoIO.Mux<YopWriter>([YopContainer.Streams(container)[0]], packets);
    Assert.That((file[7], file.Length), Is.EqualTo(((byte)2, 2048 + 3 * 4096)));
    packets[1] = packets[1] with { Data = (byte[])[1, .. new byte[255 * 2048]] };
    Assert.Throws<NotSupportedException>(() => VideoIO.Mux<YopWriter>([YopContainer.Streams(container)[0]], packets));
  }

  [TestCase(0, 0x58)]
  [TestCase(2, 10)]
  [TestCase(6, 0)]
  [TestCase(7, 0)]
  [TestCase(8, 5)]
  [TestCase(10, 0)]
  [TestCase(19, 3)]
  [TestCase(19, 8)]
  public void AHeaderThatCannotBeIsNotYop(int at, byte value) {
    var file = YopFilms.Small();
    file[at] = value;
    Assert.That(YopContainer.MatchesSignature(file), Is.False);
    Assert.Throws<InvalidDataException>(() => YopContainer.FromBytes(file));
  }

  [Test]
  public void DamagedFilmsAreRefusedWhereTheDamageIs() {
    var file = YopFilms.Small();
    var cut = YopContainer.FromBytes(file[..^1]);
    Assert.That(YopContainer.ReadPackets(cut).Take(4).Count(), Is.EqualTo(4));
    Assert.Throws<InvalidDataException>(() => YopContainer.ReadPackets(cut).Count());
    Assert.Throws<ArgumentOutOfRangeException>(() => YopContainer.ReadVideoFrame(cut, 3));
    BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(2048), uint.MaxValue);
    Assert.That(YopContainer.ReadVideoFrame(YopContainer.FromBytes(file), 0).Data.Length, Is.EqualTo(2048 - 1024), "a length past the block takes what there is");
    BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(20), 919);
    Assert.Throws<InvalidDataException>(() => YopContainer.FromBytes(file));
    Assert.Throws<InvalidDataException>(() => YopContainer.FromBytes(YopFilms.Small()[..2047]));
  }

  [Test]
  public void TheWriterRefusesWhatTheFormatCannotSay() {
    var container = YopContainer.FromBytes(YopFilms.Small());
    var streams = YopContainer.Streams(container);
    var packets = YopContainer.ReadPackets(container).ToArray();
    var writer = YopWriter.Create(streams, YopContainer.Metadata(container));
    Assert.Throws<NotSupportedException>(() => writer.WritePacket(packets[3] with { PresentationTimestamp = 0, DecodeTimestamp = 0 }), "an odd picture first");
    Assert.Throws<NotSupportedException>(() => writer.WritePacket(packets[1] with { PresentationTimestamp = 7 }), "a gap");
    Assert.Throws<NotSupportedException>(() => writer.WritePacket(packets[0] with { Data = new byte[919] }));
    Assert.Throws<NotSupportedException>(() => writer.WritePacket(new(2, new byte[] { 1 })));
    writer.WritePacket(packets[0]);
    Assert.Throws<InvalidDataException>(() => writer.Finish(), "sound without a picture");
    Assert.Throws<NotSupportedException>(() => YopWriter.Create([_WithRate(new(1001, 24000))], new()));
    Assert.Throws<NotSupportedException>(() => YopWriter.Create([_WithRate(new(1, 256))], new()));
  }

  private static MediaStreamInfo _WithRate(Rational timeBase) => new() {
    Index = 0, Kind = MediaStreamKind.Video, CodecId = "yop", Width = 4, Height = 2, TimeBase = timeBase, CodecPrivateData = new byte[] { 2, 16, 136 },
  };
}
