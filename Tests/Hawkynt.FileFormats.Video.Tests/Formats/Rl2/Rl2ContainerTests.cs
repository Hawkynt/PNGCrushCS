using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using FileFormat.Core;
using FileFormat.Rl2;

namespace Hawkynt.FileFormats.Video.Tests.Formats.Rl2;

[TestFixture]
public sealed class Rl2ContainerTests {
  internal static byte[] Fixture(bool background, bool audio) {
    var table = 804 + (background ? 2 : 0);
    var start = table + 24;
    var file = new byte[start + 4 + (audio ? 4 : 0)];
    "FORM"u8.CopyTo(file);
    (background ? "RLV3"u8 : "RLV2"u8).CopyTo(file.AsSpan(8));
    BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(4), background ? 2u : 0u);
    BinaryPrimitives.WriteUInt32BigEndian(file.AsSpan(12), (uint)(file.Length - 16));
    BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(16), 2);
    if (audio) {
      BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(22), 1);
      BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(24), 8000);
      BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(26), 1);
      BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(28), 2);
    }
    file[36 + 3] = 255;
    if (background) {
      file[804] = 0x80;
      file[805] = 0;
    }
    var size = audio ? 4 : 2;
    for (var i = 0; i < 2; ++i) {
      BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(table + i * 4), (uint)size);
      BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(table + 8 + i * 4), (uint)(start + i * size));
      BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(table + 16 + i * 4), audio ? 0x12340002u : 0u);
      if (audio) {
        file[start + i * size] = (byte)(10 + i);
        file[start + i * size + 1] = (byte)(20 + i);
      }
      file[start + (i + 1) * size - 2] = 0x80;
    }
    return file;
  }

  [TestCase(false, false)]
  [TestCase(true, false)]
  [TestCase(false, true)]
  [TestCase(true, true)]
  [Category("Unit")]
  public void IndexedVariantsRoundTrip(bool background, bool audio) {
    var file = Fixture(background, audio);
    Assert.That(VideoFormatRegistry.Detect(file).ToString(), Is.EqualTo("Rl2"));
    var container = Rl2Container.FromBytes(file);
    var streams = Rl2Container.Streams(container);
    var packets = Rl2Container.ReadPackets(container).ToArray();
    Assert.Multiple(() => {
      Assert.That(streams.Count, Is.EqualTo(audio ? 2 : 1));
      Assert.That(streams[0].Width, Is.EqualTo(320));
      Assert.That(streams[0].Height, Is.EqualTo(200));
      Assert.That(streams[0].CodecPrivateData.Length, Is.EqualTo(background ? 776 : 774));
      Assert.That(streams[0].TimeBase, Is.EqualTo(audio ? new Rational(2, 8000) : new Rational(1103, 11025)));
      Assert.That(packets.Length, Is.EqualTo(audio ? 4 : 2));
      Assert.That(Rl2Container.ReadVideoFrame(container, 1).PresentationTimestamp, Is.EqualTo(1));
      Assert.That(packets.All(p => p.IsKeyFrame), Is.True);
      if (audio) {
        Assert.That(packets[2].PresentationTimestamp, Is.EqualTo(2));
        Assert.That(packets[2].Data.ToArray(), Is.EqualTo(new byte[] { 11, 21 }));
      }
    });
    Assert.That(VideoIO.Mux<Rl2Writer>(streams, packets), Is.EqualTo(file));
  }

  /// <summary>Given a silent film, when its rate is not RL2's own, then the sound fields state it and no sound track appears.</summary>
  [TestCase(1, 10, 1, 1102, 11020)]
  [TestCase(1001, 24000, 1, 1001, 24000)]
  [TestCase(40, 1000, 1, 441, 11025)]
  [TestCase(1177, 11025, 1, 1177, 11025)]
  [TestCase(1103, 11025, 0, 0, 0)]
  [Category("Unit")]
  public void SilentFilmsKeepTheirFrameRate(int numerator, int denominator, int sound, int samples, int rate) {
    MediaStreamInfo stream = new() {
      Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("RL2V"), Width = 320, Height = 200,
      TimeBase = new(numerator, denominator), CodecPrivateData = new byte[774],
    };
    var file = VideoIO.Mux<Rl2Writer>([stream], [new CodedPacket(0, new byte[] { 0x80, 0 }, 0, 0, 1, true)]);
    var container = Rl2Container.FromBytes(file);
    var streams = Rl2Container.Streams(container);
    int Field(int at) => BinaryPrimitives.ReadUInt16LittleEndian(file.AsSpan(at));
    Assert.Multiple(() => {
      Assert.That((Field(22), Field(28), Field(24)), Is.EqualTo((sound, samples, rate)));
      Assert.That(streams, Has.Count.EqualTo(1));
      Assert.That((double)streams[0].TimeBase.Numerator / streams[0].TimeBase.Denominator, Is.EqualTo((double)numerator / denominator).Within(1e-12));
      Assert.That(VideoIO.Mux<Rl2Writer>(streams, Rl2Container.ReadPackets(container)), Is.EqualTo(file));
    });
  }

  [Test]
  [Category("Unit")]
  public void AFrameRateTooFineForTheHeaderIsRefused() {
    MediaStreamInfo stream = new() {
      Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("RL2V"), Width = 320, Height = 200,
      TimeBase = new(1, 90001), CodecPrivateData = new byte[774],
    };
    Assert.Throws<NotSupportedException>(() => VideoIO.Mux<Rl2Writer>([stream], []));
  }

  [Test]
  [Category("Unit")]
  public void TruncatedLastPacketDoesNotHideFirstPacket() {
    var file = Fixture(false, false)[..^1];
    var container = Rl2Container.FromBytes(file);
    using var packets = Rl2Container.ReadPackets(container).GetEnumerator();
    Assert.That(packets.MoveNext(), Is.True);
    Assert.That(packets.Current.Data.ToArray(), Is.EqualTo(new byte[] { 0x80, 0 }));
    Assert.Throws<InvalidDataException>(() => packets.MoveNext());
  }

  [Test]
  [Category("Unit")]
  public void CorruptTableAndSignatureAreRejected() {
    var file = Fixture(false, false);
    file[0] ^= 1;
    Assert.That(Rl2Container.MatchesSignature(file), Is.Not.True);
    Assert.That(VideoFormatRegistry.Detect(file).ToString(), Is.Not.EqualTo("Rl2"));
    file[0] ^= 1;
    BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(16), uint.MaxValue);
    Assert.Throws<InvalidDataException>(() => Rl2Container.FromBytes(file));
  }

  [Test]
  [Category("Unit")]
  public void WriterRejectsUnknownStreamsAndDiscontinuousTiming() {
    var container = Rl2Container.FromBytes(Fixture(false, true));
    var streams = Rl2Container.Streams(container);
    var writer = Rl2Writer.Create(streams, Rl2Container.Metadata(container));
    Assert.Throws<NotSupportedException>(() => writer.WritePacket(new CodedPacket(2, new byte[] { 1 })));
    Assert.Throws<NotSupportedException>(() => writer.WritePacket(new CodedPacket(0, new byte[] { 1 }, 7)));
    writer.WritePacket(new CodedPacket(1, new byte[] { 1, 2 }, 0, 0, 2, true));
    Assert.Throws<InvalidDataException>(() => writer.Finish());
  }

  [Test]
  [Category("Unit")]
  public void IndexPointsIntoHeaderOrOverlappingChunksAreRejected() {
    var file = Fixture(false, false);
    BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(804 + 8), 0);
    Assert.Throws<InvalidDataException>(() => Rl2Container.FromBytes(file));
    file = Fixture(false, false);
    var offset = BinaryPrimitives.ReadUInt32LittleEndian(file.AsSpan(804 + 8));
    BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(804 + 12), offset + 1);
    Assert.Throws<InvalidDataException>(() => Rl2Container.FromBytes(file));
  }

}
