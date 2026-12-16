using System;
using System.Collections.Generic;
using System.IO;

namespace FileFormat.Gif;

/// <summary>GIF LZW encoder + decoder, including the 1..255-byte sub-block framing the spec wraps the
/// bitstream in.</summary>
/// <remarks>
/// <para><b>Encoder.</b> Variable-width LZW with codes growing 3..12 bits. What happens once the
/// dictionary is full is chosen by <see cref="EncodeOptions.Clear"/>: clear straight away, freeze the
/// dictionary and never clear again, or watch the compression ratio and clear only once it degrades.
/// All three produce streams any conforming decoder reads back identically.</para>
/// <para><b>Decoder.</b> Standard back-reference walk with a 4096-entry table. Tolerates the legacy
/// "code = next-allocated-index" first-character special case (the so-called KwKwK pattern).</para>
/// </remarks>
internal static class GifLzwCodec {

  private const int _MaxCodeBits = 12;
  private const int _MaxCodes = 1 << _MaxCodeBits;

  // ClearStrategy.Adaptive tuning: how many input pixels one ratio window spans at minimum and at
  // maximum, and how much worse a window may come out before the frozen dictionary is abandoned.
  private const int _AdaptiveMinInterval = 64;
  private const int _AdaptiveMaxInterval = 1024;
  private const double _AdaptiveDegradationFactor = 1.1;

  /// <summary>Compression strategy. <see cref="CompressionLevel.None"/> emits each pixel as a literal code
  /// (largest output, useful as a baseline for testing or for downstream re-compression).
  /// <see cref="CompressionLevel.Standard"/> is the default LZW path with periodic clears.
  /// <see cref="CompressionLevel.Best"/> runs every reasonable Standard variant and keeps the smallest —
  /// the GIF analogue of Zopfli's exhaustive deflate parameter search.</summary>
  public enum CompressionLevel {
    None,
    Standard,
    Best,
  }

  /// <summary>What the encoder does when the 4096-entry dictionary fills up. Every strategy emits a
  /// stream a conforming decoder reads back identically; they differ only in size, and which one wins
  /// depends on the content.</summary>
  public enum ClearStrategy {

    /// <summary>Emit a clear code and start a fresh dictionary the moment the old one fills. Safe on
    /// everything, and the only choice that adapts when the content changes character part-way through.</summary>
    Immediate,

    /// <summary>Never clear: keep the full dictionary as a static codebook for the rest of the frame.
    /// Wins on content that stays statistically uniform — a smooth horizontal gradient encodes about a
    /// third smaller — and loses badly when it does not, because a codebook built from the first part of
    /// the image goes on being used for a part it does not describe.</summary>
    Freeze,

    /// <summary>Keep the full dictionary, but measure output bits per input pixel over a growing window
    /// and clear as soon as that ratio degrades by more than 10%. Gets most of <see cref="Freeze"/>'s win
    /// on uniform content without its worst case, because a frame that changes character clears instead of
    /// limping on with a stale codebook.</summary>
    Adaptive,
  }

  /// <summary>Encoder configuration. <see cref="Clear"/> only affects <see cref="CompressionLevel.Standard"/>;
  /// <see cref="CompressionLevel.Best"/> overrides it by trying every strategy internally.</summary>
  public sealed record EncodeOptions(CompressionLevel Level = CompressionLevel.Standard, ClearStrategy Clear = ClearStrategy.Immediate) {
    public static readonly EncodeOptions Default = new();

    /// <summary>Each pixel encoded as a literal code with no dictionary growth — produces the largest output.</summary>
    public static EncodeOptions NoCompression() => new(CompressionLevel.None);

    /// <summary>Standard LZW with the given dictionary-full strategy.</summary>
    public static EncodeOptions StandardCompression(ClearStrategy clear = ClearStrategy.Immediate)
      => new(CompressionLevel.Standard, clear);

    /// <summary>Try every Standard variant (immediate, frozen and adaptive clear) plus the DP-optimal
    /// encoder, and keep the smallest output. ~4x the encode cost; saves a few % on real-world frames
    /// where the strategies win or lose unpredictably.</summary>
    public static EncodeOptions BestEffort() => new(CompressionLevel.Best);
  }

  // ============================================================
  // Encoder
  // ============================================================

