using System;
using System.Linq;
using FileFormat.Codecs.Mpeg;

namespace FileFormat.Codecs.VideoGram.Tests;

[TestFixture]
public sealed class VideoGramCodebookTests {

  private static MpegVlcTable _Table(int index) => index switch {
    0 => VideoGramCodebooks.Intra,
    1 => VideoGramCodebooks.Inter,
    2 => VideoGramCodebooks.IntraWithRuns,
    3 => VideoGramCodebooks.InterWithRuns,
    4 => VideoGramCodebooks.FirstComponent,
    5 => VideoGramCodebooks.OtherComponents,
    _ => throw new ArgumentOutOfRangeException(nameof(index)),
  };

  [TestCase(0, 4)]
  [TestCase(1, 10)]
  [TestCase(2, 5)]
  [TestCase(3, 12)]
  [TestCase(4, 31)]
  [TestCase(5, 15)]
  [Category("Unit")]
  public void ReversedCodewordsCoverTheWholePrefixSpace(int index, int count) {
    var table = _Table(index);
    Assert.That(table.Entries, Has.Count.EqualTo(count));
    Assert.That(table.Entries.Select(e => e.Value), Is.Unique);
    Assert.That(table.Entries.Sum(e => 1 << (table.MaxLength - e.Code.Length)), Is.EqualTo(1 << table.MaxLength));
    foreach (var (code, _) in table.Entries)
      Assert.That(table.Entries.Count(e => e.Code.StartsWith(code, StringComparison.Ordinal)), Is.EqualTo(1));
  }

  [TestCase(0, "0", 1)]
  [TestCase(0, "110", 2)]
  [TestCase(0, "10", 9)]
  [TestCase(1, "10011", 3)]
  [TestCase(2, "111", 11)]
  [TestCase(3, "101001", 10)]
  [TestCase(4, "001010", 128)]
  [TestCase(4, "00101110100", 248)]
  [TestCase(5, "0", 128)]
  [TestCase(5, "101010101111", 248)]
  [Category("Unit")]
  public void PublishedCodewordDecodesToItsSymbol(int index, string logicalBits, int symbol) {
    // MPEG packing is only a way to exercise the normalized logical words, not the VGPixel wire order.
    var writer = new MpegBitWriter();
    writer.WriteCode(logicalBits);
    var reader = new MpegBitReader(writer.ToArray());
    Assert.That(_Table(index).Read(ref reader), Is.EqualTo(symbol));
    Assert.That(reader.BitPosition, Is.EqualTo(logicalBits.Length));
  }

  [TestCase(0)]
  [TestCase(1)]
  [TestCase(2)]
  [TestCase(3)]
  [TestCase(4)]
  [TestCase(5)]
  [Category("Unit")]
  public void AllLogicalSymbolsRoundTripAcrossByteBoundaries(int index) {
    var table = _Table(index);
    var writer = new MpegBitWriter();
    foreach (var (_, value) in table.Entries)
      table.Write(writer, value);

    var bitCount = writer.BitCount;
    var reader = new MpegBitReader(writer.ToArray());
    foreach (var (_, value) in table.Entries)
      Assert.That(table.Read(ref reader), Is.EqualTo(value));

    Assert.That(reader.BitPosition, Is.EqualTo(bitCount));
    Assert.That(table.TryWrite(new MpegBitWriter(), -1), Is.False);
  }
}
