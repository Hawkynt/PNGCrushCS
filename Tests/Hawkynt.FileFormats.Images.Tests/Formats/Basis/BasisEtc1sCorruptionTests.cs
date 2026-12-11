using System;
using System.Collections.Generic;
using System.IO;
using NUnit.Framework;

namespace FileFormat.Basis.Tests;

[TestFixture]
public sealed class BasisEtc1sCorruptionTests {

  private static Etc1sBasisTestFile _Rgb => Etc1sBasisTestFile.Load("etc1s_rgb.basis");

  private static BasisEtc1sCodec _Decode(Etc1sBasisTestFile f, byte[]? endpoints = null, int? endpointCount = null, byte[]? selectors = null, int? selectorCount = null, byte[]? tables = null)
    => BasisEtc1sCodec.Decode(endpoints ?? f.EndpointCodebook, endpointCount ?? f.EndpointCount, selectors ?? f.SelectorCodebook, selectorCount ?? f.SelectorCount, tables ?? f.Tables);

  private static void _DecodeSlices(BasisEtc1sCodec codec, Etc1sBasisTestFile f, Func<int, byte[]>? sliceData = null) {
    var state = f.IsVideo ? new BasisEtc1sFrameState() : null;
    for (var i = 0; i < f.Slices.Count; ++i) {
      var s = f.Slices[i];
      codec.DecodeSlice(sliceData?.Invoke(i) ?? s.Data, s.BlocksX, s.BlocksY, new byte[s.BlocksX * s.BlocksY * 64], s.IsAlpha, state);
    }
  }

  [Test]
  [Category("Unit")]
  [TestCase("etc1s_rgb.basis")]
  [TestCase("etc1s_alpha.basis")]
  [TestCase("etc1s_video.basis")]
  public void TruncatedSlice_EveryPrefix_Throws(string fixture) {
    var f = Etc1sBasisTestFile.Load(fixture);
    var codec = _Decode(f);
    for (var target = 0; target < f.Slices.Count; ++target)
      for (var length = 0; length < f.Slices[target].Data.Length; ++length) {
        var t = target;
        var l = length;
        Assert.Throws<InvalidDataException>(() => _DecodeSlices(codec, f, i => i == t ? f.Slices[i].Data[..l] : f.Slices[i].Data), $"slice {target} length {length}");
      }
  }

  [Test]
  [Category("Unit")]
  public void TruncatedCodebooksAndTables_EveryPrefix_Throws() {
    var f = _Rgb;
    for (var l = 0; l < f.EndpointCodebook.Length; ++l)
      Assert.Throws<InvalidDataException>(() => _Decode(f, endpoints: f.EndpointCodebook[..l]), $"endpoints {l}");
    for (var l = 0; l < f.SelectorCodebook.Length; ++l)
      Assert.Throws<InvalidDataException>(() => _Decode(f, selectors: f.SelectorCodebook[..l]), $"selectors {l}");
    for (var l = 0; l < f.Tables.Length; ++l)
      Assert.Throws<InvalidDataException>(() => _Decode(f, tables: f.Tables[..l]), $"tables {l}");
  }

  [Test]
  [Category("Unit")]
  public void CodebookCountLargerThanStored_Throws() {
    var f = _Rgb;
    Assert.Throws<InvalidDataException>(() => _Decode(f, endpointCount: f.EndpointCount + 50));
    Assert.Throws<InvalidDataException>(() => _Decode(f, selectorCount: f.SelectorCount + 50));
  }

  [Test]
  [Category("Unit")]
  public void SliceIndexOutsideCodebook_Throws() {
    // Declaring fewer entries than were stored decodes a prefix of each codebook; the slice then points past it.
    var f = _Rgb;
    var fewerEndpoints = _Decode(f, endpointCount: 2);
    Assert.Throws<InvalidDataException>(() => _DecodeSlices(fewerEndpoints, f));
    var fewerSelectors = _Decode(f, selectorCount: 2);
    Assert.Throws<InvalidDataException>(() => _DecodeSlices(fewerSelectors, f));
  }

  [Test]
  [Category("Unit")]
  public void CountsOutOfRange_Throw() {
    var f = _Rgb;
    Assert.Throws<InvalidDataException>(() => _Decode(f, endpointCount: 0));
    Assert.Throws<InvalidDataException>(() => _Decode(f, selectorCount: 0));
    Assert.Throws<InvalidDataException>(() => _Decode(f, endpointCount: 70000));
  }

  [Test]
  [Category("Unit")]
  public void GlobalOrHybridSelectorCodebook_IsRefused() {
    var f = _Rgb;
    var global = (byte[])f.SelectorCodebook.Clone();
    global[0] |= 1;
    Assert.That(Assert.Throws<InvalidDataException>(() => _Decode(f, selectors: global))!.Message, Does.Contain("global"));

    var hybrid = (byte[])f.SelectorCodebook.Clone();
    hybrid[0] = (byte)((hybrid[0] & ~1) | 2);
    Assert.That(Assert.Throws<InvalidDataException>(() => _Decode(f, selectors: hybrid))!.Message, Does.Contain("hybrid"));
  }

  [Test]
  [Category("Unit")]
  public void BadHuffmanTable_Throws() {
    // A table claiming 21+ code-length codes (5-bit field after the 14-bit count) is invalid.
    var writer = new BasisEtc1sBitWriter();
    writer.PutBits(5, 14);
    writer.PutBits(31, 5);
    var bytes = writer.Finish();
    Assert.Throws<InvalidDataException>(() => new BasisEtc1sBitReader(bytes).ReadHuffmanTable());

    // Code-length code sizes that over-subscribe the code space: three symbols of one bit.
    writer = new BasisEtc1sBitWriter();
    writer.PutBits(5, 14);
    writer.PutBits(7, 5);
    for (var i = 0; i < 7; ++i)
      writer.PutBits(i < 4 ? 0u : 1u, 3);
    bytes = writer.Finish();
    Assert.Throws<InvalidDataException>(() => new BasisEtc1sBitReader(bytes).ReadHuffmanTable());

    // Empty tables are refused where a model is required.
    var emptyTables = new BasisEtc1sBitWriter();
    emptyTables.PutBits(0, 14);
    Assert.Throws<InvalidDataException>(() => _Decode(_Rgb, tables: emptyTables.Finish()));
  }

  [Test]
  [Category("Unit")]
  [TestCase("etc1s_rgb.basis")]
  [TestCase("etc1s_video.basis")]
  [TestCase("etc1s_mip.basis")]
  public void RandomByteCorruption_OnlyEverThrowsInvalidData(string fixture) {
    var f = Etc1sBasisTestFile.Load(fixture);
    var random = new Random(4711);
    for (var iteration = 0; iteration < 300; ++iteration) {
      var endpoints = (byte[])f.EndpointCodebook.Clone();
      var selectors = (byte[])f.SelectorCodebook.Clone();
      var tables = (byte[])f.Tables.Clone();
      var slices = f.Slices.ConvertAll(s => (byte[])s.Data.Clone());

      var all = new List<byte[]> { endpoints, selectors, tables };
      all.AddRange(slices);
      var victim = all[random.Next(all.Count)];
      if (victim.Length == 0)
        continue;
      victim[random.Next(victim.Length)] ^= (byte)(1 << random.Next(8));

      try {
        var codec = BasisEtc1sCodec.Decode(endpoints, f.EndpointCount, selectors, f.SelectorCount, tables);
        _DecodeSlices(codec, f, i => slices[i]);
      } catch (InvalidDataException) {
        // expected for most corruptions
      }
    }
  }
}