  /// <summary>Array overload used by tests (avoids ReadOnlySpan-vs-byte[] reflection-bridging quirks).</summary>
  internal static byte[] Encode(byte[] indexedPixels, int lzwMinCodeSize, EncodeOptions? options = null)
    => Encode((ReadOnlySpan<byte>)indexedPixels, lzwMinCodeSize, options);

  /// <summary>Encode <paramref name="indexedPixels"/> using a starting code size of <paramref name="lzwMinCodeSize"/>
  /// bits and frame the bitstream into GIF sub-blocks. The returned byte array begins with the
  /// 1-byte LZW minimum code size, then a sequence of sub-blocks (length byte + data), terminated
  /// by a zero-length block.</summary>
  public static byte[] Encode(ReadOnlySpan<byte> indexedPixels, int lzwMinCodeSize, EncodeOptions? options = null) {
    options ??= EncodeOptions.Default;
    if (lzwMinCodeSize < 2 || lzwMinCodeSize > 8)
      throw new ArgumentOutOfRangeException(nameof(lzwMinCodeSize), "Must be 2..8.");

    return options.Level switch {
      CompressionLevel.None => _EncodeNoCompression(indexedPixels, lzwMinCodeSize),
      CompressionLevel.Best => _EncodeBest(indexedPixels, lzwMinCodeSize),
      _ => _EncodeStandard(indexedPixels, lzwMinCodeSize, options.Clear),
    };
  }

  /// <summary>Emits each pixel as its own literal code, never referencing dictionary-extended codes.</summary>
  /// <remarks>
  /// The decoder grows its dictionary whether or not the encoder uses it, and widens its code size
  /// when that dictionary fills, so a literal-only stream has a choice: follow the decoder up to
  /// twelve bits per pixel, or clear the dictionary often enough that the decoder never widens at
  /// all. The second is much cheaper — every pixel costs <c>lzwMinCodeSize + 1</c> bits forever
  /// instead of drifting towards twelve — and it is what this does. The run length is the number of
  /// entries between the first assignable code and the width boundary: a decoder starting at
  /// <c>clear + 2</c> widens at <c>2^(min+1)</c>, so <c>2^(min+1) - eoi - 1</c> literals fit
  /// between clears at every minimum code size.
  /// </remarks>
  private static byte[] _EncodeNoCompression(ReadOnlySpan<byte> indexedPixels, int lzwMinCodeSize) {
    var clearCode = 1 << lzwMinCodeSize;
    var eoiCode = clearCode + 1;
    var codeSize = lzwMinCodeSize + 1;
    var runLength = (1 << codeSize) - eoiCode - 1;

    using var ms = new MemoryStream();
    ms.WriteByte((byte)lzwMinCodeSize);
    using var bitOut = new _BitWriterSubBlocks(ms);

    for (var i = 0; i < indexedPixels.Length; ++i) {
      if (i % runLength == 0)
        bitOut.Write(clearCode, codeSize);
      bitOut.Write(indexedPixels[i], codeSize);
    }

    // An empty input still needs the leading clear the spec asks every LZW stream to open with.
    if (indexedPixels.Length == 0)
      bitOut.Write(clearCode, codeSize);

    bitOut.Write(eoiCode, codeSize);
    bitOut.Flush();
    return ms.ToArray();
  }

