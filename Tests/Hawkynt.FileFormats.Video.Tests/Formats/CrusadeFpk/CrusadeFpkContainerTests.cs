using System;
using System.IO;
using System.Linq;
using FileFormat.Core;
using FileFormat.CrusadeFpk;

namespace Hawkynt.FileFormats.Video.Tests.Formats.CrusadeFpk;

[TestFixture]
public sealed class CrusadeFpkContainerTests {

  private static byte[] _Fixture() {
    byte[] header = [70, 80, 75, 95, 86, 49, 46, 48, 3, 0, 15, 0];
    byte[] first = [0x10, 0, 0, 0, 2, 0, 1, 0, 4, 0, 2, 0, 0, 0, 0, 0, 1, 2];
    byte[] palette = [0x04, 0, 0, 0, 2, 0, 1, 0, 0, 0, 0, 0];
    byte[] repeat = [0, 0, 0, 0, 2, 0, 1, 0, 0, 0, 0, 0];
    return [..header, ..first, ..palette, ..new byte[765], ..repeat];
  }

  [Test]
  [Category("Unit")]
  public void GivenRecords_WhenDemuxed_ThenPreserveTimingAndPaletteRecord() {
    var file = _Fixture();
    var container = CrusadeFpkContainer.FromBytes(file);
    var stream = CrusadeFpkContainer.Streams(container).Single();
    var packets = CrusadeFpkContainer.ReadPackets(container).ToArray();
    Assert.Multiple(() => {
      Assert.That(VideoFormatRegistry.Detect(file), Is.EqualTo(VideoFormat.CrusadeFpk));
      Assert.That(stream.Codec, Is.EqualTo(CodecTag.FromCharacters("fpk ")));
      Assert.That(stream.FrameRate, Is.EqualTo(new Rational(15, 1)));
      Assert.That(stream.TimeBase, Is.EqualTo(new Rational(1, 15)));
      Assert.That(stream.Width, Is.EqualTo(2));
      Assert.That(stream.Height, Is.EqualTo(1));
      Assert.That(stream.DeclaredFrameCount, Is.EqualTo(3));
      Assert.That(packets.Select(p => p.Data.Length), Is.EqualTo(new[] {18, 777, 12}));
      Assert.That(packets.Select(p => p.PresentationTimestamp), Is.EqualTo(new long?[] {0, 1, 2}));
      Assert.That(packets.Select(p => p.DecodeTimestamp), Is.EqualTo(new long?[] {0, 1, 2}));
      Assert.That(packets.Select(p => p.Duration), Is.All.EqualTo(1));
      Assert.That(packets.Select(p => p.IsKeyFrame), Is.All.False);
      Assert.That(CrusadeFpkContainer.ReadPackets(container, 1), Is.Empty);
      Assert.That(VideoFormatRegistry.CanDecode(stream), Is.False);
    });
  }

  [Test]
  [Category("Unit")]
  public void GivenCompleteRecords_WhenRemuxed_ThenFileIsIdentical() {
    var file = _Fixture();
    var result = VideoFormatRegistry.Mux(VideoFormat.CrusadeFpk,
      VideoFormatRegistry.ReadStreams(file), VideoFormatRegistry.ReadPackets(file),
      VideoFormatRegistry.ReadMetadata(file));
    Assert.That(result, Is.EqualTo(file));
  }

  [Test]
  [Category("Unit")]
  public void GivenTruncation_WhenWalking_ThenEarlierRecordsSurvive() {
    var file = _Fixture()[..^1];
    using var packets = CrusadeFpkContainer.ReadPackets(CrusadeFpkContainer.FromBytes(file)).GetEnumerator();
    Assert.That(packets.MoveNext(), Is.True);
    Assert.That(packets.MoveNext(), Is.True);
    Assert.Throws<InvalidDataException>(() => packets.MoveNext());
  }

  [Test]
  [Category("Unit")]
  public void GivenWrongSignatureOrZeroRate_WhenOpening_ThenRefuse() {
    var file = _Fixture();
    file[0] ^= 1;
    Assert.That(CrusadeFpkContainer.MatchesSignature(file), Is.Not.True);
    Assert.That(VideoFormatRegistry.Detect(file), Is.Not.EqualTo(VideoFormat.CrusadeFpk));
    Assert.Throws<NotSupportedException>(() => CrusadeFpkContainer.FromBytes(file));
    file[0] ^= 1;
    file[10] = 0;
    Assert.Throws<InvalidDataException>(() => CrusadeFpkContainer.FromBytes(file));
  }

  [Test]
  [Category("Unit")]
  public void GivenUnknownFlagsOrTrailingBytes_WhenWalking_ThenRefuse() {
    var file = _Fixture();
    file[12] |= 0x80;
    Assert.Throws<NotSupportedException>(() => CrusadeFpkContainer.ReadPackets(CrusadeFpkContainer.FromBytes(file)).ToArray());
    Assert.Throws<InvalidDataException>(() => CrusadeFpkContainer.ReadPackets(CrusadeFpkContainer.FromBytes([.._Fixture(), 0])).ToArray());
  }

  [Test]
  [Category("Unit")]
  public void GivenInvalidPacketTimingOrLength_WhenMuxing_ThenRefuse() {
    var file = _Fixture();
    var streams = VideoFormatRegistry.ReadStreams(file);
    var packet = VideoFormatRegistry.ReadPackets(file).First();
    Assert.Throws<InvalidDataException>(() => VideoFormatRegistry.Mux(VideoFormat.CrusadeFpk, streams, [packet with { PresentationTimestamp = 4 }]));
    Assert.Throws<InvalidDataException>(() => VideoFormatRegistry.Mux(VideoFormat.CrusadeFpk, streams, [packet with { Data = packet.Data[..^1] }]));
  }

  [Test]
  [Category("Unit")]
  public void GivenDescriptiveMetadata_WhenMuxing_ThenRefuse() {
    var streams = VideoFormatRegistry.ReadStreams(_Fixture());
    Assert.Throws<NotSupportedException>(() => CrusadeFpkWriter.Create(streams, new VideoMetadata { Title = "Crusade" }));
    Assert.That(CrusadeFpkWriter.Create(streams, new VideoMetadata()), Is.Not.Null);
  }

  [TestCase(0x10)]
  [TestCase(0x11)]
  [TestCase(0x12)]
  [TestCase(0x13)]
  [TestCase(0x17)]
  [Category("Unit")]
  public void GivenCompressionFlags_WhenRemuxing_ThenKeepOpaqueStreams(int flags) {
    var file = _Fixture();
    file[12] = (byte)flags;
    if ((flags & 4) != 0)
      file = [..file[..24], ..new byte[765], ..file[24..]];
    var packets = VideoFormatRegistry.ReadPackets(file).ToArray();
    Assert.That(packets[0].Data.ToArray(), Is.EqualTo(file[12..(12 + ((flags & 4) != 0 ? 783 : 18))]));
    Assert.That(VideoFormatRegistry.Mux(VideoFormat.CrusadeFpk,
      VideoFormatRegistry.ReadStreams(file), packets), Is.EqualTo(file));
  }
}
