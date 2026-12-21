using System;
using System.Collections.Generic;
using System.IO;

namespace FileFormat.Fuif.Codec;

/// <summary>A node of a MANIAC context tree: a leaf, or a test "property &gt; split" with two children.</summary>
internal struct FuifTreeNode {
  public int Property; // -1 for a leaf
  public int SplitValue;
  public int Child;    // first child (the "greater" branch); for a leaf, its leaf index
}

/// <summary>
/// MANIAC: context trees over pixel properties choose which adaptive chances code each residual.
/// Holds the tree coding, the property computation and the predictors.
/// </summary>
/// <remarks>Converted from FUIF's maniac/compound.h, compound_enc.h and encoding/context_predict.h (Jon Sneyers, Pieter Wuille; MIT).</remarks>
internal static class FuifManiac {

  public const int NonReferenceProperties = 13;
  public const int MaxTreeNodes = 1 << 16;

  /// <summary>Chance adaptation of the tree coder and of the pixel coder in FUIF's default settings.</summary>
  public static readonly FuifChanceTable TreeTable = new(2, 0xFFFFFFFF / 19);
  public static readonly FuifChanceTable PixelTable = new(6, 0x0d000000);

  public static int SignedLog(int x) => x == 0 ? 0 : x > 0 ? 32 - int.LeadingZeroCount(x) : -(32 - int.LeadingZeroCount(-x));

  /// <summary>FUIF's CLAMP: below the low bound gives it, otherwise above the high bound gives that.</summary>
  private static int _Clamp(int x, int low, int high) => x < low ? low : x > high ? high : x;

  public static int Median3(int a, int b, int c) => a < b ? (b < c ? b : a < c ? c : a) : (a < c ? a : b < c ? c : b);

  // ---- Tree coding ----

  private sealed class TreeCoders {
    public readonly FuifSymbolChances Property = new(1024);
    public readonly FuifSymbolChances Count = new(1024);
    public readonly FuifSymbolChances Split = new(1024);
  }

  private static int _ReadInt2(FuifRangeDecoder rac, FuifSymbolChances ctx, int min, int max) {
    if (min > 0)
      return FuifSymbolCoder.Read(rac, TreeTable, ctx, 0, max - min) + min;

    if (max < 0)
      return FuifSymbolCoder.Read(rac, TreeTable, ctx, min - max, 0) + max;

    return FuifSymbolCoder.Read(rac, TreeTable, ctx, min, max);
  }

  private static void _WriteInt2(FuifRangeEncoder rac, FuifSymbolChances ctx, int min, int max, int value) {
    if (min > 0)
      FuifSymbolCoder.Write(rac, TreeTable, ctx, 0, max - min, value - min);
    else if (max < 0)
      FuifSymbolCoder.Write(rac, TreeTable, ctx, min - max, 0, value - max);
    else
      FuifSymbolCoder.Write(rac, TreeTable, ctx, min, max, value);
  }

  public static List<FuifTreeNode> ReadTree(FuifRangeDecoder rac, (int Min, int Max)[] ranges) {
    var coders = new TreeCoders();
    var tree = new List<FuifTreeNode> { new() { Property = -1 } };
    var subrange = ((int Min, int Max)[])ranges.Clone();
    var pending = new Stack<(int Node, int Property, int OldMin, int OldMax, int Stage)>();

    // Depth-first: node, then the "greater" subtree, then the "less or equal" one, as written.
    void Read(int pos) {
      var p = _ReadInt2(rac, coders.Property, 0, ranges.Length) - 1;
      var node = tree[pos];
      node.Property = p;
      if (p == -1) {
        tree[pos] = node;
        return;
      }

      var (oldMin, oldMax) = subrange[p];
      if (oldMin >= oldMax)
        throw new InvalidDataException("FUIF context tree is invalid.");

      node.SplitValue = _ReadInt2(rac, coders.Split, oldMin, oldMax - 1);
      node.Child = tree.Count;
      tree[pos] = node;
      if (tree.Count + 2 > MaxTreeNodes)
        throw new InvalidDataException("FUIF context tree is too large.");

      tree.Add(new() { Property = -1 });
      tree.Add(new() { Property = -1 });
      pending.Push((pos, p, oldMin, oldMax, 0));
    }

    Read(0);
    while (pending.Count > 0) {
      var (pos, p, oldMin, oldMax, stage) = pending.Pop();
      var node = tree[pos];
      switch (stage) {
        case 0:
          subrange[p].Min = node.SplitValue + 1;
          pending.Push((pos, p, oldMin, oldMax, 1));
          Read(node.Child);
          break;
        case 1:
          subrange[p].Min = oldMin;
          subrange[p].Max = node.SplitValue;
          pending.Push((pos, p, oldMin, oldMax, 2));
          Read(node.Child + 1);
          break;
        default:
          subrange[p].Max = oldMax;
          break;
      }
    }

    return tree;
  }

  /// <summary>Writes a tree that is a single leaf: every pixel of the group shares one context.</summary>
  public static void WriteSingleLeafTree(FuifRangeEncoder rac, int propertyCount) {
    var coders = new TreeCoders();
    _WriteInt2(rac, coders.Property, 0, propertyCount, 0);
  }

  /// <summary>Numbers the leaves in node order and returns how many there are.</summary>
  public static int NumberLeaves(List<FuifTreeNode> tree) {
    var leaves = 0;
    for (var i = 0; i < tree.Count; ++i)
      if (tree[i].Property == -1) {
        var n = tree[i];
        n.Child = leaves++;
        tree[i] = n;
      }

    return leaves;
  }

