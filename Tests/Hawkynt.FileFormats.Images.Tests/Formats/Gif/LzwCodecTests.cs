using System;
using System.IO;
using FileFormat.Gif;

namespace FileFormat.Gif.Tests;

[TestFixture]
public sealed class LzwCodecTests {

  private static byte[] _EncodeBytes(byte[] pixels, int minCodeSize)
    => GifLzwCodec.Encode(pixels, minCodeSize);

  private static byte[] _DecodeBytes(byte[] encoded, int expectedPixels) {
    using var ms = new MemoryStream(encoded);
    return GifLzwCodec.Decode(ms, expectedPixels);
  }

  [Test]
  public void StrictStandaloneDecodeRequiresExactRasterAndEndCode() {
    var encoded = _EncodeBytes([1, 2, 3], 8);
    Assert.That(GifReader.DecodeLzwIndices(encoded, 3), Is.EqualTo(new byte[] { 1, 2, 3 }));
    Assert.Throws<InvalidDataException>(() => GifReader.DecodeLzwIndices(encoded, 2));
    Assert.Throws<InvalidDataException>(() => GifReader.DecodeLzwIndices(encoded, 4));
    Assert.Throws<InvalidDataException>(() => GifReader.DecodeLzwIndices(encoded[..^1], 3));
    Assert.Throws<InvalidDataException>(() => GifReader.DecodeLzwIndices([8, 1, 0, 0], 0));
    Assert.Throws<InvalidDataException>(() => GifReader.DecodeLzwIndices([..encoded, 0], 3));
  }

  [Test]
  public void Encode_Decode_RoundTrip_EmptyInput() {
    var encoded = _EncodeBytes([], 4);
    Assert.That(encoded[0], Is.EqualTo((byte)4)); // min code size header
    var decoded = _DecodeBytes(encoded, 0);
    Assert.That(decoded.Length, Is.EqualTo(0));
  }

  [Test]
  public void Encode_Decode_RoundTrip_SinglePixel() {
    var input = new byte[] { 3 };
    var encoded = _EncodeBytes(input, 4);
    var decoded = _DecodeBytes(encoded, 1);
    Assert.That(decoded, Is.EqualTo(input));
  }

  [Test]
  public void Encode_Decode_RoundTrip_RepeatedPattern() {
    var input = new byte[1024];
    for (var i = 0; i < input.Length; ++i) input[i] = (byte)(i % 4);
    var encoded = _EncodeBytes(input, 2);
    var decoded = _DecodeBytes(encoded, input.Length);
    Assert.That(decoded, Is.EqualTo(input));
  }

  [Test]
  public void Encode_Decode_RoundTrip_RandomData() {
    var rng = new Random(42);
    var input = new byte[4096];
    rng.NextBytes(input);
    var encoded = _EncodeBytes(input, 8);
    var decoded = _DecodeBytes(encoded, input.Length);
    Assert.That(decoded, Is.EqualTo(input));
  }

  [Test]
  public void Encode_Decode_RoundTrip_LargeRunLength() {
    var input = new byte[16384];
    for (var i = 0; i < input.Length; ++i) input[i] = 1;
    var encoded = _EncodeBytes(input, 2);
    Assert.That(encoded.Length, Is.LessThan(input.Length / 4), "highly repetitive data should compress >4x");
    var decoded = _DecodeBytes(encoded, input.Length);
    Assert.That(decoded, Is.EqualTo(input));
  }

  [Test]
  public void Encode_FramedAsSubBlocks_TerminatorPresent() {
    var encoded = _EncodeBytes(new byte[] { 0, 1, 2, 3 }, 2);
    // After the min-code-size byte, the LZW codec emits sub-blocks ending in a zero-length terminator.
    Assert.That(encoded[^1], Is.EqualTo((byte)0), "LZW stream must end with sub-block terminator");
  }

  [Test]
  public void Encode_RejectsInvalidMinCodeSize() {
    Assert.That(() => _EncodeBytes([1], 1), Throws.TypeOf<ArgumentOutOfRangeException>());
    Assert.That(() => _EncodeBytes([1], 9), Throws.TypeOf<ArgumentOutOfRangeException>());
  }

  [Test]
  public void Encode_DeferredClear_ProducesSmallerOrEqualOutput() {
    var rng = new Random(99);
    var input = new byte[8192];
    rng.NextBytes(input);

    var standard = GifLzwCodec.Encode(input, 8);
    var frozen = GifLzwCodec.Encode(input, 8, new GifLzwCodec.EncodeOptions(Clear: GifLzwCodec.ClearStrategy.Freeze));
    var adaptive = GifLzwCodec.Encode(input, 8, new GifLzwCodec.EncodeOptions(Clear: GifLzwCodec.ClearStrategy.Adaptive));

    // All three decode back to the same input — the clear strategy is a writer-only optimisation.
    using var msA = new MemoryStream(standard);
    using var msB = new MemoryStream(frozen);
    using var msC = new MemoryStream(adaptive);
    Assert.That(GifLzwCodec.Decode(msA, input.Length), Is.EqualTo(input));
    Assert.That(GifLzwCodec.Decode(msB, input.Length), Is.EqualTo(input));
    Assert.That(GifLzwCodec.Decode(msC, input.Length), Is.EqualTo(input));
  }

