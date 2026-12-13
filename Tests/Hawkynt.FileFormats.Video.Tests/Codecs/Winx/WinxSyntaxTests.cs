using System;
using System.IO;
using FileFormat.Codecs.Winx;

namespace FileFormat.Codecs.Tests;

/// <summary>Independent literal vectors for the published WINX token grammar, not frame conformance.</summary>
[TestFixture]
public sealed class WinxSyntaxTests {

  [TestCase(0x00, (int)WinxTileMode.Skipped, 1)]
  [TestCase(0x03, (int)WinxTileMode.Scale16, 5)]
  [TestCase(0x07, (int)WinxTileMode.Scale32, 5)]
  [TestCase(0x1F, (int)WinxTileMode.EndOfStream, 5)]
  [Category("Unit")]
  public void TileHeadersUseLowBitsFirst(int wire, int modeValue, int length) {
    var mode = (WinxTileMode)modeValue;
    var reader = new WinxBitReader(new byte[] { (byte)wire }, length);
    Assert.That(reader.ReadTileHeader(), Is.EqualTo(mode));
    Assert.That(reader.BitsConsumed, Is.EqualTo(length));

    var output = new byte[1];
    var writer = new WinxBitWriter(output, length);
    writer.WriteTileHeader(mode);
    Assert.That(writer.BitsWritten, Is.EqualTo(length));
    Assert.That(output[0], Is.EqualTo(wire));
  }

  [TestCase(0, 0x000, 1)]
  [TestCase(1, 0x001, 3)]
  [TestCase(-1, 0x005, 3)]
  [TestCase(2, 0x003, 4)]
  [TestCase(-2, 0x00B, 4)]
  [TestCase(3, 0x007, 5)]
  [TestCase(-3, 0x017, 5)]
  [TestCase(4, 0x00F, 6)]
  [TestCase(-4, 0x02F, 6)]
  [TestCase(5, 0x01F, 7)]
  [TestCase(-5, 0x05F, 7)]
  [TestCase(6, 0x03F, 8)]
  [TestCase(-6, 0x0BF, 8)]
  [TestCase(7, 0x07F, 9)]
  [TestCase(-7, 0x17F, 9)]
  [Category("Unit")]
  public void EveryCodebookSymbolMatchesItsWirePattern(int symbol, int wire, int length) {
    foreach (var mode in new[] { WinxTileMode.Scale16, WinxTileMode.Scale32 }) {
      var scale = mode == WinxTileMode.Scale16 ? 16 : 32;
      byte[] expected = [(byte)wire, (byte)(wire >> 8)];
      var reader = new WinxBitReader(expected, length);
      var token = new WinxDeltaToken(false, symbol * scale);
      Assert.That(reader.ReadDelta(mode), Is.EqualTo(token));
      Assert.That(reader.BitsConsumed, Is.EqualTo(length));

      var output = new byte[2];
      var writer = new WinxBitWriter(output, length);
      writer.WriteDelta(mode, token);
      Assert.That(writer.BitsWritten, Is.EqualTo(length));
      Assert.That(output, Is.EqualTo(expected));
    }
  }

  [TestCase((int)WinxTileMode.Scale16, 0x1B, 0xBB, 16)]
  [TestCase((int)WinxTileMode.Scale32, 0x2D, 0x6D, 17)]
  [Category("Unit")]
  public void RawEscapePreservesBitsAndDoesNotAlignTheNextToken(int modeValue, int raw, int secondByte, int length) {
    var mode = (WinxTileMode)modeValue;
    // Escape, raw field, then -1 (101 in consumption order).
    byte[] expected = [0xFF, (byte)secondByte, (byte)(length == 17 ? 1 : 0)];
    var reader = new WinxBitReader(expected, length);
    var escape = new WinxDeltaToken(true, raw);
    var next = new WinxDeltaToken(false, mode == WinxTileMode.Scale16 ? -16 : -32);
    Assert.That(reader.ReadDelta(mode), Is.EqualTo(escape));
    Assert.That(reader.ReadDelta(mode), Is.EqualTo(next));
    Assert.That(reader.BitsConsumed, Is.EqualTo(length));

    var output = new byte[3];
    var writer = new WinxBitWriter(output, length);
    writer.WriteDelta(mode, escape);
    writer.WriteDelta(mode, next);
    Assert.That(writer.BitsWritten, Is.EqualTo(length));
    Assert.That(output, Is.EqualTo(expected));
  }

  [TestCase((int)WinxTileMode.Scale16, 5)]
  [TestCase((int)WinxTileMode.Scale32, 6)]
  [Category("Unit")]
  public void EveryEscapeFieldPreservesItsBitsAndLeavesPaddingUntouched(int modeValue, int rawBits) {
    var mode = (WinxTileMode)modeValue;
    var limit = 1 << rawBits;
    for (var raw = 0; raw < limit; ++raw) {
      // The leading escape occupies byte zero. Bits outside the raw field must survive.
      byte[] expected = [0xFF, (byte)((0xFF & ~(limit - 1)) | raw)];
      var output = new byte[] { 0x00, 0xFF };
      var writer = new WinxBitWriter(output, 8 + rawBits);
      writer.WriteDelta(mode, new(true, raw));
      Assert.That(output, Is.EqualTo(expected), $"mode {modeValue}, raw field {raw}");
      Assert.That(writer.BitsWritten, Is.EqualTo(8 + rawBits));

      var reader = new WinxBitReader(expected, 8 + rawBits);
      Assert.That(reader.ReadDelta(mode), Is.EqualTo(new WinxDeltaToken(true, raw)));
      Assert.That(reader.BitsConsumed, Is.EqualTo(8 + rawBits));
    }
  }

