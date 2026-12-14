using System;
using System.IO;
using FileFormat.Codecs.Mpeg;

namespace FileFormat.Codecs.VideoGram.Tests;

[TestFixture]
public sealed class VideoGramTokenTests {

  [TestCase(0, "0", 1)]
  [TestCase(1, "11", 0)]
  [TestCase(2, "111", 11)]
  [TestCase(3, "101001", 10)]
  [Category("Unit")]
  public void SingleOperationConsumesOnlyItsCodeword(int table, string code, int operation) {
    var writer = new MpegBitWriter();
    writer.WriteCode(code);
    var reader = new MpegBitReader(writer.ToArray());

    var token = VideoGramToken.Read(ref reader, code.Length, table);
    Assert.That(token, Is.EqualTo(new VideoGramToken(operation, null, null, null)));
    Assert.That(reader.BitPosition, Is.EqualTo(code.Length));
  }

  [Test]
  [Category("Unit")]
  public void DifferenceTokenConsumesThreeComponentSymbolsInOrder() {
    // Intra op 9, first component 128, other components 120 and 200.
    const string bits = "10" + "001010" + "100" + "11";
    var writer = new MpegBitWriter();
    writer.WriteCode(bits);
    writer.WriteCode("0");
    var reader = new MpegBitReader(writer.ToArray());

    Assert.That(VideoGramToken.Read(ref reader, bits.Length + 1, 0), Is.EqualTo(new VideoGramToken(9, 128, 120, 200)));
    Assert.That(reader.BitPosition, Is.EqualTo(bits.Length));
    Assert.That(VideoGramToken.Read(ref reader, bits.Length + 1, 0).Operation, Is.EqualTo(1));
  }

  [TestCase(0)]
  [TestCase(1)]
  [TestCase(2)]
  [TestCase(5)]
  [TestCase(8)]
  [TestCase(12)]
  [Category("Unit")]
  public void TruncatedDifferenceTokenDoesNotConsumePaddingOrAdvance(int limit) {
    const string bits = "10" + "001010" + "100" + "11";
    var writer = new MpegBitWriter();
    writer.WriteCode(bits);
    var reader = new MpegBitReader(writer.ToArray());

    try {
      VideoGramToken.Read(ref reader, limit, 0);
      Assert.Fail("A truncated token was accepted.");
    } catch (InvalidDataException) {
      Assert.That(reader.BitPosition, Is.Zero);
    }
  }

  [Test]
  [Category("Unit")]
  public void TruncatedTokenAfterACompleteTokenPreservesItsStartPosition() {
    var writer = new MpegBitWriter();
    writer.WriteCode("0" + "10");
    var reader = new MpegBitReader(writer.ToArray());
    Assert.That(VideoGramToken.Read(ref reader, 3, 0).Operation, Is.EqualTo(1));

    try {
      VideoGramToken.Read(ref reader, 3, 0);
      Assert.Fail("A truncated token was accepted.");
    } catch (InvalidDataException) {
      Assert.That(reader.BitPosition, Is.EqualTo(1));
    }
  }
  [Test]
  [Category("Unit")]
  public void WritingDifferenceTokenEmitsTheDocumentedLogicalCodes() {
    var writer = new MpegBitWriter();
    new VideoGramToken(9, 128, 120, 200).Write(writer, 0);
    new VideoGramToken(1, null, null, null).Write(writer, 0);
    Assert.That(writer.BitCount, Is.EqualTo(14));
    Assert.That(writer.ToArray(), Is.EqualTo(new byte[] { 0x8A, 0x98 }));
  }

  [TestCase(0, 0, null, null, null)]
  [TestCase(0, 1, 128, null, null)]
  [TestCase(0, 9, 128, 120, null)]
  [TestCase(0, 9, 127, 120, 200)]
  [TestCase(0, 9, 128, 120, 136)]
  [Category("Unit")]
  public void InvalidTokensDoNotWriteAnyBits(int table, int operation, int? first, int? second, int? third) {
    var writer = new MpegBitWriter();
    writer.WriteCode("0");
    Assert.Throws<ArgumentException>(() => new VideoGramToken(operation, first, second, third).Write(writer, table));
    Assert.That(writer.BitCount, Is.EqualTo(1));
  }
}
