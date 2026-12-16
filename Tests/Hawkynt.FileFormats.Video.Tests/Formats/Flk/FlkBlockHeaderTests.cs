using System;
using System.Buffers.Binary;
using System.IO;
using FileFormat.Flk;

namespace Hawkynt.FileFormats.Video.Tests.Formats.Flk;

[TestFixture]
public sealed class FlkBlockHeaderTests {

  [Test]
  [Category("Unit")]
  public void GivenTwoFrameRecords_WhenParsed_ThenFieldsAndPaletteArePreserved() {
    var data = _Envelope();
    _Write(data, 4, 1234);
    _Write(data, 32, uint.MaxValue);
    _Write(data, 52 + 8, 201);
    _Write(data, 52 + 12, 12);
    _Write(data, 52 + 24, 301);
    _Write(data, 52 + 28, 17);
    _Write(data, 52 + 32, 401);
    _Write(data, 52 + 36, 23);
    _Write(data, 116 + 24, 502);
    data[180] = 0x1F;
    data[181] = 0x7C;

    var header = FlkBlockHeader.Parse(data);
    Assert.Multiple(() => {
      Assert.That(header.FrameCount, Is.EqualTo(2));
      Assert.That(header.Width, Is.EqualTo(16));
      Assert.That(header.Height, Is.EqualTo(8));
      Assert.That(header.VideoSize, Is.EqualTo(1234u));
      Assert.That(header.SuggestedBufferSize, Is.EqualTo(uint.MaxValue));
      Assert.That(header.EnvelopeSize, Is.EqualTo(692));
      Assert.That(header.GetFrame(0).OpcodeOffset, Is.EqualTo(201u));
      Assert.That(header.GetFrame(0).OpcodeSize, Is.EqualTo(12u));
      Assert.That(header.GetFrame(0).PixelOffset, Is.EqualTo(301u));
      Assert.That(header.GetFrame(0).PixelSize, Is.EqualTo(17u));
      Assert.That(header.GetFrame(0).AudioOffset, Is.EqualTo(401u));
      Assert.That(header.GetFrame(0).AudioSize, Is.EqualTo(23u));
      Assert.That(header.GetFrame(1).PixelOffset, Is.EqualTo(502u));
      Assert.That(header.Palette.Span[..2].ToArray(), Is.EqualTo(new byte[] { 0x1F, 0x7C }));
    });
    Assert.Throws<ArgumentOutOfRangeException>(() => header.GetFrame(-1));
    Assert.Throws<ArgumentOutOfRangeException>(() => header.GetFrame(2));
  }

  [TestCase(0)]
  [TestCase(19)]
  [TestCase(51)]
  [TestCase(179)]
  [TestCase(691)]
  [Category("Unit")]
  public void GivenTruncatedEnvelope_WhenParsed_ThenInvalidDataIsReported(int length) {
    var data = _Envelope()[..length];
    Assert.Throws<InvalidDataException>(() => FlkBlockHeader.Parse(data));
  }

  [TestCase(0, 0u)]
  [TestCase(0, uint.MaxValue)]
  [TestCase(8, 0u)]
  [TestCase(12, uint.MaxValue)]
  [TestCase(16, 64u)]
  [TestCase(16, uint.MaxValue)]
  [Category("Unit")]
  public void GivenInconsistentHeader_WhenProbed_ThenItIsRejected(int offset, uint value) {
    var data = _Envelope();
    _Write(data, offset, value);
    Assert.That(FlkBlockHeader.MatchesStructure(data), Is.False);
    Assert.Throws<InvalidDataException>(() => FlkBlockHeader.Parse(data));
  }

  [Test]
  [Category("Unit")]
  public void GivenValidHeader_WhenProbed_ThenFlippedFirstByteAndShortInputsFail() {
    var data = _Envelope();
    Assert.That(FlkBlockHeader.MatchesStructure(data), Is.True);
    Assert.That(FlkBlockHeader.MatchesStructure(data.AsSpan(0, 19)), Is.False);
    data[0] ^= 0x80;
    Assert.That(FlkBlockHeader.MatchesStructure(data), Is.False);
  }

  [Test]
  [Category("Unit")]
  public void ExplicitParsingDoesNotApplySignatureHeuristics() {
    var data = new byte[52 + 1001 * 64 + 512];
    _Write(data, 0, 1001);
    _Write(data, 8, 1024);
    _Write(data, 12, 2048);
    _Write(data, 16, 1001 * 64);
    Assert.That(FlkBlockHeader.MatchesStructure(data), Is.False);
    var block = FlkBlockHeader.Parse(data);
    Assert.Multiple(() => {
      Assert.That(block.FrameCount, Is.EqualTo(1001));
      Assert.That(block.Width, Is.EqualTo(1024));
      Assert.That(block.Height, Is.EqualTo(2048));
      Assert.That(block.EnvelopeSize, Is.EqualTo(data.Length));
      Assert.That(block.GetFrame(1000).Raw.Length, Is.EqualTo(64));
    });
  }

  [TestCase(33554431u, 2147483584u)]
  [TestCase(67108865u, 64u)]
  [Category("Unit")]
  public void HugeOrWrappedTableLengthIsRejected(uint count, uint tableSize) {
    var data = _Envelope();
    _Write(data, 0, count);
    _Write(data, 16, tableSize);
    Assert.Throws<InvalidDataException>(() => FlkBlockHeader.Parse(data));
  }

  private static byte[] _Envelope() {
    var data = new byte[52 + 2 * 64 + 512];
    _Write(data, 0, 2);
    _Write(data, 8, 16);
    _Write(data, 12, 8);
    _Write(data, 16, 128);
    return data;
  }

  private static void _Write(byte[] data, int offset, uint value)
    => BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(offset), value);
}