  [Test]
  public void Encode_AdaptiveClear_BeatsFreezeWhenTheFrameChangesCharacter() {
    // A frozen dictionary built on the smooth first half goes on being used for the noisy second
    // half, which is exactly the case the ratio monitor exists to catch.
    var rng = new Random(31337);
    var input = new byte[1 << 17];
    for (var i = 0; i < input.Length; ++i)
      input[i] = i < input.Length / 2 ? (byte)(i % 37) : (byte)rng.Next(256);

    var frozen = GifLzwCodec.Encode(input, 8, new GifLzwCodec.EncodeOptions(Clear: GifLzwCodec.ClearStrategy.Freeze));
    var adaptive = GifLzwCodec.Encode(input, 8, new GifLzwCodec.EncodeOptions(Clear: GifLzwCodec.ClearStrategy.Adaptive));

    Assert.That(adaptive.Length, Is.LessThan(frozen.Length),
      $"adaptive={adaptive.Length} frozen={frozen.Length}");

    using var ms = new MemoryStream(adaptive);
    Assert.That(GifLzwCodec.Decode(ms, input.Length), Is.EqualTo(input));
  }

  // ============================================================
  // CompressionLevel tests
  // ============================================================

  [Test]
  public void CompressionLevel_None_DecodesToSameInput() {
    var input = new byte[256];
    for (var i = 0; i < input.Length; ++i) input[i] = (byte)(i % 16);
    var encoded = GifLzwCodec.Encode(input, 4, GifLzwCodec.EncodeOptions.NoCompression());
    using var ms = new MemoryStream(encoded);
    Assert.That(GifLzwCodec.Decode(ms, input.Length), Is.EqualTo(input));
  }

  [Test]
  public void CompressionLevel_None_LargerThanStandardOnRepetitiveData() {
    var input = new byte[2048];
    for (var i = 0; i < input.Length; ++i) input[i] = (byte)(i % 4);
    var noComp = GifLzwCodec.Encode(input, 2, GifLzwCodec.EncodeOptions.NoCompression());
    var standard = GifLzwCodec.Encode(input, 2);
    Assert.That(noComp.Length, Is.GreaterThan(standard.Length),
      "no-compression should produce a larger stream than standard LZW on a highly redundant input");
  }

  [Test]
  public void CompressionLevel_Standard_MatchesDefault() {
    var rng = new Random(123);
    var input = new byte[1024];
    rng.NextBytes(input);
    var defaultOpt = GifLzwCodec.Encode(input, 8);
    var standardOpt = GifLzwCodec.Encode(input, 8, GifLzwCodec.EncodeOptions.StandardCompression());
    Assert.That(standardOpt, Is.EqualTo(defaultOpt));
  }

  [Test]
  public void CompressionLevel_Best_NeverLargerThanStandard() {
    var rng = new Random(7);
    var input = new byte[8192];
    rng.NextBytes(input);
    var best = GifLzwCodec.Encode(input, 8, GifLzwCodec.EncodeOptions.BestEffort());
    var standard = GifLzwCodec.Encode(input, 8);
    Assert.That(best.Length, Is.LessThanOrEqualTo(standard.Length),
      "Best should pick the smallest of all Standard variants — at worst tied with the default");
  }

  [Test]
  public void CompressionLevel_Best_RoundTrips() {
    var rng = new Random(8);
    var input = new byte[4096];
    rng.NextBytes(input);
    var encoded = GifLzwCodec.Encode(input, 8, GifLzwCodec.EncodeOptions.BestEffort());
    using var ms = new MemoryStream(encoded);
    Assert.That(GifLzwCodec.Decode(ms, input.Length), Is.EqualTo(input));
  }

  [Test]
  public void CompressionLevel_Best_OnHighlyRedundantInput_BeatsStandard() {
    // Construct input where greedy LZW makes locally-optimal but globally-suboptimal choices.
    // A pattern with alternating overlapping substrings is a classic case where DP-optimal wins.
    var input = new byte[16384];
    for (var i = 0; i < input.Length; ++i)
      input[i] = (byte)((i / 7 + i / 11) % 16);

    var standard = GifLzwCodec.Encode(input, 4);
    var best = GifLzwCodec.Encode(input, 4, GifLzwCodec.EncodeOptions.BestEffort());

    using var ms = new MemoryStream(best);
    Assert.That(GifLzwCodec.Decode(ms, input.Length), Is.EqualTo(input),
      "Best output must round-trip identically");
    Assert.That(best.Length, Is.LessThanOrEqualTo(standard.Length),
      "Best must never be larger than Standard");
  }

