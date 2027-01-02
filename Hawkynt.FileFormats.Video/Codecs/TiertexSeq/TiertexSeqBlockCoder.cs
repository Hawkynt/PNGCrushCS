using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using static FileFormat.Codecs.TiertexSeq.TiertexSeqBlocks;

namespace FileFormat.Codecs.TiertexSeq;

/// <summary>Chooses the block methods of a picture: the shortest exact ones, or, where those do not fit, the ones that cost the least detail.</summary>
internal sealed class TiertexSeqBlockCoder {

  private const int _MOST_TABLE_COLOURS = 16;

  /// <summary>At this price of a byte every block stays unchanged, since a block's largest possible error is 64 x 3 x 63².</summary>
  private const int _HIGHEST_PRICE = 1 << 20;

  private readonly byte[] _target = new byte[BlockPixels];
  private readonly byte[] _shown = new byte[BlockPixels];

  /// <summary>A way to code one block: what it costs in bytes and in squared distance of its colours.</summary>
  private readonly record struct Choice(int Method, byte[] Data, int Error);

  /// <summary>One block with its exact coding and, once asked for, its coarser ones.</summary>
  private sealed class Block {
    public required Choice Exact;
    public byte[] Target = [];
    public int[] PixelErrors = [];
    public Choice[] Coarser = [];
  }

  /// <summary>Codes <paramref name="target"/> over <paramref name="shown"/> in at most <paramref name="room"/> bytes; <paramref name="colors"/> is the palette for both, 256 x 3 bytes of six bits.</summary>
  internal byte[] Encode(ReadOnlySpan<byte> target, ReadOnlySpan<byte> shown, ReadOnlySpan<byte> colors, int room) {
    ArgumentOutOfRangeException.ThrowIfLessThan(room, MethodBytes);
    var blocks = new Block[Blocks];
    for (var i = 0; i < Blocks; ++i) {
      this._Load(target, shown, i);
      blocks[i] = new() { Exact = this._Exact() };
    }

    if (_LengthOf(blocks.Select(static b => b.Exact)) <= room)
      return _Write([.. blocks.Select(static b => b.Exact)]);

    for (var i = 0; i < Blocks; ++i) {
      this._Load(target, shown, i);
      this._AddCoarser(blocks[i], colors);
    }

    // The lowest price of a byte at which the picture fits.
    var (low, high) = (0, _HIGHEST_PRICE);
    while (high - low > 1) {
      var price = (low + high) / 2;
      if (_LengthOf(blocks.Select(b => _Cheapest(b, price))) <= room)
        high = price;
      else
        low = price;
    }

    return _Write([.. blocks.Select(b => _Cheapest(b, high))]);
  }

  private void _Load(ReadOnlySpan<byte> target, ReadOnlySpan<byte> shown, int block) {
    for (var i = 0; i < BlockPixels; ++i) {
      var at = PixelOf(block, i);
      (this._target[i], this._shown[i]) = (target[at], shown[at]);
    }
  }

  private Choice _Exact() {
    var changed = _PixelsWhere(i => this._target[i] != this._shown[i]);
    if (changed.Length == 0)
      return new(Unchanged, [], 0);

    var best = new Choice(Raw, [.. this._target], 0);
    void Offer(int method, byte[] data) {
      if (data.Length < best.Data.Length)
        best = new(method, data, 0);
    }

    if (2 * changed.Length < BlockPixels)
      Offer(SinglePixels, _SinglePixels(changed, this._target));
    byte[] colors = [.. this._target.Distinct()];
    if (colors.Length <= _MOST_TABLE_COLOURS)
      Offer(Packed, _Table(colors, this._target));
    Offer(Packed, _Runs(RunsByRows, this._target));
    var turned = new byte[BlockPixels];
    for (var i = 0; i < BlockPixels; ++i)
      turned[i] = this._target[Transposed(i)];
    Offer(Packed, _Runs(RunsByColumns, turned));
    return best;
  }

  private void _AddCoarser(Block block, ReadOnlySpan<byte> palette) {
    if (block.Exact.Method == Unchanged)
      return;

    block.Target = [.. this._target];
    block.PixelErrors = new int[BlockPixels];
    for (var i = 0; i < BlockPixels; ++i)
      block.PixelErrors[i] = Distance(palette, this._target[i], palette, this._shown[i]);

    byte[] byUse = [.. this._target.GroupBy(static c => c).OrderByDescending(static g => g.Count()).ThenBy(static g => g.Key).Select(static g => g.Key)];
    var coarser = new List<Choice>();
    for (var count = 1; count <= _MOST_TABLE_COLOURS && count < byUse.Length; count *= 2) {
      var colors = byUse[..count];
      var (drawn, error) = (new byte[BlockPixels], 0);
      for (var i = 0; i < BlockPixels; ++i) {
        var nearest = int.MaxValue;
        foreach (var color in colors)
          if (Distance(palette, this._target[i], palette, color) is var distance && distance < nearest)
            (nearest, drawn[i]) = (distance, color);
        error += nearest;
      }

      coarser.Add(new(Packed, _Table(colors, drawn), error));
    }

    block.Coarser = [.. coarser];
  }

