using System;
using System.IO;
using System.Linq;
using System.Text;

namespace FileFormat.Codecs.Tests;

/// <summary>Exercises the documented B256 lookup, not the unpublished P256 frame syntax.</summary>
[TestFixture]
[Category("Unit")]
public sealed class B256SymbolCodecTests {

  // The explicitly printed entries from CRI's 2007 article, not the real P256 dictionary.
  private static byte[]?[] _ExampleTable() {
    var table = new byte[]?[256];
    table[200] = "mrrm"u8.ToArray();
    table[201] = "mrrr"u8.ToArray();
    table[202] = "mrrb"u8.ToArray();
    table[203] = "bmrm"u8.ToArray();
    table[204] = "bmrr"u8.ToArray();
    table[205] = "bmrb"u8.ToArray();
    table[206] = "bbmr"u8.ToArray();
    table[207] = "bbmb"u8.ToArray();
    table[253] = "b"u8.ToArray();
    table[254] = "m"u8.ToArray();
    table[255] = "r"u8.ToArray();
    return table;
  }

  [Test]
  public void GivenPublishedExample_WhenDecoding_ThenSymbolsAppearInOrder() {
    var destination = new byte[12];
    var written = B256SymbolCodec.Decode([253, 200, 201, 255], _ExampleTable(), destination);
    Assert.Multiple(() => {
      Assert.That(written, Is.EqualTo(10));
      Assert.That(destination[..written], Is.EqualTo("bmrrmmrrrr"u8.ToArray()));
      Assert.That(destination[written..], Is.EqualTo(new byte[2]));
    });
  }

  [Test]
  public void GivenPublishedExample_WhenEncoding_ThenFewestBytesRepresentAllSymbols() {
    var table = _ExampleTable();
    // Two encodings of length two exist: 204,254 and 253,200. Use the documented tie-break.
    Assert.That(B256SymbolCodec.Encode("bmrrm"u8, table), Is.EqualTo(new byte[] { 204, 254 }));
    table[204] = null;
    Assert.That(B256SymbolCodec.Encode("bmrrm"u8, table), Is.EqualTo(new byte[] { 253, 200 }));
  }

  [Test]
  public void GivenOverlappingPhrases_WhenLongestPrefixCannotFinish_ThenEncodeCompleteSequence() {
    var table = new byte[]?[256];
    table[0] = "ab"u8.ToArray();
    table[1] = "a"u8.ToArray();
    table[2] = "bc"u8.ToArray();
    Assert.That(B256SymbolCodec.Encode("abc"u8, table), Is.EqualTo(new byte[] { 1, 2 }));
  }

  [Test]
  public void GivenEqualCostPaths_WhenEncoding_ThenLowestCodeWins() {
    var table = new byte[]?[256];
    table[1] = "ab"u8.ToArray();
    table[2] = "a"u8.ToArray();
    table[3] = "bc"u8.ToArray();
    table[4] = "c"u8.ToArray();
    Assert.That(B256SymbolCodec.Encode("abc"u8, table), Is.EqualTo(new byte[] { 1, 4 }));
  }

  [Test]
  public void GivenEmptyInput_WhenCoding_ThenNothingIsWritten() {
    var table = _ExampleTable();
    var destination = new byte[] { 42 };
    Assert.Multiple(() => {
      Assert.That(B256SymbolCodec.Decode([], table, destination), Is.Zero);
      Assert.That(destination, Is.EqualTo(new byte[] { 42 }));
      Assert.That(B256SymbolCodec.Encode([], table), Is.Empty);
    });
  }

  [TestCase(199, 10)]
  [TestCase(198, 10)]
  [TestCase(200, 4)]
  public void GivenInvalidExpansion_WhenDecoding_ThenDestinationIsUnchanged(int code, int capacity) {
    var table = _ExampleTable();
    table[198] = [];
    var destination = Enumerable.Repeat((byte)42, capacity).ToArray();
    Assert.Throws<InvalidDataException>(() => B256SymbolCodec.Decode([253, (byte)code], table, destination));
    Assert.That(destination, Is.All.EqualTo((byte)42));
  }

  [Test]
  public void GivenUnrepresentableSymbols_WhenEncoding_ThenReject() {
    Assert.Throws<InvalidDataException>(() => B256SymbolCodec.Encode("bx"u8, _ExampleTable()));
  }

  [TestCase(255)]
  [TestCase(257)]
  public void GivenWrongTableSize_WhenCoding_ThenReject(int count) {
    var table = new byte[]?[count];
    Assert.Multiple(() => {
      Assert.Throws<ArgumentException>(() => B256SymbolCodec.Decode([], table, []));
      Assert.Throws<ArgumentException>(() => B256SymbolCodec.Encode([], table));
    });
  }

  [Test]
  public void GivenMutatedCodes_WhenDecoding_ThenExpansionIsExactOrRejectedAtomically() {
    var table = _ExampleTable();
    var original = new byte[] { 253, 200, 201, 255 };
    var random = new Random(1220);
    for (var iteration = 0; iteration < 1000; ++iteration) {
      var codes = (byte[])original.Clone();
      var index = random.Next(codes.Length);
      codes[index] ^= (byte)random.Next(1, 256);
      var destination = Enumerable.Repeat((byte)42, 10).ToArray();
      var entries = codes.Select(code => table[code]).ToArray();
      var length = entries.Sum(entry => entry?.Length ?? 0);
      if (entries.Any(entry => entry is not { Length: > 0 }) || length > destination.Length) {
        Assert.Throws<InvalidDataException>(() => B256SymbolCodec.Decode(codes, table, destination));
        Assert.That(destination, Is.All.EqualTo((byte)42));
      } else {
        var expected = entries.SelectMany(entry => entry!).ToArray();
        var written = B256SymbolCodec.Decode(codes, table, destination);
        Assert.That(written, Is.EqualTo(expected.Length));
        Assert.That(destination[..written], Is.EqualTo(expected));
        Assert.That(destination[written..], Is.All.EqualTo((byte)42));
      }
    }
  }

  [Test]
  public void GivenRepresentableSymbols_WhenRoundTripping_ThenEverySymbolSurvives() {
    var table = _ExampleTable();
    var symbols = Encoding.ASCII.GetBytes("bbmrmmrrrbmrrb");
    var encoded = B256SymbolCodec.Encode(symbols, table);
    var decoded = new byte[symbols.Length];
    Assert.That(B256SymbolCodec.Decode(encoded, table, decoded), Is.EqualTo(symbols.Length));
    Assert.That(decoded, Is.EqualTo(symbols));
  }
}
