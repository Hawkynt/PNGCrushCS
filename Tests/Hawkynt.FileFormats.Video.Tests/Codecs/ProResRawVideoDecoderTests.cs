using System;
using System.Buffers.Binary;
using System.IO;
using FileFormat.Core;
using Hawkynt.FileFormats.Video;

namespace FileFormat.Codecs.Tests;

[TestFixture]
public sealed class ProResRawVideoDecoderTests {

  [TestCase("aprn")]
  [TestCase("aprh")]
  [Category("Unit")]
  public void FlatFrameDecodesToNativeCfa(string tag) {
    var stream = _Stream(tag);
    Assert.That(VideoFormatRegistry.CanDecode(stream), Is.True);
    var decoder = ProResRawVideoDecoder.Create(stream);
    Assert.That(decoder.TryDecode(new(0, _Frame()), out var frame), Is.True);
    Assert.That(frame.Format, Is.EqualTo(PixelFormat.Cfa16));
    Assert.That(frame.CfaInfo, Is.EqualTo(new RawCfaInfo(RawCfaPattern.Rggb, 16)));
    Assert.That(frame.PixelData, Is.EqualTo(new byte[] { 0, 16, 0, 16, 0, 16, 0, 16 }));
    Assert.That(frame.Metadata!.TextEntries, Does.Contain(new TextMetadataEntry("ProRes RAW Black Level", "256")));
    Assert.That(decoder.TryDecode(new(0, ReadOnlyMemory<byte>.Empty), out _), Is.False);
    Assert.That(decoder.TryDecode(new(0, _Frame()), out var second), Is.True);
    Assert.That(second.PixelData, Is.EqualTo(frame.PixelData));
  }

  [Test]
  [Category("Unit")]
  public void TheFourComponentsLandOnTheirOwnBayerSites() {
    var packet = _Frame();
    // Rice order 12: first DC codes 0, 2, 4 and 6 (signed 0, 1, 2, 3).
    packet[91] = 0x10;
    packet[93] = 0x20;
    packet[95] = 0x30;
    // Use a linear curve with slope 1 near the midpoint to expose each DC.
    // The default curve has slope 1/2 there, rounded to the nearest integer.
    var decoder = ProResRawVideoDecoder.Create(_Stream("aprn"));
    Assert.That(decoder.TryDecode(new(0, packet), out var frame), Is.True);
    Assert.That(frame.PixelData, Is.EqualTo(new byte[] { 2, 16, 1, 16, 0, 16, 1, 16 }));
  }

  [Test]
  [Category("Unit")]
  public void TruncatedTileAndUnknownPhaseRefuse() {
    var decoder = ProResRawVideoDecoder.Create(_Stream("aprh"));
    var packet = _Frame();
    Assert.Throws<InvalidDataException>(() => decoder.TryDecode(new(0, packet[..^1]), out _));
    packet[81] = 17;
    Assert.Throws<InvalidDataException>(() => decoder.TryDecode(new(0, packet), out _));
    packet[81] = 16;
    packet[25] = 1;
    Assert.Throws<NotSupportedException>(() => decoder.TryDecode(new(0, packet), out _));
  }

  private static MediaStreamInfo _Stream(string tag) => new() {
    Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters(tag), Width = 2, Height = 2,
  };

  private static byte[] _Frame() {
    var packet = new byte[98];
    BinaryPrimitives.WriteUInt32BigEndian(packet, (uint)packet.Length);
    "prrf"u8.CopyTo(packet.AsSpan(4));
    BinaryPrimitives.WriteUInt16BigEndian(packet.AsSpan(8), 72);
    packet[17] = packet[19] = 2;
    packet[81] = 16;
    packet[82] = 64; // eight-byte tile header
    packet[83] = 1;
    packet[85] = packet[87] = packet[89] = 2;
    packet[90] = packet[92] = packet[94] = packet[96] = 0x80; // DC zero, then zero padding
    return packet;
  }
}
