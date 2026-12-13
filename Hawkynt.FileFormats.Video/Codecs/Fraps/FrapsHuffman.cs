using System;
using System.IO;

namespace FileFormat.Codecs.Fraps;

/// <summary>
/// One plane's Huffman decode table, built from 256 symbol counts exactly the way FFmpeg's
/// <c>ff_huff_build_tree</c> builds one: the counts are sorted, the two smallest are repeatedly
/// merged into a new node, the tree is walked depth-first to hand every leaf a canonical codeword,
/// and those codewords become a binary trie a bit reader walks one bit at a time.
/// </summary>
/// <remarks>
/// <b>Why the shape has to match, not merely be a Huffman tree.</b> The bitstream was not written by
/// this code — it was written by the Fraps recorder, and FFmpeg reads it by rebuilding the tree the
/// Fraps encoder's counts imply. A different-but-equally-valid tree over the same counts would give
/// the same code <i>lengths</i> but assign different <i>bit patterns</i> to the symbols, and the same
/// bytes would then decode to noise. So the sort order, the tie-breaking between equal counts, the
/// depth-first order the codewords are assigned in, and the running <c>code += 1 &lt;&lt; (32 - len)</c>
/// that turns lengths into patterns are all reproduced operation for operation from FFmpeg's
/// <c>libavcodec/huffman.c</c> and the code assignment in <c>libavcodec/vlc.c</c>.
/// <para/>
/// The counts are sorted by frequency ascending and, for equal frequencies, by symbol ascending.
/// FFmpeg spells that comparator as <c>(countA - countB) * 256 + symA - symB</c>; for the counts a
/// Fraps plane produces — far below the 2<sup>23</sup> at which that expression's thirty-two-bit
/// arithmetic would wrap — it is exactly that ordering, so sorting on the pair is the faithful
/// reading. FFmpeg's own merge keeps the node array sorted by count as it goes and breaks on equal
/// counts rather than passing a new node before them; that, too, is copied as written.
/// <para/>
/// <b>Measured.</b> Every picture of every Fraps version in FFmpeg's FATE suite — versions 0, 1, 2,
/// 3, 4 and 5, the last four of them Huffman-coded — decodes here byte for byte equal to FFmpeg's
/// own decode of the same file. The table is the part of that a wrong tree would show first.
/// </remarks>
internal sealed class FrapsHuffmanTable {

  /// <summary>The number of symbols a Fraps plane codes for.</summary>
  private const int _Symbols = 256;

  /// <summary>
  /// The most nodes the tree can hold: 256 leaves and 255 merges, as FFmpeg's
  /// <c>Node nodes[2 * 256]</c> allows.
  /// </summary>
  private const int _MaxNodes = _Symbols * 2;

  /// <summary>The trie's left-child link per node, or -1 where there is none.</summary>
  private readonly int[] _left;

  /// <summary>The trie's right-child link per node, or -1 where there is none.</summary>
  private readonly int[] _right;

  /// <summary>The symbol a trie node closes on, or -1 for a node that is only a branch point.</summary>
  private readonly int[] _symbol;

  /// <summary>How many trie nodes exist; node zero is the root.</summary>
  private int _nodes;

  /// <summary>
  /// The codeword each of the 256 symbols is written as, and how many bits it is — the encoder's
  /// mirror of the decode trie, read off the same canonical assignment rather than computed twice.
  /// </summary>
  private readonly uint[] _encodeCode;
  private readonly int[] _encodeLength;

  private FrapsHuffmanTable() {
    this._left = new int[_MaxNodes];
    this._right = new int[_MaxNodes];
    this._symbol = new int[_MaxNodes];
    Array.Fill(this._left, -1);
    Array.Fill(this._right, -1);
    Array.Fill(this._symbol, -1);
    this._encodeCode = new uint[_Symbols];
    this._encodeLength = new int[_Symbols];
    this._nodes = 1;
  }