  /// <summary>The choice with the lowest sum of error and bytes at <paramref name="price"/> each.</summary>
  private static Choice _Cheapest(Block block, int price) {
    if (block.Exact.Method == Unchanged)
      return block.Exact;

    var best = block.Exact;
    var lowest = (long)price * best.Data.Length;
    foreach (var choice in block.Coarser)
      if (choice.Error + (long)price * choice.Data.Length is var cost && cost < lowest)
        (best, lowest) = (choice, cost);

    // Single pixels are worth their two bytes where the old colour is further off than those cost.
    var (left, count) = (0L, 0);
    foreach (var error in block.PixelErrors)
      if (error > 2L * price)
        ++count;
      else
        left += error;

    if (left + 2L * price * count >= lowest)
      return best;

    return count == 0
      ? new(Unchanged, [], (int)left)
      : new(SinglePixels, _SinglePixels(_PixelsWhere(i => block.PixelErrors[i] > 2L * price), block.Target), (int)left);
  }

  internal static int Distance(ReadOnlySpan<byte> palette, int color, ReadOnlySpan<byte> otherPalette, int other) {
    var r = palette[3 * color] - otherPalette[3 * other];
    var g = palette[3 * color + 1] - otherPalette[3 * other + 1];
    var b = palette[3 * color + 2] - otherPalette[3 * other + 2];
    return r * r + g * g + b * b;
  }

  private static int[] _PixelsWhere(Func<int, bool> condition) => [.. Enumerable.Range(0, BlockPixels).Where(condition)];

  private static byte[] _SinglePixels(int[] places, byte[] colors) {
    var data = new byte[2 * places.Length];
    for (var i = 0; i < places.Length; ++i)
      (data[2 * i], data[2 * i + 1]) = ((byte)places[i], colors[places[i]]);

    data[^2] |= LastPixel;
    return data;
  }

  private static byte[] _Table(byte[] colors, byte[] pixels) {
    var bits = IndexBits(colors.Length);
    var data = new byte[1 + colors.Length + BlockSize * bits];
    data[0] = (byte)colors.Length;
    colors.CopyTo(data, 1);
    var indices = data.AsSpan(1 + colors.Length);
    for (int i = 0, at = 0; i < BlockPixels; ++i, at += bits) {
      var shifted = Array.IndexOf(colors, pixels[i]) << (at % 8);
      indices[at / 8] |= (byte)shifted;
      if (shifted > byte.MaxValue)
        indices[at / 8 + 1] |= (byte)(shifted >> 8);
    }

    return data;
  }

  /// <summary>The shortest runs for 64 pixels, found from the last pixel backward.</summary>
  private static byte[] _Runs(byte kind, byte[] pixels) {
    Span<int> costs = stackalloc int[BlockPixels + 1]; // in half bytes, as a run's length is one
    Span<int> runs = stackalloc int[BlockPixels];
    costs[BlockPixels] = 0;
    for (var i = BlockPixels - 1; i >= 0; --i) {
      costs[i] = int.MaxValue;
      for (var length = 1; length <= 7 && i + length <= BlockPixels; ++length)
        if (1 + 2 * length + costs[i + length] is var cost && cost < costs[i])
          (costs[i], runs[i]) = (cost, length);
      for (var length = 1; length <= 8 && i + length <= BlockPixels && pixels[i + length - 1] == pixels[i]; ++length)
        if (3 + costs[i + length] is var cost && cost <= costs[i])
          (costs[i], runs[i]) = (cost, -length);
    }

    var lengths = new List<int>();
    var colors = new List<byte>();
    for (var i = 0; i < BlockPixels; i += Math.Abs(lengths[^1])) {
      lengths.Add(runs[i]);
      colors.AddRange(pixels[i..(i + Math.Max(1, runs[i]))]);
    }

    var data = new byte[1 + (lengths.Count + 1) / 2 + colors.Count];
    data[0] = kind;
    for (var i = 0; i < lengths.Count; ++i)
      data[1 + i / 2] |= (byte)((lengths[i] & 15) << (4 * (i % 2)));
    colors.CopyTo(data, 1 + (lengths.Count + 1) / 2);
    return data;
  }

  private static int _LengthOf(IEnumerable<Choice> choices) => MethodBytes + choices.Sum(static c => c.Data.Length);

  private static byte[] _Write(Choice[] choices) {
    using var data = new MemoryStream(_LengthOf(choices));
    var methods = new byte[MethodBytes];
    for (var i = 0; i < choices.Length; ++i)
      methods[i / 4] |= (byte)(choices[i].Method << (2 * (i % 4)));
    data.Write(methods);
    foreach (var choice in choices)
      data.Write(choice.Data);

    return data.ToArray();
  }
}
