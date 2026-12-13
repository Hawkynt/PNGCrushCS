using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FileFormat.Codecs;
using FileFormat.Core;

namespace Hawkynt.FileFormats.Video.Tests.Codecs;

[TestFixture]
public sealed class LeadVideoDecoderTests {

  [TestCase("LEAD", true)]
  [TestCase("lead", true)]
  [TestCase("MJPG", false)]
  [Category("Unit")]
  public void AcceptsOnlyLead(string tag, bool expected)
    => Assert.That(LeadVideoDecoder.Accepts(_Stream(tag)), Is.EqualTo(expected));

  [TestCase(0x0000, 8, 2, false)]
  [TestCase(0x0006, 4, 2, false)]
  [TestCase(0x8000, 4, 2, false)]
  [TestCase(0x1000, 4, 4, false)]
  [TestCase(0x1006, 4, 4, false)]
  [TestCase(0x2000, 16, 1, true)]
  [TestCase(0x2006, 16, 1, true)]
  [Category("Unit")]
  public void NeutralBlocksDecodeInEveryKnownMode(int mode, int groups, int lumaBlocks, bool fullChroma) {
    var decoder = LeadVideoDecoder.Create(_Stream());
    var bits = string.Concat(Enumerable.Repeat(string.Concat(Enumerable.Repeat("001010", lumaBlocks)) + "00000000", groups));
    Assert.That(decoder.TryDecode(new(0, _Packet(mode, bits)), out var frame), Is.True);
    Assert.Multiple(() => {
      Assert.That(frame.Width, Is.EqualTo(32));
      Assert.That(frame.Height, Is.EqualTo(32));
      Assert.That(frame.Format, Is.EqualTo(fullChroma ? PixelFormat.Yuv444P8 : PixelFormat.Yuv420P8));
      Assert.That(frame.PixelData, Has.Length.EqualTo(fullChroma ? 3072 : 1536));
      Assert.That(frame.PixelData, Is.All.EqualTo((byte)128));
    });
  }

  [Test]
  [Category("Unit")]
  public void TruncatedAndUnknownPacketsAreRefused() {
    var decoder = LeadVideoDecoder.Create(_Stream());
    Assert.Throws<InvalidDataException>(() => decoder.TryDecode(new(0, new byte[7]), out _));
    Assert.Throws<NotSupportedException>(() => decoder.TryDecode(new(0, _Packet(0x1234, "")), out _));
    Assert.Throws<InvalidDataException>(() => decoder.TryDecode(new(0, _Packet(0x1000, "001010")), out _));
    Assert.That(decoder.TryDecode(new(0, Array.Empty<byte>()), out _), Is.False);
  }

  [Test]
  [Category("Unit")]
  public void ZeroDimensionsAreRefused()
    => Assert.Throws<InvalidDataException>(() => LeadVideoDecoder.Create(_Stream(width: 0)));

  private static MediaStreamInfo _Stream(string tag = "LEAD", int width = 32) => new() {
    Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters(tag), Width = width, Height = 32,
  };

  private static byte[] _Packet(int mode, string bits) {
    var header = new byte[8];
    BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(4), (ushort)mode);
    BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(6), 50);
    var result = new List<byte>(header);
    for (var i = 0; i < bits.Length; i += 8) {
      var value = Convert.ToByte(bits.Substring(i, Math.Min(8, bits.Length - i)).PadRight(8, '0'), 2);
      result.Add((byte)(value ^ 0x80));
      if (value == 255)
        result.Add(0x80);
    }
    return result.ToArray();
  }
}
