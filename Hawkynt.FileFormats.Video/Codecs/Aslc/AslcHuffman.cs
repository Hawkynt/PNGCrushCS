using System;
using System.Buffers.Binary;
using System.IO;

namespace FileFormat.Codecs.Aslc;

/// <summary>
/// The ASLC static Huffman plane record: symbol count, bit count, 256 byte weights and code bits read
/// in little-endian 32-bit words, most significant bit first. The tree rules are in SPEC.md.
/// </summary>
internal sealed class AslcHuffman {
  internal const int HEADER_SIZE = 8 + 256;
  private const int _LEAVES = 256;
  private const int _NODES = 2 * _LEAVES - 1;

  // Children of internal nodes; leaves are 0 to 255 and have none.
  private readonly int[] _left = new int[_NODES];
  private readonly int[] _right = new int[_NODES];
  private readonly int _root;

  private AslcHuffman(ReadOnlySpan<byte> weights) {
    var weight = new uint[_NODES];
    var previous = new int[_NODES];
    var next = new int[_NODES];
    var merged = new bool[_NODES];
    for (var i = 0; i < _LEAVES; ++i)
      weight[i] = weights[i];

    // Stable ascending order of the leaves by weight.
    var order = new int[_LEAVES];
    for (var i = 0; i < _LEAVES; ++i)
      order[i] = i;
    var keys = new uint[_LEAVES];
    for (var i = 0; i < _LEAVES; ++i)
      keys[i] = (weight[i] << 8) | (uint)i;
    Array.Sort(keys, order);
    for (var i = 0; i < _LEAVES; ++i) {
      previous[order[i]] = i == 0 ? -1 : order[i - 1];
      next[order[i]] = i == _LEAVES - 1 ? -1 : order[i + 1];
    }

    // Leading zero weights drop out, though never the second-to-last leaf.
    var head = order[0];
    var tail = order[^1];
    while (weight[head] == 0 && next[head] != tail)
      head = next[head];
    previous[head] = -1;

    var count = _LEAVES;
    var root = -1;
    while (true) {
      var first = head;
      while (first >= 0 && merged[first])
        first = next[first];
      if (first < 0)
        throw new InvalidDataException("ASLC Huffman weights leave no symbol to code; the table is corrupt.");
      var second = next[first];
      while (second >= 0 && merged[second])
        second = next[second];
      if (second < 0)
        break;

      var parent = count++;
      this._left[parent] = first;
      this._right[parent] = second;
      weight[parent] = weight[first] + weight[second];
      merged[first] = merged[second] = true;
      root = parent;

      var at = head;
      while (at >= 0 && weight[parent] > weight[at])
        at = next[at];
      if (at < 0) {
        previous[parent] = tail;
        next[tail] = parent;
        next[parent] = -1;
        tail = parent;
      } else {
        // Linked before 'at'; when 'at' is the head, the head stays where it is.
        previous[parent] = previous[at];
        previous[at] = parent;
        next[parent] = at;
        if (previous[parent] >= 0)
          next[previous[parent]] = parent;
      }
    }
    if (root < 0)
      throw new InvalidDataException("ASLC Huffman weights build no code tree.");
    this._root = root;
  }

  private bool _IsLeaf(int node) => node < _LEAVES;

