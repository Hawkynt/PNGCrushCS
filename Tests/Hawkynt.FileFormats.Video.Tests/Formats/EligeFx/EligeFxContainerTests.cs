using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using FileFormat.Core;
using FileFormat.EligeFx;

namespace Hawkynt.FileFormats.Video.Tests.Formats.EligeFx;

[TestFixture]
public sealed class EligeFxContainerTests {

  [Test]
  [Category("Unit")]
  public void GivenOrdinaryFrames_WhenDemuxed_ThenOperandsAndHeaderArePreserved() {
    byte[] first = [0x30, 2, 2, 0, 63, 0, 0x25, 0x41, 0, 7, 0x80, 0, 0xC0, 0];
    byte[] second = [0x20, 0x01, 1, 0, 7, 0x02, 0, 0, 0x03, 0,
      0x21, 0x11, 1, 0, 0, 9, 0x12, 0, 0, 0, 0x13, 0, 0, 0];
    var data = _File(first, second, [0]);
    var container = EligeFxContainer.FromBytes(data);
    var stream = EligeFxContainer.Streams(container).Single();
    var packets = EligeFxContainer.ReadPackets(container).ToArray();

    Assert.Multiple(() => {
      Assert.That(VideoFormatRegistry.Detect(data), Is.EqualTo(VideoFormat.EligeFx));
      Assert.That(stream.CodecId, Is.EqualTo("fx"));
      Assert.That(stream.Codec, Is.EqualTo(CodecTag.FromCharacters("fx  ")));
      Assert.That(stream.Width, Is.EqualTo(16));
      Assert.That(stream.Height, Is.EqualTo(8));
      Assert.That(stream.BitsPerPixel, Is.EqualTo(8));
      Assert.That(stream.TimeBase, Is.EqualTo(Rational.Unknown));
      Assert.That(stream.ContainerPrivateData.ToArray(), Is.EqualTo(data[..32]));
      Assert.That(packets.Select(p => p.Data.ToArray()), Is.EqualTo(new[] { first, second, new byte[] { 0 } }));
      Assert.That(packets.All(p => p.PresentationTimestamp == null && !p.IsKeyFrame), Is.True);
      Assert.That(EligeFxContainer.ReadPackets(container, 1), Is.Empty);
      Assert.That(VideoFormatRegistry.Mux(VideoFormat.EligeFx, [stream], packets), Is.EqualTo(data));
    });

    data[0] ^= 1;
    Assert.That(EligeFxContainer.MatchesSignature(data), Is.Not.True);
  }

  [TestCase(new byte[] { 0x41, 1 })]
  [TestCase(new byte[] { 0x11, 1 })]
  [TestCase(new byte[] { 0x80 })]
  [TestCase(new byte[] { 0x30, 0, 0, 1, 2 })]
  [TestCase(new byte[] { 0x25 })]
  [Category("Unit")]
  public void GivenTruncatedOperand_WhenWalked_ThenEarlierFrameSurvives(byte[] partial) {
    var complete = _File([0], partial.Concat(new byte[] { 0, 0, 0, 0 }).ToArray());
    var data = complete[..^4];
    using var packets = EligeFxContainer.ReadPackets(EligeFxContainer.FromBytes(data)).GetEnumerator();
    Assert.That(packets.MoveNext(), Is.True);
    Assert.That(packets.Current.Data.ToArray(), Is.EqualTo(new byte[] { 0 }));
    Assert.Throws<InvalidDataException>(() => packets.MoveNext());
  }

  [Test]
  [Category("Unit")]
  public void GivenMask_WhenWalked_ThenUnsupportedSyntaxIsNamed() {
    var container = EligeFxContainer.FromBytes(_File(new byte[] { 0x24, 0 }));
    Assert.That(() => EligeFxContainer.ReadPackets(container).ToArray(),
      Throws.TypeOf<NotSupportedException>().With.Message.Contains("mask"));
  }

  [Test]
  [Category("Unit")]
  public void GivenInvalidPacketOrExtraStream_WhenMuxed_ThenRefuse() {
    var stream = EligeFxContainer.Streams(EligeFxContainer.FromBytes(_File(new byte[] { 0 }))).Single();
    Assert.Throws<NotSupportedException>(() => EligeFxWriter.Create([stream, stream], VideoMetadata.Empty));
    var writer = EligeFxWriter.Create([stream], VideoMetadata.Empty);
    Assert.Throws<InvalidDataException>(() => writer.WritePacket(new(0, new byte[] { 0, 0 })));
    Assert.Throws<NotSupportedException>(() => writer.WritePacket(new(0, new byte[] { 0 }, PresentationTimestamp: 1)));
    Assert.Throws<NotSupportedException>(() => writer.WritePacket(new(0, new byte[] { 0 }, IsKeyFrame: true)));
  }

  private static byte[] _File(params byte[][] frames) {
    var data = new byte[32 + frames.Sum(f => f.Length)];
    "FX"u8.CopyTo(data);
    BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(2), 4);
    BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(6), 16);
    BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(8), 8);
    data[11] = 0xAB;
    data[31] = 0xFE;
    BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(16), (uint)data.Length);
    var at = 32;
    foreach (var frame in frames) {
      frame.CopyTo(data, at);
      at += frame.Length;
    }

    return data;
  }
}