  /// <summary>
  /// Builds the decode table for one plane from its 256 symbol counts.
  /// </summary>
  /// <exception cref="InvalidDataException">
  /// When the counts cannot form the tree FFmpeg's builder would: a total above 2<sup>31</sup>, a
  /// codeword longer than thirty-two bits, or a tree that asks for more codeword space than thirty-two
  /// bits hold.
  /// </exception>
  public static FrapsHuffmanTable Build(ReadOnlySpan<uint> counts) {
    if (counts.Length != _Symbols)
      throw new ArgumentException("A Fraps Huffman plane states exactly 256 symbol counts.", nameof(counts));

    // The node array FFmpeg's builder works in: sym and n0 are int16 there, count is uint32. The
    // first 256 entries are the leaves, sym[i] == i, and the builder fills 256..511 with merges.
    var sym = new int[_MaxNodes];
    var n0 = new int[_MaxNodes];
    var count = new uint[_MaxNodes];

    long total = 0;
    for (var i = 0; i < _Symbols; ++i) {
      sym[i] = i;
      n0[i] = -2;
      count[i] = counts[i];
      total += counts[i];
    }

    // ff_huff_build_tree refuses a total whose high bit is set: the merges below add counts as
    // thirty-two-bit values and a total at or above 2^31 would overflow them.
    if ((total >> 31) != 0)
      throw new InvalidDataException(
        "A Fraps plane's symbol counts add up to more than 2^31, too high for the Huffman tree to be built.");

    // Sort the leaves by count ascending, symbol ascending — the order FFmpeg's huff_cmp encodes and
    // the one its merge then relies on.
    var order = new int[_Symbols];
    for (var i = 0; i < _Symbols; ++i)
      order[i] = i;
    Array.Sort(order, (a, b) => {
      var byCount = count[a].CompareTo(count[b]);
      return byCount != 0 ? byCount : a.CompareTo(b);
    });
    var sortedCounts = new uint[_Symbols];
    for (var i = 0; i < _Symbols; ++i)
      sortedCounts[i] = count[order[i]];
    for (var i = 0; i < _Symbols; ++i) {
      sym[i] = order[i];
      count[i] = sortedCounts[i];
      n0[i] = -2;
    }

    // The merge. Every pass takes the pair the loop index points at, sums their counts as a
    // thirty-two-bit value, and inserts the new node where the array stays sorted by count —
    // breaking on an equal count rather than shuffling past it, which is FFmpeg's behaviour when the
    // HNODE_FIRST flag is not set, as it is not for Fraps. The pair's two children stay where they
    // are; the new node points at the first of them and the walk reads it and the one after.
    var currentNode = _Symbols;
    count[_MaxNodes - 1] = 0;
    for (var i = 0; i < _MaxNodes - 1; i += 2) {
      uint merged;
      unchecked {
        merged = count[i] + count[i + 1];
      }

      var j = currentNode;
      while (j > i + 2) {
        if (merged > count[j - 1] || merged == count[j - 1])
          break;
        count[j] = count[j - 1];
        sym[j] = sym[j - 1];
        n0[j] = n0[j - 1];
        --j;
      }

      sym[j] = -1;
      count[j] = merged;
      n0[j] = i;
      ++currentNode;
    }

    // The tree is complete; FFmpeg hands the builder's root — node 2 * 256 - 2 — to the walk that
    // turns it into codeword lengths.
    var table = new FrapsHuffmanTable();
    var lengths = new int[_Symbols];
    var symbols = new int[_Symbols];
    var found = 0;
    Walk(sym, n0, _MaxNodes - 2, 0);

    // ff_vlc_init_from_lengths turns lengths into bit patterns: a running code, each leaf taking the
    // code as it stands and then the code advancing by one at the leaf's length. The alignment test
    // rejects a length that does not sit on a boundary, and the upper bound rejects a tree that asks
    // for more than thirty-two bits of codeword space — an over-subscribed one.
    var code = 0ul;
    for (var i = 0; i < found; ++i) {
      var len = lengths[i];
      if (len <= 0)
        continue;

      if (len > 32 || (code & ((1u << (32 - len)) - 1)) != 0)
        throw new InvalidDataException(
          $"A Fraps plane's Huffman tree gives a codeword of {len} bits, which a thirty-two-bit code space cannot hold.");

      table._Insert((uint)(code >> (32 - len)), len, symbols[i]);
      table._encodeCode[symbols[i]] = (uint)(code >> (32 - len));
      table._encodeLength[symbols[i]] = len;

      unchecked {
        code += 1ul << (32 - len);
      }
      if (code > 0x1_0000_0000ul)
        throw new InvalidDataException(
          "A Fraps plane's Huffman tree is over-subscribed: its codewords need more than thirty-two bits.");
    }

    return table;

    // get_tree_codes: a depth-first walk, left subtree before right, recording a leaf's depth and
    // symbol. FFmpeg passes no_zero_count false for Fraps, so a leaf is any node that is not a branch
    // point — a zero-count symbol still gets a codeword.
    void Walk(int[] nodes, int[] child, int node, int depth) {
      var s = nodes[node];
      if (s != -1) {
        lengths[found] = depth;
        symbols[found] = s;
        ++found;
        return;
      }

      Walk(nodes, child, child[node], depth + 1);
      Walk(nodes, child, child[node] + 1, depth + 1);
    }
  }