  [TestCase(-1)]
  [TestCase(9)]
  [TestCase(int.MaxValue)]
  [Category("Unit")]
  public void BitLengthOutsideTheBufferRefuses(int length) {
    Assert.Throws<ArgumentOutOfRangeException>(() => _ReadHeader([0], length));
    Assert.Throws<ArgumentOutOfRangeException>(() => _WriteDelta(new byte[1], length, WinxTileMode.Scale16, new(false, 0)));
  }

  [Test]
  [Category("Unit")]
  public void ConsecutiveTileHeadersAreNotByteAligned() {
    byte[] expected = [0xCE, 0x07];
    var reader = new WinxBitReader(expected, 11);
    Assert.That(reader.ReadTileHeader(), Is.EqualTo(WinxTileMode.Skipped));
    Assert.That(reader.ReadTileHeader(), Is.EqualTo(WinxTileMode.Scale32));
    Assert.That(reader.ReadTileHeader(), Is.EqualTo(WinxTileMode.EndOfStream));
    Assert.That(reader.BitsConsumed, Is.EqualTo(11));

    var output = new byte[2];
    var writer = new WinxBitWriter(output, 11);
    writer.WriteTileHeader(WinxTileMode.Skipped);
    writer.WriteTileHeader(WinxTileMode.Scale32);
    writer.WriteTileHeader(WinxTileMode.EndOfStream);
    Assert.That(output, Is.EqualTo(expected));
  }

  [TestCase(0x01)]
  [TestCase(0x05)]
  [TestCase(0x1D)]
  [Category("Unit")]
  public void UndocumentedTileModesRefuse(int wire)
    => Assert.Throws<NotSupportedException>(() => _ReadHeader([(byte)wire], 5));

  [TestCase(0)]
  [TestCase(1)]
  [TestCase(4)]
  [Category("Unit")]
  public void TruncatedTileHeaderRefuses(int length)
    => Assert.Throws<InvalidDataException>(() => _ReadHeader([0x03], length));

  [TestCase((int)WinxTileMode.Scale16, 0x01, 1)]
  [TestCase((int)WinxTileMode.Scale16, 0x01, 2)]
  [TestCase((int)WinxTileMode.Scale16, 0xFF, 8)]
  [TestCase((int)WinxTileMode.Scale16, 0xFF, 12)]
  [TestCase((int)WinxTileMode.Scale32, 0xFF, 13)]
  [Category("Unit")]
  public void TruncatedDeltaRefuses(int modeValue, int wire, int length)
    => Assert.Throws<InvalidDataException>(() => _ReadDelta([(byte)wire, 0x00], length, (WinxTileMode)modeValue));

  [TestCase((int)WinxTileMode.Scale16, false, 1)]
  [TestCase((int)WinxTileMode.Scale16, false, 128)]
  [TestCase((int)WinxTileMode.Scale32, false, -256)]
  [TestCase((int)WinxTileMode.Scale32, false, int.MinValue)]
  [TestCase((int)WinxTileMode.Scale16, true, 32)]
  [TestCase((int)WinxTileMode.Scale32, true, 64)]
  [TestCase((int)WinxTileMode.Scale32, true, -1)]
  [Category("Unit")]
  public void UnrepresentableTokenRefuses(int modeValue, bool escape, int value)
    => Assert.Throws<ArgumentOutOfRangeException>(() => _WriteDelta(new byte[4], 32, (WinxTileMode)modeValue, new(escape, value)));

  [Test]
  [Category("Unit")]
  public void InsufficientOutputCapacityDoesNotModifyTheDestination() {
    byte[] output = [0xAA, 0x55];
    Assert.Throws<InvalidDataException>(() => _WriteDelta(output, 12, WinxTileMode.Scale16, new(true, 31)));
    Assert.That(output, Is.EqualTo(new byte[] { 0xAA, 0x55 }));
  }

  [TestCase((int)WinxTileMode.Skipped)]
  [TestCase((int)WinxTileMode.EndOfStream)]
  [Category("Unit")]
  public void NonCodedTileModesCannotCarryDeltas(int modeValue) {
    var mode = (WinxTileMode)modeValue;
    Assert.Throws<NotSupportedException>(() => _ReadDelta([0], 1, mode));
    Assert.Throws<NotSupportedException>(() => _WriteDelta(new byte[1], 8, mode, new(false, 0)));
  }

  private static void _ReadHeader(byte[] bytes, int length) {
    var reader = new WinxBitReader(bytes, length);
    reader.ReadTileHeader();
  }

  private static void _ReadDelta(byte[] bytes, int length, WinxTileMode mode) {
    var reader = new WinxBitReader(bytes, length);
    reader.ReadDelta(mode);
  }

  private static void _WriteDelta(byte[] bytes, int length, WinxTileMode mode, WinxDeltaToken token) {
    var writer = new WinxBitWriter(bytes, length);
    writer.WriteDelta(mode, token);
  }
}