  /// <summary>Standard LZW; <paramref name="clear"/> decides what happens once the dictionary is full.</summary>
  /// <remarks>
  /// <see cref="ClearStrategy.Adaptive"/> keeps a running measure of how many output bits each input
  /// pixel is costing. The window starts at 64 pixels and doubles up to 1024 each time the ratio holds,
  /// so a frame that stays uniform is checked ever more cheaply; when a window comes out more than 10%
  /// worse than the one before it, the frozen dictionary is no longer paying for itself and gets cleared.
  /// The counters run from the first pixel, not from the moment the dictionary fills, so the first
  /// comparison is against the ratio the encoder actually achieved while it was still learning.
  /// </remarks>
  private static byte[] _EncodeStandard(ReadOnlySpan<byte> indexedPixels, int lzwMinCodeSize, ClearStrategy clear) {
    var clearCode = 1 << lzwMinCodeSize;
    var eoiCode = clearCode + 1;
    var startCodeSize = lzwMinCodeSize + 1;

    using var ms = new MemoryStream();
    ms.WriteByte((byte)lzwMinCodeSize);
    using var bitOut = new _BitWriterSubBlocks(ms);

    var dict = new Dictionary<int, int>();
    var codeSize = startCodeSize;
    var nextCode = eoiCode + 1;

    bitOut.Write(clearCode, codeSize);

    if (indexedPixels.Length == 0) {
      bitOut.Write(eoiCode, codeSize);
      bitOut.Flush();
      return ms.ToArray();
    }

    // Adaptive-clear bookkeeping; inert for the other two strategies.
    var pixelsSinceCheck = 0;
    var bitsSinceCheck = 0;
    var previousRatio = 0.0;
    var checkInterval = _AdaptiveMinInterval;

    var w = (int)indexedPixels[0];
    for (var i = 1; i < indexedPixels.Length; ++i) {
      var k = indexedPixels[i];
      var combined = (w << 9) | k;
      if (dict.TryGetValue(combined, out var existing)) {
        w = existing;
        ++pixelsSinceCheck;
        continue;
      }

      bitOut.Write(w, codeSize);
      bitsSinceCheck += codeSize;
      ++pixelsSinceCheck;

      if (nextCode < _MaxCodes) {
        dict[combined] = nextCode++;
        if (nextCode == (1 << codeSize) + 1 && codeSize < _MaxCodeBits) ++codeSize;
      } else {
        switch (clear) {
          case ClearStrategy.Immediate:
            bitOut.Write(clearCode, codeSize);
            dict.Clear();
            codeSize = startCodeSize;
            nextCode = eoiCode + 1;
            break;
          case ClearStrategy.Adaptive when pixelsSinceCheck >= checkInterval: {
            var currentRatio = (double)bitsSinceCheck / (pixelsSinceCheck * 8);
            if (previousRatio > 0 && currentRatio > previousRatio * _AdaptiveDegradationFactor) {
              bitOut.Write(clearCode, codeSize);
              dict.Clear();
              codeSize = startCodeSize;
              nextCode = eoiCode + 1;
              checkInterval = _AdaptiveMinInterval;
            } else
              checkInterval = Math.Min(checkInterval * 2, _AdaptiveMaxInterval);

            previousRatio = currentRatio;
            pixelsSinceCheck = 0;
            bitsSinceCheck = 0;
            break;
          }
          // Freeze, and Adaptive inside a window: keep using the full dictionary as-is.
        }
      }

      w = k;
    }

    bitOut.Write(w, codeSize);
    bitOut.Write(eoiCode, codeSize);
    bitOut.Flush();
    return ms.ToArray();
  }

  /// <summary>Tries every Standard variant plus the DP-optimal encoder, keeps the smallest output.
  /// The DP path (ported from CompressionWorkbench's LzwEncoder.DpEncode) finds the lowest-bit-cost
  /// code sequence by treating LZW as a shortest-path problem in a DAG of byte positions — it can
  /// pick shorter matches that pay off downstream where the greedy encoder always grabs the longest.</summary>
  private static byte[] _EncodeBest(ReadOnlySpan<byte> pixels, int lzwMinCodeSize) {
    var best = _EncodeStandard(pixels, lzwMinCodeSize, ClearStrategy.Immediate);

    var frozen = _EncodeStandard(pixels, lzwMinCodeSize, ClearStrategy.Freeze);
    if (frozen.Length < best.Length) best = frozen;

    var adaptive = _EncodeStandard(pixels, lzwMinCodeSize, ClearStrategy.Adaptive);
    if (adaptive.Length < best.Length) best = adaptive;

    var optimal = _EncodeOptimalDp(pixels, lzwMinCodeSize);
    if (optimal != null && optimal.Length < best.Length) best = optimal;

    return best;
  }

