using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using FileFormat.Core;
using FileFormat.Imv;

namespace Hawkynt.FileFormats.Video.Tests.Formats.Imv;

[TestFixture]
public sealed class ImvContainerTests {

  [Test]
  [Category("Unit")]
  public void GivenTwoSegments_WhenDemuxed_ThenAudioVideoAndPaletteRetainTheirTimingAndBytes() {
    var file = _Fixture();
    Assert.That(VideoFormatRegistry.Detect(file), Is.EqualTo(VideoFormat.Imv));
    var container = ImvContainer.FromBytes(file);
    var streams = ImvContainer.Streams(container);
    var packets = ImvContainer.ReadPackets(container).ToArray();
    Assert.Multiple(() => {
      Assert.That(streams, Has.Count.EqualTo(2));
      Assert.That(streams[0].CodecId, Is.EqualTo("imv"));
      Assert.That(streams[0].Width, Is.EqualTo(8));
      Assert.That(streams[0].Height, Is.EqualTo(1));
      Assert.That(streams[0].DeclaredFrameCount, Is.EqualTo(2));
      Assert.That(streams[0].TimeBase, Is.EqualTo(new Rational(1, 15)));
      Assert.That(streams[0].ContainerPrivateData.Length, Is.EqualTo(24));
      Assert.That(streams[1].SampleRate, Is.EqualTo(22050));
      Assert.That(streams[1].Channels, Is.EqualTo(1));
      Assert.That(streams[1].BitsPerSample, Is.EqualTo(8));
      Assert.That(packets.Select(p => p.StreamIndex), Is.EqualTo(new[] { 0, 1, 0, 0, 1, 0 }));
      Assert.That(packets.Select(p => p.PresentationTimestamp), Is.EqualTo(new long?[] { 0, 0, 0, 1, 1470, 1 }));
      Assert.That(packets.Select(p => p.Duration), Is.EqualTo(new long?[] { 0, 1470, 1, 0, 1470, 1 }));
      Assert.That(packets[0].Data.ToArray(), Is.EqualTo(new byte[] { 0, 0, 1, 0, 63, 0, 0, 0, 0, 0 }));
      Assert.That(packets[1].Data.ToArray(), Is.All.EqualTo(0x81));
      Assert.That(packets[2].Data.ToArray(), Is.EqualTo(new byte[] { 1, 2, 3, 4, 5, 6, 7, 8 }));
      Assert.That(packets[2].IsKeyFrame, Is.True);
      Assert.That(packets[4].Data.ToArray(), Is.All.EqualTo(0x82));
      Assert.That(packets[5].IsKeyFrame, Is.False);
      Assert.That(packets[5].ContainerPrivateData.Span[0], Is.EqualTo(4));
      Assert.That(ImvContainer.ReadPackets(container, 1).Count(), Is.EqualTo(2));
      Assert.That(ImvContainer.ReadPackets(container, 2), Is.Empty);
      Assert.That(VideoFormatRegistry.GetEntry(VideoFormat.Imv)!.Mux, Is.Null);
    });
  }

  [Test]
  [Category("Unit")]
  public void GivenTruncatedSecondFrame_WhenWalking_ThenCompleteFirstFrameSurvives() {
    var file = _Fixture()[..2200];
    using var packets = ImvContainer.ReadPackets(ImvContainer.FromBytes(file)).GetEnumerator();
    for (var i = 0; i < 4; ++i)
      Assert.That(packets.MoveNext(), Is.True);
    Assert.Throws<InvalidDataException>(() => packets.MoveNext());
  }

  [Test]
  [Category("Unit")]
  public void GivenDamagedSignatureOrBlockLink_WhenReading_ThenItIsRejected() {
    var file = _Fixture();
    file[0] ^= 1;
    Assert.That(ImvContainer.MatchesSignature(file), Is.Not.True);
    Assert.That(ImvContainer.MatchesSignature(file.AsSpan(0, 49)), Is.Not.True);
    file[0] ^= 1;
    file[116] ^= 1;
    Assert.Throws<InvalidDataException>(() => ImvContainer.ReadPackets(ImvContainer.FromBytes(file)).ToArray());
  }

