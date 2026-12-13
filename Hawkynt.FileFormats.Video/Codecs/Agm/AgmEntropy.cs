using System;
using System.Collections.Generic;
using System.IO;

namespace FileFormat.Codecs;

internal ref struct AgmBits {
  private readonly ReadOnlySpan<byte> _data;
  private long _position;

  internal AgmBits(ReadOnlySpan<byte> data) {
    this._data = data;
    this._position = 0;
  }
  internal long Remaining => (long)this._data.Length * 8 - this._position;
  internal int BytesThroughNextBoundary => checked((int)(this._position / 8 + 1));

  internal uint Peek(int count) {
    var value = 0u;
    var available = (int)Math.Min(count, this.Remaining);
    for (var i = 0; i < available; ++i) {
      var bit = this._position + i;
      value |= (uint)((this._data[(int)(bit / 8)] >> (int)(bit & 7)) & 1) << i;
    }
    return value;
  }

  internal uint Read(int count) {
    if (this.Remaining < count)
      throw new InvalidDataException("Truncated AGM bitstream.");
    var value = this.Peek(count);
    this._position += count;
    return value;
  }
}

internal static class AgmEntropy {
  // A leaf is a byte symbol; a branch is an index >= 256. -1 is an unused edge.
  private sealed class Branch {
    internal readonly int[] Children = [-1, -1];
  }

  internal static byte[] Expand(ReadOnlySpan<byte> data, int maximum) {
    var bits = new AgmBits(data);
    var size = bits.Read(32);
    if (size > maximum)
      throw new InvalidDataException("Excessive AGM Huffman output size.");

    var indexed = bits.Read(1) != 0;
    var width = 4 + (int)bits.Read(1);
    var lengths = new int[256];
    if (indexed) {
      var count = (int)bits.Read(3) + 1;
      Span<int> codebook = stackalloc int[8];
      codebook.Clear();
      for (var i = 0; i < count; ++i)
        codebook[i] = (int)bits.Read(width);
      for (var i = 0; i < lengths.Length; ++i)
        lengths[i] = codebook[(int)bits.Read(3)];
    } else {
      for (var i = 0; i < lengths.Length; ++i)
        lengths[i] = (int)bits.Read(width);
    }

    var nodes = new List<Branch> { new() };
    var parents = new List<int> { 256 };
    var remaining = 0;
    foreach (var length in lengths)
      if (length != 0)
        ++remaining;
    if (remaining == 0 && size != 0)
      throw new InvalidDataException("Empty AGM Huffman tree.");

    for (var depth = 1; depth <= 31 && remaining > 0; ++depth) {
      var slots = new List<(int Parent, int Edge)>();
      for (var i = parents.Count - 1; i >= 0; --i) {
        slots.Add((parents[i], 0));
        slots.Add((parents[i], 1));
      }
      var position = 0;
      for (var symbol = 0; symbol < 256; ++symbol) {
        if (lengths[symbol] != depth)
          continue;
        if (position == slots.Count)
          throw new InvalidDataException("Oversubscribed AGM Huffman tree.");
        var (parent, edge) = slots[position++];
        nodes[parent - 256].Children[edge] = symbol;
        --remaining;
      }
      parents.Clear();
      if (remaining == 0)
        break;
      // The reference tree allocates at most 255 internal nodes in addition to its root.
      while (position < slots.Count) {
        if (nodes.Count >= 256)
          throw new InvalidDataException("Invalid AGM Huffman tree depth.");
        var (parent, edge) = slots[position++];
        var child = 256 + nodes.Count;
        nodes[parent - 256].Children[edge] = child;
        nodes.Add(new());
        parents.Add(child);
      }
    }
    if (remaining != 0)
      throw new InvalidDataException("Incomplete AGM Huffman tree.");

    var output = new byte[(int)size];
    for (var i = 0; i < output.Length; ++i) {
      var node = 256;
      while (node >= 256) {
        node = nodes[node - 256].Children[(int)bits.Read(1)];
        if (node < 0)
          throw new InvalidDataException("Invalid AGM Huffman symbol.");
      }
      output[i] = (byte)node;
    }
    return output;
  }

  // A skip belongs to the following positions; the code itself always occupies one position.
  internal static int Coefficient(ref AgmBits bits, bool coefficientMajor, ref int skip, ref bool mapped) {
    if (skip > 0) {
      --skip;
      return 0;
    }
    var prefix = bits.Peek(4);
    if ((prefix & 3) != 0) {
      var (length, prefixLength) = prefix switch {
        1 or 9 => (1, 3),
        5 or 13 => (2, 3),
        2 => (3, 4),
        6 => (4, 4),
        10 => (5, 4),
        14 => (6, 4),
        3 => (7, 4),
        7 => (8, 4),
        11 => (9, 4),
        15 => (10 + (int)(bits.Peek(5) >> 4), 5),
        _ => throw new InvalidDataException("Invalid AGM coefficient prefix."),
      };
      bits.Read(prefixLength);
      var value = (int)bits.Read(length);
      var midpoint = 1 << (length - 1);
      mapped = true;
      return value < midpoint ? -(midpoint + value) : value;
    }

    var longSkip = bits.Read(3) == 4;
    if (!coefficientMajor)
      skip = (int)bits.Read(longSkip ? 10 : 4);
    else if (longSkip) {
      var code = (int)bits.Read(4);
      skip = code switch {
        0 => (int)bits.Read(10),
        1 => (int)bits.Read(16),
        _ => code,
      };
    }
    return 0;
  }
}