  /// <summary>Decodes one plane record into <paramref name="residuals"/> and returns the bytes it occupies.</summary>
  /// <remarks>Symbols beyond what the bits yield keep the buffer's previous contents, as the vendor decoder does.</remarks>
  internal static int Decode(ReadOnlySpan<byte> data, Span<byte> residuals) {
    if (data.Length < HEADER_SIZE)
      throw new InvalidDataException("Truncated ASLC Huffman plane record.");
    var symbols = BinaryPrimitives.ReadUInt32LittleEndian(data);
    var bits = BinaryPrimitives.ReadUInt32LittleEndian(data[4..]);
    if (symbols > (uint)residuals.Length)
      throw new InvalidDataException($"ASLC Huffman record claims {symbols} symbols for a plane of {residuals.Length}.");
    var codeBytes = (bits + 7UL) / 8;
    if (codeBytes > (ulong)(data.Length - HEADER_SIZE))
      throw new InvalidDataException("ASLC Huffman code bits run past the end of the packet.");

    var table = new AslcHuffman(data.Slice(8, 256));
    var code = data[HEADER_SIZE..];
    var node = table._root;
    var produced = 0;
    for (var i = 0u; i < bits && produced < symbols; ++i) {
      var wordOffset = (int)(i >> 5) * 4;
      var bit = (_Byte(code, wordOffset + 3 - (int)((i & 31) >> 3)) >> (7 - (int)(i & 7))) & 1;
      node = bit == 0 ? table._left[node] : table._right[node];
      if (table._IsLeaf(node)) {
        residuals[produced++] = (byte)node;
        node = table._root;
      }
    }
    return HEADER_SIZE + (int)codeBytes;
  }

  // The vendor reads whole words; bytes past the packet read as zero here.
  private static byte _Byte(ReadOnlySpan<byte> data, int index) => index < data.Length ? data[index] : (byte)0;

  /// <summary>Weights as the encoder derives them from the residual counts.</summary>
  internal static byte[] Weights(ReadOnlySpan<byte> residuals) {
    var counts = new int[_LEAVES];
    foreach (var value in residuals)
      ++counts[value];
    var largest = 0;
    foreach (var c in counts)
      largest = Math.Max(largest, c);
    var divisor = largest > 255 ? Math.Max(1, largest / 255) : 1;
    var weights = new byte[_LEAVES];
    for (var i = 0; i < _LEAVES; ++i)
      weights[i] = counts[i] == 0 ? (byte)0 : (byte)Math.Clamp(counts[i] / divisor, 1, 255);
    return weights;
  }

  /// <summary>Writes one plane record. The code bits are padded to a whole word so no bit is lost.</summary>
  internal static void Encode(ReadOnlySpan<byte> residuals, Stream output) {
    var weights = Weights(residuals);
    if (residuals.IsEmpty) {
      // An empty plane still needs a table the vendor decoder can build a tree from: two leaves suffice.
      weights[0] = 1;
      weights[1] = 1;
    }
    var table = new AslcHuffman(weights);
    var lengths = new int[_LEAVES];
    var codes = new System.Collections.BitArray[_LEAVES];
    var path = new System.Collections.BitArray(_NODES);
    table._Assign(table._root, 0, path, lengths, codes);

    var words = new System.Collections.Generic.List<uint>();
    uint word = 0;
    var filled = 0;
    foreach (var value in residuals) {
      var length = lengths[value];
      var bits = codes[value] ?? throw new InvalidOperationException("ASLC Huffman tree lacks a coded symbol.");
      for (var i = 0; i < length; ++i) {
        word = (word << 1) | (bits[i] ? 1u : 0u);
        if (++filled == 32) {
          words.Add(word);
          word = 0;
          filled = 0;
        }
      }
    }
    if (filled != 0)
      words.Add(word << (32 - filled));

    Span<byte> header = stackalloc byte[8];
    BinaryPrimitives.WriteUInt32LittleEndian(header, (uint)residuals.Length);
    BinaryPrimitives.WriteUInt32LittleEndian(header[4..], checked((uint)words.Count * 32));
    output.Write(header);
    output.Write(weights);
    Span<byte> buffer = stackalloc byte[4];
    foreach (var w in words) {
      BinaryPrimitives.WriteUInt32LittleEndian(buffer, w);
      output.Write(buffer);
    }
  }

  private void _Assign(int node, int depth, System.Collections.BitArray path, int[] lengths, System.Collections.BitArray[] codes) {
    if (this._IsLeaf(node)) {
      lengths[node] = depth;
      var copy = new System.Collections.BitArray(depth);
      for (var i = 0; i < depth; ++i)
        copy[i] = path[i];
      codes[node] = copy;
      return;
    }
    path[depth] = false;
    this._Assign(this._left[node], depth + 1, path, lengths, codes);
    path[depth] = true;
    this._Assign(this._right[node], depth + 1, path, lengths, codes);
  }
}