  [Test]
  [Category("Unit")]
  public void GivenOversizedBlock_WhenWalking_ThenItDoesNotAllocateFromTheLength() {
    var file = _Fixture();
    BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(112), uint.MaxValue);
    Assert.Throws<InvalidDataException>(() => ImvContainer.ReadPackets(ImvContainer.FromBytes(file)).ToArray());
  }

  [TestCase(8, true)]
  [TestCase(0x20, true)]
  [TestCase(4, false)]
  [Category("Unit")]
  public void GivenKnownFrameType_WhenDemuxed_ThenItRetainsTheTypeAndKeyFlag(int type, bool keyFrame) {
    var file = _Fixture();
    _Word(file, 120, (ushort)type);
    var video = ImvContainer.ReadPackets(ImvContainer.FromBytes(file), 0).First(p => p.Duration == 1);
    Assert.Multiple(() => {
      Assert.That(video.ContainerPrivateData.Span[0], Is.EqualTo(type));
      Assert.That(video.IsKeyFrame, Is.EqualTo(keyFrame));
      Assert.That(video.Data.ToArray(), Is.EqualTo(new byte[] { 1, 2, 3, 4, 5, 6, 7, 8 }));
    });
  }

  [Test]
  [Category("Unit")]
  public void GivenNonForwardSegmentLink_WhenWalking_ThenItIsRejected() {
    var file = _Fixture();
    _Word(file, 2058, 1);
    Assert.Throws<InvalidDataException>(() => ImvContainer.ReadPackets(ImvContainer.FromBytes(file)).ToArray());
  }

  [Test]
  [Category("Unit")]
  public void GivenUnknownBlockOrAudioLayout_WhenWalking_ThenItIsRefused() {
    var file = _Fixture();
    _Word(file, 120, 0x777);
    Assert.Throws<NotSupportedException>(() => ImvContainer.ReadPackets(ImvContainer.FromBytes(file)).ToArray());
    _Word(file, 120, 8);
    _Word(file, 126, 1487);
    Assert.Throws<NotSupportedException>(() => ImvContainer.ReadPackets(ImvContainer.FromBytes(file)).ToArray());
  }

  private static byte[] _Fixture() {
    var file = new byte[4096];
    _Block(file, 0, 40, 0, 2);
    _Word(file, 10, 1);
    _Block(file, 40, 28, 40, 1);
    BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(52), 2);
    _Word(file, 56, 8);
    _Word(file, 58, 1);
    _Word(file, 60, 15);
    _Word(file, 62, 22050);
    _Block(file, 68, 24, 28, 0x200);
    _Palette(file, 92, 24);
    _Frame(file, 112, 20, 8, 0x81);
    _Block(file, 2048, 40, 0, 2);
    _Palette(file, 2088, 40);
    _Frame(file, 2108, 20, 4, 0x82);
    return file;
  }

  private static void _Palette(byte[] file, int at, uint previous) {
    _Block(file, at, 20, previous, 0x40);
    _Word(file, at + 12, 1);
    file[at + 14] = 63;
  }

  private static void _Frame(byte[] file, int at, uint previous, ushort type, byte audio) {
    _Block(file, at, 1494, previous, type);
    _Word(file, at + 14, 1488);
    file.AsSpan(at + 16, 1470).Fill(audio);
    new byte[] { 1, 2, 3, 4, 5, 6, 7, 8 }.CopyTo(file, at + 1486);
  }

  private static void _Block(byte[] file, int at, uint size, uint previous, ushort type) {
    BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(at), size);
    BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(at + 4), previous);
    _Word(file, at + 8, type);
  }

  private static void _Word(byte[] file, int at, ushort value)
    => BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(at), value);
}