  /// <summary>DP-optimal LZW encoder — ported from CompressionWorkbench
  /// (<c>Compression.Core/Dictionary/Lzw/LzwEncoder.cs:DpEncode</c>). Returns null if DP fails to
  /// find a covering path (extremely rare but possible with degenerate inputs); callers should treat
  /// null as "fall back to greedy".</summary>
  /// <remarks>
  /// Three passes:
  /// <list type="number">
  ///   <item>Greedy-trie pass — build a lookup of every (parent, child) → code that greedy LZW would
  ///   allocate. Lets the DP phase know which longer matches will be available without simulating
  ///   the full encoder.</item>
  ///   <item>Bit-width precomputation — for each "k codes emitted so far" count, what's the current
  ///   codeSize? Mirrors the decoder's nextCode/codeSize growth exactly.</item>
  ///   <item>Forward DP — shortest-path cost[] over byte positions; edges of length 1..K where K is
  ///   the longest greedy-trie match starting at this position.</item>
  ///   <item>Traceback + re-encode — walk the optimal path, emit codes through the real trie (which
  ///   may differ from the greedy trie because non-greedy choices change what gets added when).</item>
  /// </list>
  /// </remarks>
  private static byte[]? _EncodeOptimalDp(ReadOnlySpan<byte> data, int lzwMinCodeSize) {
    var n = data.Length;
    if (n <= 2) return null; // not worth the overhead — fall back to greedy via Best's candidate list

    var clearCode = 1 << lzwMinCodeSize;
    var eoiCode = clearCode + 1;
    var startCodeSize = lzwMinCodeSize + 1;
    var firstUsable = eoiCode + 1;
    var maxCode = _MaxCodes;

    // --- Pass 1: greedy trie ---
    var greedyTrie = new Dictionary<(int Parent, byte Child), int>();
    {
      var gNext = firstUsable;
      var cur = (int)data[0];
      for (var i = 1; i < n; ++i) {
        var nb = data[i];
        var key = (cur, nb);
        if (greedyTrie.TryGetValue(key, out var ex))
          cur = ex;
        else {
          if (gNext < maxCode) greedyTrie[key] = gNext++;
          cur = nb;
        }
      }
    }

    // --- Pass 2: bit-width-after-k-codes lookup ---
    var maxEntries = maxCode - firstUsable + 2;
    var bitWidthCount = Math.Min(n + 1, maxEntries);
    var bitWidthTable = new int[bitWidthCount];
    {
      var cb = startCodeSize;
      var nc = firstUsable;
      for (var k = 0; k < bitWidthCount; ++k) {
        bitWidthTable[k] = cb;
        if (k < 1 || nc >= maxCode) continue;
        ++nc;
        if (nc > (1 << cb) && cb < _MaxCodeBits) ++cb;
      }
    }

    // --- Pass 3: forward DP ---
    var cost = new double[n + 1];
    var predLen = new int[n + 1];
    var codesOnPath = new int[n + 1];
    for (var i = 1; i <= n; ++i) cost[i] = double.MaxValue;

    for (var i = 0; i < n; ++i) {
      if (cost[i] == double.MaxValue) continue;
      var k = codesOnPath[i];
      var bits = bitWidthTable[Math.Min(k, bitWidthCount - 1)];
      var edgeCost = cost[i] + bits;

      if (edgeCost < cost[i + 1]) {
        cost[i + 1] = edgeCost;
        predLen[i + 1] = 1;
        codesOnPath[i + 1] = k + 1;
      }

      var code = (int)data[i];
      var p = i + 1;
      while (p < n) {
        if (!greedyTrie.TryGetValue((code, data[p]), out var nx)) break;
        code = nx;
        ++p;
        if (!(edgeCost < cost[p])) continue;
        cost[p] = edgeCost;
        predLen[p] = p - i;
        codesOnPath[p] = k + 1;
      }
    }

    if (cost[n] == double.MaxValue) return null;

    // --- Traceback ---
    var matchLens = new List<int>();
    var pos = n;
    while (pos > 0) {
      matchLens.Add(predLen[pos]);
      pos -= predLen[pos];
    }
    matchLens.Reverse();

    // --- Pass 4: re-encode through the actual trie guided by DP match lengths ---
    using var ms = new MemoryStream();
    ms.WriteByte((byte)lzwMinCodeSize);
    using var bitOut = new _BitWriterSubBlocks(ms);

    var currentBits = startCodeSize;
    var trieNextCode = firstUsable;
    var decoderNextCode = firstUsable;
    var hasPrev = false;
    var trie = new Dictionary<(int Parent, byte Child), int>();

    bitOut.Write(clearCode, currentBits);

    var dataPos = 0;
    var dpIdx = 0;

    while (dataPos < n) {
      var desiredLen = dpIdx < matchLens.Count ? matchLens[dpIdx] : int.MaxValue;
      ++dpIdx;

      int bestCode = data[dataPos];
      var bestLen = 1;
      var cur = bestCode;
      var desiredCode = desiredLen == 1 ? bestCode : -1;

      for (var j = 1; dataPos + j < n; ++j) {
        if (!trie.TryGetValue((cur, data[dataPos + j]), out var nx)) break;
        cur = nx;
        bestLen = j + 1;
        bestCode = cur;
        if (bestLen == desiredLen) desiredCode = cur;
      }

      int useLen, useCode;
      if (desiredCode >= 0 && desiredLen <= bestLen) {
        useLen = desiredLen;
        useCode = desiredCode;
      } else {
        useLen = bestLen;
        useCode = bestCode;
      }

      bitOut.Write(useCode, currentBits);

      if (trieNextCode < maxCode && dataPos + useLen < n) {
        var entryKey = (useCode, data[dataPos + useLen]);
        if (trie.TryAdd(entryKey, trieNextCode)) ++trieNextCode;
      }

      if (hasPrev) {
        if (decoderNextCode < maxCode) {
          ++decoderNextCode;
          if (decoderNextCode >= (1 << currentBits) && currentBits < _MaxCodeBits) ++currentBits;
        } else {
          bitOut.Write(clearCode, currentBits);
          trie.Clear();
          currentBits = startCodeSize;
          trieNextCode = firstUsable;
          decoderNextCode = firstUsable;
          hasPrev = false;
          dataPos += useLen;
          continue;
        }
      }

      hasPrev = true;
      dataPos += useLen;
    }

    if (hasPrev && decoderNextCode < maxCode) {
      ++decoderNextCode;
      if (decoderNextCode >= (1 << currentBits) && currentBits < _MaxCodeBits) ++currentBits;
    }

    bitOut.Write(eoiCode, currentBits);
    bitOut.Flush();
    return ms.ToArray();
  }