  /// <summary>
  /// The codeword the encoder writes for one symbol, and how many bits it is — the inverse of the
  /// trie <see cref="Decode"/> walks, taken from the same canonical assignment so the two agree.
  /// </summary>
  internal (uint Code, int Length) GetCodeword(int symbol) => (this._encodeCode[symbol], this._encodeLength[symbol]);

  /// <summary>Reads the next symbol off the bit reader, one codeword bit at a time.</summary>
  /// <exception cref="InvalidDataException">
  /// When the bits run out before a picture is complete, or when they lead down a path no codeword
  /// takes — a stream that is damaged rather than merely short.
  /// </exception>
  public byte Decode(ref FrapsBitReader reader) {
    var node = 0;
    while (true) {
      var bit = reader.ReadBit();
      node = bit == 0 ? this._left[node] : this._right[node];
      if (node == -1)
        throw new InvalidDataException(
          "A Fraps Huffman-coded plane held bits that match none of its codewords; the coded data is damaged.");
      if (this._symbol[node] != -1)
        return (byte)this._symbol[node];
    }
  }

  /// <summary>Adds one codeword to the trie, most-significant bit of the pattern first.</summary>
  private void _Insert(uint codeword, int length, int symbol) {
    var node = 0;
    for (var b = length - 1; b >= 0; --b) {
      var bit = (int)((codeword >> b) & 1);
      if (bit == 0) {
        if (this._left[node] == -1)
          this._left[node] = this._nodes++;
        node = this._left[node];
      } else {
        if (this._right[node] == -1)
          this._right[node] = this._nodes++;
        node = this._right[node];
      }
    }

    this._symbol[node] = symbol;
  }
}

/// <summary>
/// Reads a Fraps plane's coded data one bit at a time, most-significant bit of each byte first.
/// </summary>
/// <remarks>
/// The coded data FFmpeg hands its bit reader is the plane's bytes with every four-byte word reversed
/// (<c>bswap_buf</c>), and the reader then takes bits from the top of byte zero down. Both halves are
/// reproduced here: the reversal is done by the caller when it makes the buffer, and this reads the
/// result MSB-first, which is what FFmpeg's <c>init_get_bits8</c> and <c>get_vlc2</c> do with it.
/// </remarks>
internal ref struct FrapsBitReader {

  private readonly ReadOnlySpan<byte> _data;
  private int _position;

  internal FrapsBitReader(ReadOnlySpan<byte> data) {
    this._data = data;
    this._position = 0;
  }

  /// <summary>The next bit, refilling nothing — the buffer is whole — and throwing when it runs out.</summary>
  internal int ReadBit() {
    var at = this._position >> 3;
    if (at >= this._data.Length)
      throw new InvalidDataException(
        "A Fraps Huffman-coded plane ran out of coded data before the whole picture was read.");

    var bit = (this._data[at] >> (7 - (this._position & 7))) & 1;
    this._position++;
    return bit;
  }
}

/// <summary>
/// Writes a Fraps plane's coded data one bit at a time, most-significant bit of each byte first —
/// the mirror of <see cref="FrapsBitReader"/>, so that what one reads is what the other wrote.
/// </summary>
/// <remarks>
/// The reader takes bits from the top of byte zero down of the buffer the caller has byte-swapped;
/// the writer hands back that same most-significant-bit-first buffer, and the encoder byte-swaps it
/// per word on the way out so the decoder's reversal lands the bits back here. Bits are set, never
/// cleared, over a zeroed buffer, so the padding past the last codeword is zero and the plane's
/// unused tail cannot be mistaken for data.
/// </remarks>
internal ref struct FrapsBitWriter {

  private byte[] _buffer;
  private int _position;

  internal FrapsBitWriter(int capacityBytes) {
    this._buffer = new byte[capacityBytes];
    this._position = 0;
  }

  /// <summary>Writes one codeword, its most-significant bit first — the order the trie reads it in.</summary>
  internal void Write(uint codeword, int length) {
    for (var b = length - 1; b >= 0; --b)
      this._WriteBit((int)((codeword >> b) & 1));
  }

  /// <summary>The bytes written so far, most-significant bit of each byte first, padded to a whole byte.</summary>
  internal ReadOnlySpan<byte> Bytes() => this._buffer.AsSpan(0, (this._position + 7) / 8);

  private void _WriteBit(int bit) {
    var at = this._position >> 3;
    if (at >= this._buffer.Length) {
      var grown = new byte[this._buffer.Length * 2];
      this._buffer.CopyTo(grown, 0);
      this._buffer = grown;
    }

    if (bit != 0)
      this._buffer[at] |= (byte)(1 << (7 - (this._position & 7)));

    this._position++;
  }
}