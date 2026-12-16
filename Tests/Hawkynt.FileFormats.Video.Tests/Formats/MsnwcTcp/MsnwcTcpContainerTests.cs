using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using FileFormat.Core;
using FileFormat.MsnwcTcp;

namespace Hawkynt.FileFormats.Video.Tests.Formats.MsnwcTcp;

[TestFixture]
public sealed class MsnwcTcpContainerTests {

  [TestCase(160, 120)]
  [TestCase(320, 240)]
  [Category("Unit")]
  public void GivenCapture_WhenDemuxed_ThenOpaquePacketsAndTimingArePreserved(int width, int height) {
    byte[] first = [1, 2, 3];
    byte[] second = [4, 5];
    byte[] data = [.. "connected\r\n\r\n"u8, .. _Frame(width, height, 0x8001, 17, first), .. _Frame(width, height, 2, uint.MaxValue, second)];
    var capture = MsnwcTcpContainer.FromBytes(data);
    var stream = MsnwcTcpContainer.Streams(capture).Single();
    var packets = MsnwcTcpContainer.ReadPackets(capture).ToArray();
    Assert.Multiple(() => {
      Assert.That(VideoFormatRegistry.Detect(data), Is.EqualTo(VideoFormat.MsnwcTcp));
      Assert.That(stream.Kind, Is.EqualTo(MediaStreamKind.Video));
      Assert.That(stream.Codec, Is.EqualTo(CodecTag.FromCharacters("ML20")));
      Assert.That(stream.Width, Is.EqualTo(width));
      Assert.That(stream.Height, Is.EqualTo(height));
      Assert.That(stream.TimeBase, Is.EqualTo(new Rational(1, 1000)));
      Assert.That(stream.FrameRate, Is.EqualTo(Rational.Unknown));
      Assert.That(packets.Select(p => p.Data.ToArray()), Is.EqualTo(new[] { first, second }));
      Assert.That(packets.Select(p => p.PresentationTimestamp), Is.EqualTo(new long?[] { 17, uint.MaxValue }));
      Assert.That(packets.Select(p => p.DecodeTimestamp), Is.EqualTo(new long?[] { 17, uint.MaxValue }));
      Assert.That(packets.Select(p => p.IsKeyFrame), Is.EqualTo(new[] { true, false }));
      Assert.That(MsnwcTcpContainer.ReadPackets(capture, 1), Is.Empty);
      Assert.That(MsnwcTcpContainer.ReadPackets(capture, 0).Count(), Is.EqualTo(2));
      Assert.That(VideoFormatRegistry.GetEntry(VideoFormat.MsnwcTcp)!.Mux, Is.Null);
      Assert.That(VideoFormatRegistry.WritableFormats.Select(e => e.Format), Does.Not.Contain(VideoFormat.MsnwcTcp));
      var refusal = Assert.Throws<NotSupportedException>(() => VideoFormatRegistry.Mux(VideoFormat.MsnwcTcp, [stream], packets));
      Assert.That(refusal!.Message, Does.Contain(nameof(VideoFormat.MsnwcTcp)));
    });
  }

  [Test]
  [Category("Unit")]
  public void GivenZeroedHeaderAndOversizedLength_WhenWalking_ThenNextCompleteFrameIsRecovered() {
    var oversized = _Frame(160, 120, 0, 20, [4]);
    BinaryPrimitives.WriteUInt32LittleEndian(oversized.AsSpan(8), uint.MaxValue);
    var tail = _Frame(160, 120, 1, 40, [9, 10]);
    byte[] data = [.. _Frame(160, 120, 1, 0, [1]), .. new byte[4096], .. oversized,
      .. tail, .. _Frame(160, 120, 0, 50, [11, 12])[..^1]];
    var packets = MsnwcTcpContainer.ReadPackets(MsnwcTcpContainer.FromBytes(data)).ToArray();
    Assert.That(packets.Select(p => p.PresentationTimestamp), Is.EqualTo(new long?[] { 0, 40 }));
    Assert.That(packets[1].Data.ToArray(), Is.EqualTo(new byte[] { 9, 10 }));
  }

  [Test]
  [Category("Unit")]
  public void GivenValidPayloadContainingHeader_WhenWalking_ThenPayloadIsNotSplit() {
    var embedded = _Frame(320, 240, 1, 100, [7]);
    var capture = MsnwcTcpContainer.FromSpan(_Frame(160, 120, 0, 1, embedded));
    Assert.That(MsnwcTcpContainer.ReadPackets(capture).Single().Data.ToArray(), Is.EqualTo(embedded));
  }

  [Test]
  [Category("Unit")]
  public void GivenInvalidOrPartialCapture_WhenProbedOrOpened_ThenNoFalsePacketIsReturned() {
    var invalid = _Frame(160, 120, 0, 0, [1]);
    invalid[12] = (byte)'X';
    Assert.Multiple(() => {
      Assert.That(MsnwcTcpContainer.MatchesSignature(new byte[100]), Is.Not.True);
      Assert.That(MsnwcTcpContainer.MatchesSignature(invalid), Is.Not.True);
      Assert.That(MsnwcTcpContainer.MatchesSignature(_Frame(160, 240, 0, 0, [1])), Is.Not.True);
      Assert.That(MsnwcTcpContainer.MatchesSignature(_Frame(160, 120, 0, 0, [])), Is.Not.True);
      Assert.Throws<InvalidDataException>(() => MsnwcTcpContainer.FromBytes(invalid));
      Assert.Throws<InvalidDataException>(() => MsnwcTcpContainer.FromBytes(_Frame(160, 120, 0, 0, [1])[..^1]));
      Assert.That(MsnwcTcpContainer.MatchesSignature(_Frame(160, 120, 0, 0, [1])[..24]), Is.True);
    });
  }

  private static byte[] _Frame(int width, int height, ushort flags, uint timestamp, byte[] payload) {
    var data = new byte[24 + payload.Length];
    BinaryPrimitives.WriteUInt16LittleEndian(data, 24);
    BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(2), (ushort)width);
    BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(4), (ushort)height);
    BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(6), flags);
    BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(8), (uint)payload.Length);
    "ML20"u8.CopyTo(data.AsSpan(12));
    BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(16), 0xDEADBEEF);
    BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(20), timestamp);
    payload.CopyTo(data, 24);
    return data;
  }
}