  // ============================================================
  // Decoder
  // ============================================================

  /// <summary>Decode the LZW sub-block bitstream at the current stream position. Reads the
  /// 1-byte LZW minimum code size first, then sub-blocks until a zero-length terminator. Returns
  /// the decoded indices (length should match the caller's expected pixel count; an oversize result
  /// is left intact and trimmed by the caller if necessary).</summary>
  public static byte[] Decode(Stream input, int expectedPixelCount, bool strict = false) {
    var minCodeSize = input.ReadByte();
    if (minCodeSize < 0) throw new EndOfStreamException("Missing LZW minimum code size.");
    if (minCodeSize < 2 || minCodeSize > 8)
      throw new InvalidDataException($"Invalid LZW minimum code size {minCodeSize}.");

    var clearCode = 1 << minCodeSize;
    var eoiCode = clearCode + 1;
    var startCodeSize = minCodeSize + 1;

    var prefix = new int[_MaxCodes];
    var suffix = new byte[_MaxCodes];
    for (var i = 0; i < clearCode; ++i) {
      prefix[i] = -1;
      suffix[i] = (byte)i;
    }

    var bitIn = new _BitReaderSubBlocks(input, strict);
    var output = new List<byte>(Math.Max(expectedPixelCount, 64));
    Span<byte> stack = stackalloc byte[_MaxCodes];

    int codeSize = startCodeSize;
    int prev = -1;
    int firstChar = 0;
    int nextCode = eoiCode + 1;
    var ended = false;

    while (bitIn.TryRead(codeSize, out var code)) {
      if (code == clearCode) {
        codeSize = startCodeSize;
        nextCode = eoiCode + 1;
        prev = -1;
        continue;
      }
      if (code == eoiCode) {
        ended = true;
        break;
      }

      int curCode;
      var stackTop = 0;
      if (code < nextCode) {
        curCode = code;
      } else if (code == nextCode && prev >= 0) {
        // KwKwK pattern — code refers to a string we're about to add.
        stack[stackTop++] = (byte)firstChar;
        curCode = prev;
      } else {
        throw new InvalidDataException($"Invalid LZW code {code} (next={nextCode}).");
      }

      while (curCode >= 0) {
        if (stackTop >= stack.Length) throw new InvalidDataException("LZW stack overflow.");
        stack[stackTop++] = suffix[curCode];
        curCode = prefix[curCode];
      }
      firstChar = stack[stackTop - 1];

      if (strict && stackTop > expectedPixelCount - output.Count)
        throw new InvalidDataException("LZW output exceeds the expected pixel count.");
      for (var i = stackTop - 1; i >= 0; --i) output.Add(stack[i]);

      if (prev >= 0 && nextCode < _MaxCodes) {
        prefix[nextCode] = prev;
        suffix[nextCode] = (byte)firstChar;
        ++nextCode;
        if (nextCode == (1 << codeSize) && codeSize < _MaxCodeBits) ++codeSize;
      }
      prev = code;
    }

    // Drain any remaining sub-block bytes the bit reader hasn't consumed (rare but spec-legal).
    bitIn.SkipToBlockTerminator();
    if (strict && (!ended || output.Count != expectedPixelCount))
      throw new InvalidDataException("LZW stream lacks an end code or has the wrong pixel count.");

    return output.ToArray();
  }

