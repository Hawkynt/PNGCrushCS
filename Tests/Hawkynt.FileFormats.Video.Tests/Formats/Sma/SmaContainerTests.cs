using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using FileFormat.Core;
using FileFormat.Sma;

namespace Hawkynt.FileFormats.Video.Tests.Formats.Sma;

[TestFixture]
public sealed class SmaContainerTests {

  private static byte[] _Fixture() => [
    0x10, 1, 0, 0x40, 1, 0xc8, 0, 0x85, 4, 0, 0, 0,
    2, 0, 3, 0, 3, 0, 0, 0,
    0, 0, 0, 0, 1, 0, 0, 0,
    4, 0, 5, 0, 2, 0, 0, 0,
    0, 0, 0, 0, 1, 0, 0, 0,
    1, 0x81, 0x42,
    3,
    4, 0x55,
    32,
  ];

  [Test]
  [Category("Unit")]
  public void GivenIndexedAnimation_WhenDemuxed_ThenEveryModeAndPrivateFieldIsPreserved() {
    var file = _Fixture();
    var container = SmaContainer.FromBytes(file);
    var stream = SmaContainer.Streams(container).Single();
    var packets = SmaContainer.ReadPackets(container).ToArray();
    Assert.Multiple(() => {
      Assert.That(VideoFormatRegistry.Detect(file), Is.EqualTo(VideoFormat.Sma));
      Assert.That(VideoFormatRegistry.ByExtension(".sma"), Does.Contain(VideoFormat.Sma));
      Assert.That(stream.Codec, Is.EqualTo(CodecTag.FromCharacters("SMA ")));
      Assert.That(stream.CodecId, Is.EqualTo("SMA"));
      Assert.That(stream.Width, Is.EqualTo(320));
      Assert.That(stream.Height, Is.EqualTo(200));
      Assert.That(stream.DeclaredFrameCount, Is.EqualTo(4));
      Assert.That(stream.TimeBase, Is.EqualTo(Rational.Unknown));
      Assert.That(stream.FrameRate, Is.EqualTo(Rational.Unknown));
      Assert.That(stream.ContainerPrivateData.ToArray(), Is.EqualTo(new byte[] { 0x85 }));
      Assert.That(packets.Select(p => p.Data.ToArray()), Is.EqualTo(new byte[][] { [1, 0x81, 0x42], [3], [4, 0x55], [32] }));
      Assert.That(packets[0].ContainerPrivateData.ToArray(), Is.EqualTo(new byte[] { 2, 0, 3, 0 }));
      Assert.That(packets[2].ContainerPrivateData.ToArray(), Is.EqualTo(new byte[] { 4, 0, 5, 0 }));
      Assert.That(packets.Sum(p => p.Data.Length), Is.EqualTo(file.Length - 44));
      Assert.That(packets.All(p => p.StreamIndex == 0 && !p.IsKeyFrame && p.PresentationTimestamp == null && p.DecodeTimestamp == null && p.Duration == null), Is.True);
      Assert.That(SmaContainer.ReadPackets(container, 1), Is.Empty);
      Assert.That(SmaContainer.ReadPackets(container, 0), Is.EqualTo(packets));
      Assert.That(VideoFormatRegistry.ReadPackets(file).Select(p => p.Data.ToArray()), Is.EqualTo(packets.Select(p => p.Data.ToArray())));
      Assert.That(VideoFormatRegistry.CanDecode(stream), Is.False);
      Assert.That(VideoFormatRegistry.GetEntry(VideoFormat.Sma)!.Mux, Is.Null);
    });
    Assert.That(Assert.Throws<NotSupportedException>(() => VideoFormatRegistry.CreateDecoder(stream))!.Message, Does.Contain("SMA"));
    Assert.That(Assert.Throws<NotSupportedException>(() => VideoFormatRegistry.Mux(VideoFormat.Sma, [stream], packets))!.Message, Does.Contain("Sma"));
  }

  [Test]
  [Category("Unit")]
  public void GivenAHeaderPrefix_WhenProbed_ThenBodyIsNotRequired() {
    var file = _Fixture();
    Assert.That(SmaContainer.MatchesSignature(file.AsSpan(0, 20)), Is.True);
    Array.Clear(file, 0, 16);
    Assert.That(SmaContainer.MatchesSignature(file), Is.Not.True);
    Assert.That(VideoFormatRegistry.Detect(file), Is.Not.EqualTo(VideoFormat.Sma));
  }

  [Test]
  [Category("Unit")]
  public void GivenEveryTruncation_WhenOpened_ThenReject() {
    var file = _Fixture();
    for (var length = 0; length < file.Length; ++length)
      Assert.Throws<InvalidDataException>(() => SmaContainer.FromSpan(file.AsSpan(0, length)), $"length {length}");
  }

  [TestCase(8, uint.MaxValue)]
  [TestCase(16, uint.MaxValue)]
  [TestCase(16, 0u)]
  [TestCase(16, 2u)]
  [Category("Unit")]
  public void GivenDamagedTable_WhenOpened_ThenReject(int offset, uint value) {
    var file = _Fixture();
    BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(offset), value);
    Assert.Throws<InvalidDataException>(() => SmaContainer.FromBytes(file));
  }

  [Test]
  [Category("Unit")]
  public void GivenInvalidGeometryOrVersion_WhenOpened_ThenReject() {
    var file = _Fixture();
    file[3] = file[4] = 0;
    Assert.That(SmaContainer.MatchesSignature(file), Is.Not.True);
    Assert.Throws<InvalidDataException>(() => SmaContainer.FromBytes(file));
    file = _Fixture();
    file[1] = 2;
    Assert.That(SmaContainer.MatchesSignature(file), Is.Not.True);
    Assert.Throws<NotSupportedException>(() => SmaContainer.FromBytes(file));
  }

  [Test]
  [Category("Unit")]
  public void GivenTableLargerThanRegistryProbe_WhenDemuxed_ThenEveryPacketIsRetained() {
    const int count = 600;
    const int body = 12 + count * 8;
    var file = new byte[body + count];
    _Fixture().AsSpan(0, 8).CopyTo(file);
    BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(8), count);
    for (var i = 0; i < count; ++i) {
      BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(16 + i * 8), 1);
      file[body + i] = (byte)(i % 256);
    }

    Assert.That(VideoFormatRegistry.Detect(file), Is.EqualTo(VideoFormat.Sma));
    var packets = VideoFormatRegistry.ReadPackets(file).ToArray();
    Assert.That(packets, Has.Length.EqualTo(count));
    for (var i = 0; i < count; ++i) {
      Assert.That(packets[i].Data.Length, Is.EqualTo(1));
      Assert.That(packets[i].Data.Span[0], Is.EqualTo((byte)(i % 256)));
    }
  }

  [Test]
  [Category("Unit")]
  public void GivenSurplusBody_WhenOpened_ThenReject() {
    byte[] file = [.. _Fixture(), 0];
    Assert.That(SmaContainer.MatchesSignature(file), Is.False);
    Assert.Throws<InvalidDataException>(() => SmaContainer.FromBytes(file));
  }

  [Test]
  [Category("Unit")]
  public void GivenIndexedAnimation_WhenReadThroughRegistry_ThenMetadataIdentifiesItsOnlyStream() {
    var metadata = VideoFormatRegistry.ReadMetadata(_Fixture());
    Assert.That(metadata.Streams, Has.Count.EqualTo(1));
    Assert.That(VideoFormatRegistry.ByMimeType("video/x-makh-shevet-sma"), Is.EqualTo(VideoFormat.Sma));
  }
}
