using System;
using System.IO;

namespace FileFormat.Codecs;

/// <summary>
/// One of FastCodec's four Huffman codes over signed differences, built from a sixteen-entry
/// frequency table exactly as the vendor builds it.
/// </summary>
/// <remarks>
/// Written from <c>fastcodec-codec-spec.md</c>. The tree is built over magnitudes with a binary
/// min-heap whose push and pop reproduce the vendor's standard-library priority queue, because ties
/// between equal probabilities are broken by heap position and a different tie order gives different
/// codes. A signed difference is its magnitude's code followed by a sign bit; zero has no sign bit.
/// </remarks>
internal sealed class FastCodecHuffman {

  /// <summary>The longest code the vendor decoder's sixteen-bit lookahead can resolve.</summary>
  internal const int MAX_CODE_LENGTH = 16;

  private const int _LOOKUP_BITS = 16;
  private const int _LENGTH_BITS = 5;

  private readonly int _limit;
  private readonly uint[] _codes;
  private readonly byte[] _lengths;
  private int[]? _lookup;

  private FastCodecHuffman(int limit, uint[] codes, byte[] lengths) {
    this._limit = limit;
    this._codes = codes;
    this._lengths = lengths;
  }

  /// <summary>The largest magnitude a difference may have: 255 for the luma codes, 511 for chroma.</summary>
  public int Limit => this._limit;

  /// <summary>
  /// Builds the code of <paramref name="frequencies"/> over <paramref name="alphabet"/> magnitudes
  /// (256 or 512), refusing a table whose longest code would exceed sixteen bits.
  /// </summary>
  public static FastCodecHuffman Build(ReadOnlySpan<ushort> frequencies, int alphabet) {
    var nodeCount = 2 * alphabet - 1;
    var probabilities = new double[nodeCount];
    var first = new int[nodeCount];
    var second = new int[nodeCount];

    var sum = 0;
    for (var k = 0; k < frequencies.Length; ++k) {
      probabilities[k] = frequencies[k] / 1000.0;
      sum += frequencies[k];
    }

    var rest = (double)(1000 - sum) / (double)((alphabet - frequencies.Length) * 1000);
    for (var k = frequencies.Length; k < alphabet; ++k)
      probabilities[k] = rest;

    var heap = new int[alphabet];
    var size = 0;
    for (var k = 0; k < alphabet; ++k) {
      first[k] = second[k] = -1;
      heap[size] = k;
      _SiftUp(heap, probabilities, size++, k);
    }

    var next = alphabet;
    while (true) {
      var a = _Pop(heap, probabilities, ref size);
      var b = _Pop(heap, probabilities, ref size);
      probabilities[next] = probabilities[b] + probabilities[a];
      first[next] = a;
      second[next] = b;
      if (size == 0)
        break;

      heap[size] = next;
      _SiftUp(heap, probabilities, size++, next);
      ++next;
    }

    // Walk the tree from the root: the first-popped child appends a one, the other a zero. Depths
    // beyond the limit are only measured, never turned into codes, so a degenerate table cannot
    // overflow the code word before it is refused.
    var magnitudeCodes = new uint[alphabet];
    var magnitudeLengths = new int[alphabet];
    var stack = new (int Node, uint Code, int Depth)[nodeCount];
    var top = 0;
    stack[top++] = (next, 0u, 0);
    while (top > 0) {
      var (node, code, depth) = stack[--top];
      if (first[node] < 0) {
        magnitudeCodes[node] = code;
        magnitudeLengths[node] = depth;
        continue;
      }

      stack[top++] = (second[node], depth < 32 ? code << 1 : 0u, depth + 1);
      stack[top++] = (first[node], depth < 32 ? (code << 1) | 1u : 0u, depth + 1);
    }

    var longest = magnitudeLengths[0];
    for (var k = 1; k < alphabet; ++k)
      longest = Math.Max(longest, magnitudeLengths[k] + 1);
    if (longest > MAX_CODE_LENGTH)
      throw new InvalidDataException(
        $"A FastCodec frequency table gives a {longest}-bit code; codes longer than {MAX_CODE_LENGTH} bits cannot be decoded.");

    var limit = alphabet - 1;
    var codes = new uint[2 * limit + 1];
    var lengths = new byte[2 * limit + 1];
    codes[limit] = magnitudeCodes[0];
    lengths[limit] = (byte)magnitudeLengths[0];
    for (var k = 1; k < alphabet; ++k) {
      codes[limit + k] = magnitudeCodes[k] << 1;
      codes[limit - k] = (magnitudeCodes[k] << 1) | 1u;
      lengths[limit + k] = lengths[limit - k] = (byte)(magnitudeLengths[k] + 1);
    }

    return new(limit, codes, lengths);
  }

  /// <summary>Writes the code of <paramref name="difference"/>, which must lie within ±<see cref="Limit"/>.</summary>
  public void Write(ref FastCodecBitWriter writer, int difference)
    => writer.Write(this._codes[difference + this._limit], this._lengths[difference + this._limit]);

  /// <summary>Reads one difference.</summary>
  public int Read(ref FastCodecBitReader reader) {
    var entry = (this._lookup ??= this._BuildLookup())[reader.Peek(_LOOKUP_BITS)];
    reader.Skip(entry & ((1 << _LENGTH_BITS) - 1));
    return (entry >> _LENGTH_BITS) - this._limit;
  }

  /// <summary>Every sixteen-bit window mapped to the symbol it starts with and that symbol's length.</summary>
  private int[] _BuildLookup() {
    // A Huffman tree is complete, so with every code at most sixteen bits each window is covered.
    var lookup = new int[1 << _LOOKUP_BITS];
    for (var symbol = 0; symbol < this._codes.Length; ++symbol) {
      var length = this._lengths[symbol];
      var shift = _LOOKUP_BITS - length;
      var start = (int)(this._codes[symbol] << shift);
      lookup.AsSpan(start, 1 << shift).Fill((symbol << _LENGTH_BITS) | length);
    }

    return lookup;
  }

  private static void _SiftUp(int[] heap, double[] probabilities, int hole, int node) {
    while (hole > 0) {
      var parent = (hole - 1) / 2;
      if (probabilities[heap[parent]] <= probabilities[node])
        break;

      heap[hole] = heap[parent];
      hole = parent;
    }

    heap[hole] = node;
  }

  private static int _Pop(int[] heap, double[] probabilities, ref int size) {
    var top = heap[0];
    if (size > 1) {
      // Move the hole from the root to a leaf along the smaller children, then let the former last
      // element rise from there: the order of moves the vendor's library performs.
      var last = heap[size - 1];
      heap[size - 1] = top;
      var length = size - 1;
      var hole = 0;
      var child = 2;
      while (child < length) {
        if (probabilities[heap[child - 1]] < probabilities[heap[child]])
          --child;

        heap[hole] = heap[child];
        hole = child;
        child = 2 * hole + 2;
      }

      if (child == length) {
        heap[hole] = heap[length - 1];
        hole = length - 1;
      }

      _SiftUp(heap, probabilities, hole, last);
    }

    --size;
    return top;
  }
}