  // ============================================================
  // Bit-level I/O wrapped in GIF's 1..255-byte sub-block framing.
  // ============================================================

  /// <summary>Writes a stream of variable-width bit codes into 1..255-byte sub-blocks, finalised with a
  /// zero-length terminator. The underlying <see cref="MemoryStream"/> receives the full framed payload.</summary>
  private sealed class _BitWriterSubBlocks : IDisposable {
    private readonly MemoryStream _output;
    private readonly byte[] _block = new byte[255];
    private int _blockUsed;
    private uint _bitBuffer;
    private int _bitCount;

    public _BitWriterSubBlocks(MemoryStream output) { this._output = output; }

    public void Write(int code, int bits) {
      this._bitBuffer |= (uint)code << this._bitCount;
      this._bitCount += bits;
      while (this._bitCount >= 8) {
        this._block[this._blockUsed++] = (byte)(this._bitBuffer & 0xFF);
        this._bitBuffer >>= 8;
        this._bitCount -= 8;
        if (this._blockUsed == 255) this._FlushBlock();
      }
    }

    public void Flush() {
      if (this._bitCount > 0) {
        this._block[this._blockUsed++] = (byte)(this._bitBuffer & 0xFF);
        this._bitBuffer = 0;
        this._bitCount = 0;
        if (this._blockUsed == 255) this._FlushBlock();
      }
      this._FlushBlock();
      this._output.WriteByte(0); // block terminator
    }

    private void _FlushBlock() {
      if (this._blockUsed == 0) return;
      this._output.WriteByte((byte)this._blockUsed);
      this._output.Write(this._block, 0, this._blockUsed);
      this._blockUsed = 0;
    }

    public void Dispose() { /* nothing — caller owns the stream */ }
  }

  /// <summary>Reads variable-width bit codes from GIF sub-blocks. Stops returning data when a zero-length
  /// block (the terminator) is hit.</summary>
  private sealed class _BitReaderSubBlocks {
    private readonly Stream _input;
    private readonly bool _strict;
    private readonly byte[] _block = new byte[255];
    private int _blockLen;
    private int _blockPos;
    private bool _finished;
    private uint _bitBuffer;
    private int _bitCount;

    public _BitReaderSubBlocks(Stream input, bool strict) {
      this._input = input;
      this._strict = strict;
    }

    public bool TryRead(int bits, out int value) {
      while (this._bitCount < bits) {
        if (!this._FillBlock()) {
          value = 0;
          return false;
        }
        this._bitBuffer |= (uint)this._block[this._blockPos++] << this._bitCount;
        this._bitCount += 8;
      }
      value = (int)(this._bitBuffer & ((1u << bits) - 1));
      this._bitBuffer >>= bits;
      this._bitCount -= bits;
      return true;
    }

    private bool _FillBlock() {
      if (this._blockPos < this._blockLen) return true;
      if (this._finished) return false;
      var sizeByte = this._input.ReadByte();
      if (sizeByte < 0 && this._strict) throw new EndOfStreamException("Missing LZW block terminator.");
      if (sizeByte <= 0) { this._finished = true; return false; }
      this._blockLen = sizeByte;
      this._blockPos = 0;
      var read = 0;
      while (read < this._blockLen) {
        var n = this._input.Read(this._block, read, this._blockLen - read);
        if (n == 0) throw new EndOfStreamException("Unexpected EOF mid-sub-block.");
        read += n;
      }
      return true;
    }

    /// <summary>Advance past any trailing sub-blocks the bit reader didn't consume (the LZW EOI code
    /// sometimes appears before all sub-block bytes are read).</summary>
    public void SkipToBlockTerminator() {
      while (!this._finished) {
        if (this._blockPos < this._blockLen) {
          this._blockPos = this._blockLen; // discard remaining bytes of this block
        } else {
          var sz = this._input.ReadByte();
          if (sz < 0 && this._strict) throw new EndOfStreamException("Missing LZW block terminator.");
          if (sz <= 0) { this._finished = true; return; }
          for (var i = 0; i < sz; ++i)
            if (this._input.ReadByte() < 0) throw new EndOfStreamException();
        }
      }
    }
  }
}
