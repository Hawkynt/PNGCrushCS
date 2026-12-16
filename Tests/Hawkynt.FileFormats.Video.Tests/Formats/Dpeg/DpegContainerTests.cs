using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using FileFormat.Core;
using FileFormat.Dpeg;

namespace Hawkynt.FileFormats.Video.Tests.Formats.Dpeg;

[TestFixture]
public sealed class DpegContainerTests {

  [TestCase(0)]
  [TestCase(1)]
  [TestCase(5)]
  [Category("Unit")]
  public void GivenRawAndInterRecords_WhenDemuxed_ThenPreservePayloadAndFlags(int sizeBias) {
    var file = CreateFixture(sizeBias, false);
    var container = DpegContainer.FromBytes(file);
    var stream = DpegContainer.Streams(container).Single();
    var packets = DpegContainer.ReadPackets(container).ToArray();
    Assert.Multiple(() => {
      Assert.That(VideoFormatRegistry.Detect(file), Is.EqualTo(VideoFormat.Dpeg));
      Assert.That(stream.Codec, Is.EqualTo(CodecTag.FromCharacters("dpeg")));
      Assert.That(stream.Width, Is.EqualTo(8));
      Assert.That(stream.Height, Is.EqualTo(8));
      Assert.That(stream.BitsPerPixel, Is.EqualTo(8));
      Assert.That(stream.FrameRate, Is.EqualTo(Rational.Unknown));
      Assert.That(packets, Has.Length.EqualTo(2));
      Assert.That(packets[0].Data.Length, Is.EqualTo(832));
      Assert.That(packets[0].IsKeyFrame, Is.True);
      Assert.That(packets[1].IsKeyFrame, Is.False);
      Assert.That(packets[1].Data.ToArray(), Is.EqualTo(new byte[] { 0xC0, 7 }));
      Assert.That(packets.Select(p => p.PresentationTimestamp), Is.EqualTo(new long?[] { 0, 1 }));
      Assert.That(VideoIO.Mux<DpegWriter>([stream], packets), Is.EqualTo(file));
    });
  }

  [Test]
  [Category("Unit")]
  public void GivenAudioAndScaledIntra_WhenDemuxed_ThenSeparateAudioAndVideo() {
    var file = CreateFixture(1, true);
    var container = DpegContainer.FromBytes(file);
    var streams = DpegContainer.Streams(container);
    var packets = DpegContainer.ReadPackets(container).ToArray();
    Assert.Multiple(() => {
      Assert.That(streams, Has.Count.EqualTo(2));
      Assert.That(streams[1].Codec, Is.EqualTo(CodecTag.FromCharacters("dpad")));
      Assert.That(streams[1].SampleRate, Is.EqualTo(22050));
      Assert.That(streams[1].Channels, Is.EqualTo(1));
      Assert.That(packets.Select(p => p.StreamIndex), Is.EqualTo(new[] { 1, 0, 0 }));
      Assert.That(packets[0].Data.ToArray(), Is.EqualTo(new byte[] { 3, 0, 128, 0, 0x11 }));
      Assert.That(packets[0].Duration, Is.EqualTo(3));
      Assert.That(packets[1].Data.Length, Is.EqualTo(800));
      Assert.That(DpegContainer.ReadPackets(container, 1).Count(), Is.EqualTo(1));
      Assert.That(VideoIO.Mux<DpegWriter>(streams, packets), Is.EqualTo(file));
    });
  }

  [Test]
  [Category("Unit")]
  public void GivenTruncatedInter_WhenWalked_ThenFirstCompleteFrameSurvives() {
    var file = CreateFixture(1, false);
    var container = DpegContainer.FromBytes(file[..^6]);
    using var packets = DpegContainer.ReadPackets(container).GetEnumerator();
    Assert.That(packets.MoveNext(), Is.True);
    Assert.That(packets.Current.Data.Length, Is.EqualTo(832));
    Assert.Throws<InvalidDataException>(() => packets.MoveNext());
  }

  [Test]
  [Category("Unit")]
  public void GivenOpaqueTrailer_WhenDemuxed_ThenItIsNotAFrameAndMuxRefusesIt() {
    var fixture = CreateFixture(1, false);
    var file = fixture.Concat(new byte[] { 9, 8, 7 }).ToArray();
    BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(0x8C), (uint)fixture.Length);
    var container = DpegContainer.FromBytes(file);
    var packets = DpegContainer.ReadPackets(container).ToArray();
    Assert.That(packets, Has.Length.EqualTo(2));
    Assert.Throws<NotSupportedException>(() => VideoIO.Mux<DpegWriter>(DpegContainer.Streams(container), packets));
  }

  [Test]
  [Category("Unit")]
  public void GivenBrokenStringOrUnknownFrameFlag_WhenRead_ThenRefuse() {
    var file = CreateFixture(1, false);
    file[0] = 0xFF;
    Assert.That(DpegContainer.MatchesSignature(file), Is.Not.True);
    file[0] = (byte)'D';
    file[260] = 0x82;
    Assert.Throws<NotSupportedException>(() => DpegContainer.ReadPackets(DpegContainer.FromBytes(file)).ToArray());
  }

  internal static byte[] CreateFixture(int sizeBias, bool audio) {
    var header = new byte[256];
    "DPEG test"u8.CopyTo(header);
    "Escal fixture"u8.CopyTo(header.AsSpan(0x28));
    header[0x50] = 7;
    BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(0x5A), 8);
    BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(0x5C), 8);
    if (audio) {
      BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(0x6C), 22050);
      BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(0x6E), 1);
    }

    using var output = new MemoryStream();
    output.Write(header);
    var picture = new byte[768 + (audio ? 32 : 64)];
    if (audio) {
      _Record(output, sizeBias, 7, new byte[] { 5, 0, 3, 0, 128, 0, 0x11 }.Concat(picture).ToArray());
      _Record(output, sizeBias, 8, [0, 0, 0xC0, 7]);
    } else {
      _Record(output, sizeBias, 2, picture);
      _Record(output, sizeBias, 8, [0xC0, 7]);
    }
    output.Write(new byte[5]);
    return output.ToArray();
  }

  private static void _Record(Stream output, int sizeBias, byte flags, byte[] payload) {
    Span<byte> prefix = stackalloc byte[5];
    BinaryPrimitives.WriteUInt32LittleEndian(prefix, (uint)(payload.Length + sizeBias));
    prefix[4] = flags;
    output.Write(prefix);
    output.Write(payload);
  }
}