  public static int FindLeaf(List<FuifTreeNode> tree, int[] properties) {
    var pos = 0;
    while (true) {
      var n = tree[pos];
      if (n.Property == -1)
        return n.Child;

      pos = properties[n.Property] > n.SplitValue ? n.Child : n.Child + 1;
    }
  }

  // ---- Properties ----

  /// <summary>The property ranges of a channel group: references to earlier channels, then the 13 local ones.</summary>
  public static (int Min, int Max)[] PropertyRanges(FuifImage image, int begin, int end, int maxProperties) {
    var ranges = new List<(int, int)>();
    var offset = 0;
    for (var j = begin - 1; j >= 0 && offset < maxProperties; --j) {
      var ch = image.Channels[j];
      if (ch.MinValue == ch.MaxValue || ch.HShift < 0)
        continue;

      var min = Math.Min(ch.MinValue, 0);
      var max = Math.Max(ch.MaxValue, 0);
      ranges.Add((0, Math.Abs(max > -min ? max : min)));
      ++offset;
      ranges.Add((SignedLog(min), SignedLog(max)));
      ++offset;
    }

    int minv = short.MaxValue, maxv = -short.MaxValue, maxh = 0, maxw = 0;
    for (var j = begin; j <= end; ++j) {
      var ch = image.Channels[j];
      minv = Math.Min(minv, ch.MinValue);
      maxv = Math.Max(maxv, ch.MaxValue);
      maxh = Math.Max(maxh, ch.Height);
      maxw = Math.Max(maxw, ch.Width);
    }

    minv = Math.Min(minv, 0);
    maxv = Math.Max(maxv, 0);
    var amax = Math.Max(Math.Abs(minv), Math.Abs(maxv));
    ranges.Add((0, amax));
    ranges.Add((0, amax));
    ranges.Add((SignedLog(minv), SignedLog(maxv)));
    ranges.Add((SignedLog(minv), SignedLog(maxv)));
    ranges.Add((0, maxh - 1));
    ranges.Add((0, maxw - 1));
    ranges.Add((minv + minv - maxv, maxv + maxv - minv));
    ranges.Add((minv + minv - maxv, maxv + maxv - minv));
    for (var i = 0; i < 5; ++i)
      ranges.Add((SignedLog(minv - maxv), SignedLog(maxv - minv)));

    return [.. ranges];
  }

  /// <summary>Fills the reference properties of row <paramref name="y"/>: magnitude and signed log of co-located pels of earlier channels.</summary>
  public static void PrecomputeReferences(FuifChannel ch, int y, FuifImage image, int begin, int maxProperties, int[,] references) {
    var offset = 0;
    var oy = y << ch.VShift;
    for (var j = begin - 1; j >= 0 && offset < maxProperties; --j) {
      var rch = image.Channels[j];
      if (rch.MinValue == rch.MaxValue || rch.HShift < 0)
        continue;

      var ry = Math.Min(oy >> rch.VShift, rch.Height - 1);
      void Put(int x, int v) {
        references[x, offset] = Math.Abs(v);
        references[x, offset + 1] = SignedLog(v);
      }

      if (ch.HShift == rch.HShift && ch.Width <= rch.Width)
        for (var x = 0; x < ch.Width; ++x)
          Put(x, rch.Data[ry * rch.Width + x]);
      else if (ch.HShift < rch.HShift) {
        var step = (1 << rch.HShift) >> ch.HShift;
        int x = 0, rx = 0;
        for (; rx < rch.Width - 1; ++rx) {
          int v = rch.Data[ry * rch.Width + rx];
          for (var s = 0; s < step && x < ch.Width; ++s, ++x)
            Put(x, v);
        }

        int last = rch.Data[ry * rch.Width + rx];
        for (; x < ch.Width; ++x)
          Put(x, last);
      } else
        for (var x = 0; x < ch.Width; ++x) {
          var rx = Math.Min((x << ch.HShift) >> rch.HShift, rch.Width - 1);
          Put(x, rch.Data[ry * rch.Width + rx]);
        }

      offset += 2;
    }
  }

  /// <summary>Computes the 13 local properties after <paramref name="offset"/> and returns the prediction.</summary>
  public static int Predict(int[] p, FuifChannel ch, int x, int y, int predictor, int offset) {
    var data = ch.Data;
    var w = ch.Width;
    int zero = ch.Zero;
    int left = x != 0 ? data[y * w + x - 1] : zero;
    int top = y != 0 ? data[(y - 1) * w + x] : zero;
    var topLeft = x != 0 && y != 0 ? data[(y - 1) * w + x - 1] : left;
    var topRight = x + 1 < w && y != 0 ? data[(y - 1) * w + x + 1] : top;
    var leftLeft = x > 1 ? data[y * w + x - 2] : left;
    var topTop = y > 1 ? data[(y - 2) * w + x] : top;

    p[offset++] = Math.Abs(top);
    p[offset++] = Math.Abs(left);
    p[offset++] = SignedLog(top);
    p[offset++] = SignedLog(left);
    p[offset++] = y;
    p[offset++] = x;
    p[offset++] = left + top - topLeft;
    p[offset++] = topLeft + topRight - top;
    p[offset++] = SignedLog(left - topLeft);
    p[offset++] = SignedLog(topLeft - top);
    p[offset++] = SignedLog(top - topRight);
    p[offset++] = SignedLog(top - topTop);
    p[offset] = SignedLog(left - leftLeft);

    return predictor switch {
      0 => zero,
      1 => (short)((left + top) / 2),
      3 => left,
      4 => top,
      5 => (short)((left + topLeft + top + topRight) / 4),
      6 => (short)_Clamp(left + top - topLeft, ch.MinValue, ch.MaxValue),
      _ => Median3((short)(left + top - topLeft), left, top),
    };
  }
}