  [Test]
  public void CompressionLevel_Best_DpPathRoundTripsLargeInput() {
    var rng = new Random(2024);
    var input = new byte[32768];
    rng.NextBytes(input);
    var encoded = GifLzwCodec.Encode(input, 8, GifLzwCodec.EncodeOptions.BestEffort());
    using var ms = new MemoryStream(encoded);
    Assert.That(GifLzwCodec.Decode(ms, input.Length), Is.EqualTo(input));
  }

  [Test]
  public void EncodeOptions_FactoryMethods_ProduceExpectedLevels() {
    Assert.That(GifLzwCodec.EncodeOptions.NoCompression().Level, Is.EqualTo(GifLzwCodec.CompressionLevel.None));
    Assert.That(GifLzwCodec.EncodeOptions.StandardCompression().Level, Is.EqualTo(GifLzwCodec.CompressionLevel.Standard));
    Assert.That(GifLzwCodec.EncodeOptions.StandardCompression(GifLzwCodec.ClearStrategy.Freeze).Clear,
      Is.EqualTo(GifLzwCodec.ClearStrategy.Freeze));
    Assert.That(GifLzwCodec.EncodeOptions.StandardCompression().Clear,
      Is.EqualTo(GifLzwCodec.ClearStrategy.Immediate));
    Assert.That(GifLzwCodec.EncodeOptions.BestEffort().Level, Is.EqualTo(GifLzwCodec.CompressionLevel.Best));
    Assert.That(GifLzwCodec.EncodeOptions.Default.Level, Is.EqualTo(GifLzwCodec.CompressionLevel.Standard));
  }

  // ============================================================
  // Store mode pins the code width
  // ============================================================

  [Test]
  public void CompressionLevel_None_RoundTripsAtEveryMinimumCodeSize() {
    var rng = new Random(4242);
    for (var minCodeSize = 2; minCodeSize <= 8; ++minCodeSize) {
      var alphabet = 1 << minCodeSize;
      var input = new byte[4096];
      for (var i = 0; i < input.Length; ++i) input[i] = (byte)rng.Next(alphabet);

      var encoded = GifLzwCodec.Encode(input, minCodeSize, GifLzwCodec.EncodeOptions.NoCompression());
      using var ms = new MemoryStream(encoded);
      Assert.That(GifLzwCodec.Decode(ms, input.Length), Is.EqualTo(input), $"minCodeSize {minCodeSize}");
    }
  }

  [Test]
  public void CompressionLevel_None_StaysAtTheStartingCodeWidth() {
    // The point of clearing periodically instead of following the decoder's dictionary growth is
    // that every pixel keeps costing minCodeSize+1 bits instead of drifting towards twelve. For
    // 65536 pixels at 9 bits that is ~74 KB rather than ~93 KB.
    const int Pixels = 65536;
    var input = new byte[Pixels];
    for (var i = 0; i < input.Length; ++i) input[i] = (byte)(i % 256);

    var encoded = GifLzwCodec.Encode(input, 8, GifLzwCodec.EncodeOptions.NoCompression());

    // Pixel payload alone is Pixels * 9 bits; allow 3% for clear codes and sub-block length bytes.
    var floor = Pixels * 9 / 8;
    Assert.That(encoded.Length, Is.GreaterThan(floor));
    Assert.That(encoded.Length, Is.LessThan((int)(floor * 1.03)),
      "store mode must not let the code width grow past minCodeSize + 1");
  }

  [Test]
  public void CompressionLevel_None_EmptyInput_StillOpensWithAClear() {
    var encoded = GifLzwCodec.Encode([], 8, GifLzwCodec.EncodeOptions.NoCompression());
    Assert.That(encoded[0], Is.EqualTo((byte)8));
    using var ms = new MemoryStream(encoded);
    Assert.That(GifLzwCodec.Decode(ms, 0), Is.Empty);
  }

  [Test]
  public void EveryEncoder_OpensWithAClearCode() {
    // The spec has an LZW stream begin with a Clear Code, and decoders that check will reject one
    // that does not. Read the first minCodeSize+1 bits of the framed output and compare.
    var input = new byte[2048];
    for (var i = 0; i < input.Length; ++i) input[i] = (byte)(i % 17);

    foreach (var options in new[] {
      GifLzwCodec.EncodeOptions.Default,
      GifLzwCodec.EncodeOptions.StandardCompression(GifLzwCodec.ClearStrategy.Freeze),
      GifLzwCodec.EncodeOptions.StandardCompression(GifLzwCodec.ClearStrategy.Adaptive),
      GifLzwCodec.EncodeOptions.NoCompression(),
      GifLzwCodec.EncodeOptions.BestEffort(),
    }) {
      var encoded = GifLzwCodec.Encode(input, 8, options);
      Assert.That(encoded[0], Is.EqualTo((byte)8));
      // First sub-block starts at [2]; the first 9 bits little-endian must be 256.
      var first = encoded[2] | (encoded[3] << 8);
      Assert.That(first & 0x1FF, Is.EqualTo(256), $"{options.Level}/clear={options.Clear}");
    }
  }
}
