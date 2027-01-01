using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace FileFormat.Ecw;

/// <summary>Packs the coefficients of one subband in one tile.</summary>
internal static class EcwStreamEncoder {

  private static readonly EcwEncoding[] _Candidates = [EcwEncoding.Prefix, EcwEncoding.Arithmetic, EcwEncoding.ArithmeticDeltas, EcwEncoding.ZeroRuns, EcwEncoding.Raw];

  /// <summary>Packs coefficients in the way that takes the fewest bytes.</summary>
  public static byte[] Encode(ReadOnlySpan<short> coefficients) {
    if (coefficients.IndexOfAnyExcept((short)0) < 0)
      return [(byte)EcwEncoding.Empty];

    byte[]? best = null;
    foreach (var encoding in _Candidates)
      if (TryEncode(coefficients, encoding) is { } packed && (best == null || packed.Length < best.Length))
        best = packed;

    return best!;
  }

  /// <summary>Packs coefficients in one way, or returns <c>null</c> where that way cannot hold them.</summary>
  public static byte[]? TryEncode(ReadOnlySpan<short> coefficients, EcwEncoding encoding) => encoding switch {
    EcwEncoding.Empty => coefficients.IndexOfAnyExcept((short)0) < 0 ? [(byte)encoding] : null,
    EcwEncoding.Raw => _WithWords(encoding, coefficients),
    EcwEncoding.ZeroRuns => _ToWords(coefficients) is { } words ? _WithWords(encoding, CollectionsMarshal.AsSpan(words)) : null,
    EcwEncoding.Prefix => _ToWords(coefficients) is { } words ? _Prefix(words) : null,
    EcwEncoding.Arithmetic => _Arithmetic(coefficients),
    EcwEncoding.ArithmeticDeltas => _ArithmeticDeltas(coefficients),
    _ => null,
  };

  private static byte[] _WithWords(EcwEncoding encoding, ReadOnlySpan<short> words) {
    var result = new byte[1 + 2 * words.Length];
    result[0] = (byte)encoding;
    for (var i = 0; i < words.Length; ++i)
      BinaryPrimitives.WriteInt16LittleEndian(result.AsSpan(1 + 2 * i), words[i]);

    return result;
  }

  private static List<short>? _ToWords(ReadOnlySpan<short> coefficients) {
    List<short> words = [];
    for (var i = 0; i < coefficients.Length;) {
      int coefficient = coefficients[i];
      if (coefficient != 0) {
        if (Math.Abs(coefficient) > EcwWord.LargestMagnitude)
          return null;

        words.Add((short)EcwWord.FromCoefficient(coefficient));
        ++i;
        continue;
      }

      var rest = coefficients.Slice(i, Math.Min(EcwWord.LongestRun, coefficients.Length - i));
      var zeros = rest.IndexOfAnyExcept((short)0);
      if (zeros < 0)
        zeros = rest.Length;

      words.Add((short)(EcwWord.ZeroRun | zeros));
      i += zeros;
    }

    return words;
  }

  private static byte[]? _Prefix(List<short> words) {
    Dictionary<short, int> counts = [];
    foreach (var word in words)
      ++CollectionsMarshal.GetValueRefOrAddDefault(counts, word, out _);

    var nodeCount = 2 * counts.Count - 1;
    if (nodeCount > ushort.MaxValue)
      return null;

    // Join the two rarest nodes until one is left; the running number makes the code the same on every run.
    List<(int Word, int First, int Second)> nodes = [];
    PriorityQueue<int, (int Count, int Node)> queue = new();
    foreach (var (word, count) in counts) {
      queue.Enqueue(nodes.Count, (count, nodes.Count));
      nodes.Add(((ushort)word, -1, -1));
    }

    while (queue.Count > 1) {
      queue.TryDequeue(out var first, out var firstPriority);
      queue.TryDequeue(out var second, out var secondPriority);
      queue.Enqueue(nodes.Count, (firstPriority.Count + secondPriority.Count, nodes.Count));
      nodes.Add((0, first, second));
    }

    List<byte> result = [(byte)EcwEncoding.Prefix, (byte)nodeCount, (byte)(nodeCount >> 8)];
    Dictionary<short, (ulong Bits, int Length)> codes = [];
    Stack<(int Node, ulong Bits, int Length)> open = [];
    open.Push((queue.Dequeue(), 0, 0));
    while (open.TryPop(out var current)) {
      var (word, first, second) = nodes[current.Node];
      if (first < 0) {
        codes[(short)word] = (current.Bits, current.Length);
        var leaf = EcwWord.ToShortLeaf(word);
        if (leaf != 0)
          result.Add((byte)leaf);
        else
          result.AddRange([EcwWord.LongLeaf, (byte)word, (byte)(word >> 8)]);
        continue;
      }

      result.Add(0);
      open.Push((second, current.Bits | 1UL << current.Length, current.Length + 1));
      open.Push((first, current.Bits, current.Length + 1));
    }

    var pending = 0;
    var pendingCount = 0;
    foreach (var word in words) {
      var (bits, length) = codes[word];
      for (; length > 0; --length, bits >>= 1) {
        pending |= (int)(bits & 1) << pendingCount;
        if (++pendingCount < 8)
          continue;

        result.Add((byte)pending);
        pending = pendingCount = 0;
      }
    }

    if (pendingCount > 0)
      result.Add((byte)pending);

    return [.. result];
  }

  private static byte[] _Arithmetic(ReadOnlySpan<short> coefficients) {
    EcwArithmeticCoder coder = new(EcwEncoding.Arithmetic);
    foreach (var coefficient in coefficients) {
      coder.Add((byte)coefficient);
      coder.Add((byte)(coefficient >> 8));
    }

    return coder.Finish();
  }

  private static byte[]? _ArithmeticDeltas(ReadOnlySpan<short> coefficients) {
    var value = coefficients[0];
    foreach (var coefficient in coefficients) {
      if (coefficient - value is < sbyte.MinValue or > sbyte.MaxValue)
        return null;

      value = coefficient;
    }

    value = coefficients[0];
    EcwArithmeticCoder coder = new(EcwEncoding.ArithmeticDeltas);
    coder.Add((byte)(value >> 8));
    coder.Add((byte)value);
    foreach (var coefficient in coefficients) {
      coder.Add((byte)(coefficient - value));
      value = coefficient;
    }

    return coder.Finish();
  }
}
