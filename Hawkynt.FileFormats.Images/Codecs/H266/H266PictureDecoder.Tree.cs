using System;
using System.IO;
using Ctx = FileFormat.Codecs.H266.H266Contexts;

namespace FileFormat.Codecs.H266;

internal sealed partial class H266PictureDecoder {

  private struct AllowedSplits {
    internal bool Quad, BinaryVertical, BinaryHorizontal, TernaryVertical, TernaryHorizontal;

    internal readonly bool HasMultiType => this.BinaryVertical || this.BinaryHorizontal || this.TernaryVertical || this.TernaryHorizontal;
    internal readonly bool HasAny => this.Quad || this.HasMultiType;
    internal readonly int Vertical => (this.BinaryVertical ? 1 : 0) + (this.TernaryVertical ? 1 : 0);
    internal readonly int Horizontal => (this.BinaryHorizontal ? 1 : 0) + (this.TernaryHorizontal ? 1 : 0);
  }

  /// <summary>A node of the coding tree (clause 7.3.11.4).</summary>
  private readonly record struct TreeNode(int X, int Y, int Width, int Height) {
    internal bool HasLumaGroup { get; init; }
    internal bool HasChromaGroup { get; init; }
    internal int Subdivision { get; init; }
    internal int QuadDepth { get; init; }
    internal int MultiTypeDepth { get; init; }
    internal int DepthOffset { get; init; }
    internal int Part { get; init; }
    internal H266Split ParentSplit { get; init; }
    internal H266Tree Tree { get; init; }
    internal H266ModeType ModeType { get; init; }
  }

  private bool _isFirstQuantizationGroup;
  private bool _hasQpDelta, _hasChromaQpOffset;
  private int _groupX, _groupY;
  private int _qp;
  private readonly int[] _chromaQpOffsets = new int[3];

  private int _LumaGroupDepth => this._slice.IsIntra ? this._header.IntraQpDepth : this._header.InterQpDepth;
  private int _ChromaGroupDepth => this._slice.IsIntra ? this._header.IntraChromaQpDepth : this._header.InterChromaQpDepth;
  private bool _HasDualTree => this._slice.IsIntra && this._sps.HasDualTree;

  private int _CellOf(int x, int y) => (y >> this._minCbLog2) * this._cbStride + (x >> this._minCbLog2);

  private void _FillBlocks<T>(T[] table, T value) {
    var cu = this._cu;
    var at = this._CellOf(cu.X, cu.Y);
    var width = cu.Width >> this._minCbLog2;
    for (var rows = cu.Height >> this._minCbLog2; rows > 0; --rows, at += this._cbStride)
      table.AsSpan(at, width).Fill(value);
  }

  private T _Left<T>(T[] table, int x, int y, T otherwise)
    => this._hasCtbLeft || (x & this._ctbMask) != 0 ? table[this._CellOf(x, y) - 1] : otherwise;

  private T _Above<T>(T[] table, int x, int y, T otherwise)
    => this._hasCtbAbove || (y & this._ctbMask) != 0 ? table[this._CellOf(x, y) - this._cbStride] : otherwise;

  private void _ReadCtb(int column, int row) {
    Array.Clear(this._chromaQpOffsets);
    this._ReadSao(column, row);
    this._ReadAlf(column, row);
    var size = this._sps.CtbSize;
    var x = column << this._ctbLog2;
    var y = row << this._ctbLog2;
    this._scaleX = -1;
    if (this._HasDualTree)
      this._ReadDualTree(x, y, size, 0);
    else
      this._ReadTree(new(x, y, size, size) { HasLumaGroup = true, HasChromaGroup = true });
  }

  // ---- In-loop filter parameters (clauses 7.3.11.2 and 7.3.11.3) ----

  private void _ReadSao(int column, int row) {
    var slice = this._slice;
    if (!slice.HasLumaSao && !slice.HasChromaSao)
      return;

    var cabac = this._cabac;
    var at = row * this._pps.WidthInCtbs + column;
    ref var sao = ref this._sao[at];
    if (this._hasCtbLeft && cabac.Flag(Ctx.SaoMergeFlag)) {
      sao = this._sao[at - 1];
      return;
    }

    if (this._hasCtbAbove && cabac.Flag(Ctx.SaoMergeFlag)) {
      sao = this._sao[at - this._pps.WidthInCtbs];
      return;
    }

    var depth = Math.Min(10, this._bitDepth);
    var limit = (1 << (depth - 5)) - 1;
    for (var i = 0; i < this._chromaCount; ++i) {
      if (!(i == 0 ? slice.HasLumaSao : slice.HasChromaSao))
        continue;

      if (i == 2) {
        sao.Type[2] = sao.Type[1];
        sao.Class[2] = sao.Class[1];
      } else
        sao.Type[i] = (byte)(!cabac.Flag(Ctx.SaoTypeIdx) ? 0 : cabac.Bypass() == 0 ? H266SaoBlock.Band : H266SaoBlock.Edge);

      if (sao.Type[i] == 0)
        continue;

      for (var j = 0; j < 4; ++j)
        sao.Offsets[4 * i + j] = (short)cabac.Unary(0, limit);

      if (sao.Type[i] == H266SaoBlock.Band) {
        for (var j = 0; j < 4; ++j)
          if (sao.Offsets[4 * i + j] != 0 && cabac.Bypass() != 0)
            sao.Offsets[4 * i + j] = (short)-sao.Offsets[4 * i + j];

        sao.Class[i] = (byte)cabac.Bypass(5);
      } else {
        if (i != 2)
          sao.Class[i] = (byte)cabac.Bypass(2);

        sao.Offsets[4 * i + 2] = (short)-sao.Offsets[4 * i + 2];
        sao.Offsets[4 * i + 3] = (short)-sao.Offsets[4 * i + 3];
      }

      for (var j = 0; j < 4; ++j)
        sao.Offsets[4 * i + j] = (short)(sao.Offsets[4 * i + j] << (this._bitDepth - depth));
    }
  }

  private void _ReadAlf(int column, int row) {
    var control = this._slice.Alf;
    var cabac = this._cabac;
    var at = row * this._pps.WidthInCtbs + column;
    ref var alf = ref this._alf[at];
    var left = this._hasCtbLeft ? this._alf[at - 1] : default;
    var above = this._hasCtbAbove ? this._alf[at - this._pps.WidthInCtbs] : default;
    if (control.IsEnabled) {
      if (_IsFiltered(0, left, above)) {
        alf.IsFiltered[0] = true;
        var sets = control.LumaSets.Length;
        alf.LumaSet = (byte)(sets > 0 && cabac.Flag(Ctx.AlfUseApsFlag)
          ? 16 + (sets > 1 ? cabac.TruncatedBinary(sets - 1) : 0)
          : cabac.TruncatedBinary(15));
      }

      for (var i = 1; i < 3; ++i) {
        if (!control.HasChroma[i - 1] || !_IsFiltered(i, left, above))
          continue;

        alf.IsFiltered[i] = true;
        var alternative = 0;
        var limit = this._current.ChromaSet!.ChromaFilters - 1;
        while (alternative < limit && cabac.Flag(Ctx.AlfCtbFilterAltIdx + i - 1))
          ++alternative;

        if (i == 1)
          alf.CbAlternative = (byte)alternative;
        else
          alf.CrAlternative = (byte)alternative;
      }
    }

    if (control.HasCross[0])
      alf.CbCross = (byte)_ReadCross(0, Ctx.AlfCtbCcCbIdc + (left.CbCross != 0 ? 1 : 0) + (above.CbCross != 0 ? 1 : 0));

    if (control.HasCross[1])
      alf.CrCross = (byte)_ReadCross(1, Ctx.AlfCtbCcCrIdc + (left.CrCross != 0 ? 1 : 0) + (above.CrCross != 0 ? 1 : 0));

    return;

    bool _IsFiltered(int component, in H266AlfBlock left, in H266AlfBlock above)
      => cabac.Flag(Ctx.AlfCtbFlag + 3 * component + (left.IsFiltered[component] ? 1 : 0) + (above.IsFiltered[component] ? 1 : 0));

    int _ReadCross(int index, int context)
      => cabac.Flag(context) ? cabac.Unary(1, this._current.CrossSets[index]!.CrossFilters[index]) : 0;
  }

  // ---- Coding tree ----

  private void _EnterGroups(int x, int y, int subdivision, bool hasLuma, bool hasChroma) {
    if (hasLuma && this._pps.HasCuQpDelta && subdivision <= this._LumaGroupDepth) {
      this._hasQpDelta = false;
      this._groupX = x;
      this._groupY = y;
    }

    if (!hasChroma || !this._slice.HasCuChromaQpOffset || subdivision > this._ChromaGroupDepth)
      return;

    this._hasChromaQpOffset = false;
    Array.Clear(this._chromaQpOffsets);
  }

  private void _ReadDualTree(int x, int y, int size, int depth) {
    if (size <= 64) {
      var node = new TreeNode(x, y, size, size) { Subdivision = 2 * depth, QuadDepth = depth };
      this._ReadTree(node with { HasLumaGroup = true, Tree = H266Tree.Luma });
      if (this._chromaCount > 1)
        this._ReadTree(node with { HasChromaGroup = true, Tree = H266Tree.Chroma });

      return;
    }

    this._EnterGroups(x, y, 2 * depth, true, true);
    size >>= 1;
    for (var i = 0; i < 4; ++i) {
      var partX = x + (i & 1) * size;
      var partY = y + (i >> 1) * size;
      if (partX < this._pps.Width && partY < this._pps.Height)
        this._ReadDualTree(partX, partY, size, depth + 1);
    }
  }

  /// <summary>Which ways a block may be split (clause 6.4).</summary>
  private AllowedSplits _FindAllowedSplits(in TreeNode node) {
    var sps = this._sps;
    var isChroma = node.Tree == H266Tree.Chroma;
    var limits = !this._slice.IsIntra ? this._header.Inter : isChroma ? this._header.IntraChroma : this._header.IntraLuma;
    var (width, height) = (node.Width, node.Height);
    var smallestQuad = 1 << limits.MinQtLog2;
    var smallest = 1 << this._minCbLog2;
    var result = new AllowedSplits {
      Quad = node.MultiTypeDepth == 0 && width > smallestQuad,
      BinaryVertical = true,
      BinaryHorizontal = true,
      TernaryVertical = true,
      TernaryHorizontal = true,
    };

    if (isChroma) {
      var chromaWidth = width >> this._shiftX;
      var area = chromaWidth * (height >> this._shiftY);
      if (node.ModeType == H266ModeType.Intra)
        return default;

      if (chromaWidth <= 4) {
        result.BinaryVertical &= chromaWidth != 4;
        result.Quad = false;
      } else if (chromaWidth == 8)
        result.TernaryVertical = false;

      if (area <= 32)
        result.TernaryVertical = result.TernaryHorizontal = false;

      if (area <= 16)
        result.BinaryVertical = result.BinaryHorizontal = false;
    }

    if (node.ModeType == H266ModeType.Inter) {
      if (width * height == 32)
        result.BinaryVertical = result.BinaryHorizontal = false;
      else if (width * height == 64)
        result.TernaryVertical = result.TernaryHorizontal = false;
    }

    result.TernaryVertical &= width > 2 * smallest;
    result.BinaryVertical &= width > smallest;
    result.TernaryHorizontal &= height > 2 * smallest;
    result.BinaryHorizontal &= height > smallest;
    var largest = Math.Max(width, height);
    var isDeepest = node.MultiTypeDepth >= limits.MaxMttDepth + node.DepthOffset;
    if (largest > 1 << limits.MaxBtLog2 || isDeepest)
      result.BinaryVertical = result.BinaryHorizontal = false;

    if (largest > Math.Min(64, 1 << limits.MaxTtLog2) || isDeepest)
      result.TernaryVertical = result.TernaryHorizontal = false;

    var isBelow = node.Y + height > this._pps.Height;
    if (node.X + width > this._pps.Width) {
      result.TernaryVertical = result.TernaryHorizontal = false;
      result.BinaryVertical &= height <= 64;
      if (!isBelow)
        result.BinaryHorizontal = false;
      else if (width > smallestQuad)
        result.BinaryVertical = result.BinaryHorizontal = false;
    }

    if (isBelow) {
      result.BinaryVertical = result.TernaryVertical = result.TernaryHorizontal = false;
      result.BinaryHorizontal &= width <= 64;
    }

    if (node is { MultiTypeDepth: > 0, Part: 1 }) {
      result.BinaryVertical &= node.ParentSplit != H266Split.TernaryVertical;
      result.BinaryHorizontal &= node.ParentSplit != H266Split.TernaryHorizontal;
    }

    result.BinaryVertical &= width > 64 || height <= 64;
    result.BinaryHorizontal &= width <= 64 || height > 64;
    return result;
  }

  private bool _ReadIsSplit(in TreeNode node, in AllowedSplits allowed) {
    var isInside = node.X + node.Width <= this._pps.Width && node.Y + node.Height <= this._pps.Height;
    if (!isInside || !allowed.HasAny)
      return !isInside;

    var tree = node.Tree == H266Tree.Chroma ? 1 : 0;
    var context = (allowed.Vertical + allowed.Horizontal + (allowed.Quad ? 2 : 0) - 1) / 2 * 3;
    if (this._Left(this._cbHeight[tree], node.X, node.Y, (byte)node.Height) < node.Height)
      ++context;

    if (this._Above(this._cbWidth[tree], node.X, node.Y, (byte)node.Width) < node.Width)
      ++context;

    return this._cabac.Flag(Ctx.SplitCuFlag + context);
  }

  private H266Split _ReadSplit(in TreeNode node, in AllowedSplits allowed) {
    var cabac = this._cabac;
    var tree = node.Tree == H266Tree.Chroma ? 1 : 0;
    if (!allowed.HasMultiType)
      return H266Split.Quad;

    if (allowed.Quad) {
      var context = node.QuadDepth >= 2 ? 3 : 0;
      if (this._Left(this._quadDepth[tree], node.X, node.Y, (byte)0) > node.QuadDepth)
        ++context;

      if (this._Above(this._quadDepth[tree], node.X, node.Y, (byte)0) > node.QuadDepth)
        ++context;

      if (cabac.Flag(Ctx.SplitQtFlag + context))
        return H266Split.Quad;
    }

    var vertical = allowed.Vertical;
    var horizontal = allowed.Horizontal;
    bool isVertical;
    if (vertical == 0 || horizontal == 0)
      isVertical = horizontal == 0;
    else {
      var context = vertical > horizontal ? 4 : 3;
      if (vertical == horizontal) {
        var above = this._Above(this._cbWidth[tree], node.X, node.Y, (byte)0);
        var left = this._Left(this._cbHeight[tree], node.X, node.Y, (byte)0);
        context = above == 0 || left == 0 ? 0 : (node.Width / above).CompareTo(node.Height / left) switch {
          0 => 0,
          < 0 => 1,
          _ => 2,
        };
      }

      isVertical = cabac.Flag(Ctx.MttSplitCuVerticalFlag + context);
    }

    var hasBinary = isVertical ? allowed.BinaryVertical : allowed.BinaryHorizontal;
    var hasTernary = isVertical ? allowed.TernaryVertical : allowed.TernaryHorizontal;
    var isBinary = hasBinary && hasTernary
      ? cabac.Flag(Ctx.MttSplitCuBinaryFlag + (isVertical ? 2 : 0) + (node.MultiTypeDepth <= 1 ? 1 : 0))
      : hasBinary;
    return isVertical
      ? isBinary ? H266Split.BinaryVertical : H266Split.TernaryVertical
      : isBinary ? H266Split.BinaryHorizontal : H266Split.TernaryHorizontal;
  }

  /// <summary>Whether blocks of a split get too small for inter prediction or for chroma (clause 7.4.12.4).</summary>
  private H266ModeType _ReadModeType(in TreeNode node, H266Split split) {
    var format = this._sps.ChromaFormat;
    if (this._HasDualTree || node.ModeType != H266ModeType.All || format is 0 or 3)
      return node.ModeType;

    var area = node.Width * node.Height;
    var isBinary = split is H266Split.BinaryHorizontal or H266Split.BinaryVertical;
    var isTernary = split is H266Split.TernaryHorizontal or H266Split.TernaryVertical;
    if ((area == 64 && (split == H266Split.Quad || isTernary)) || (area == 32 && isBinary))
      return H266ModeType.Intra;

    if (!(area == 64 && isBinary && format == 1) && !(area == 128 && isTernary && format == 1)
        && !(node.Width == 8 && split == H266Split.BinaryVertical) && !(node.Width == 16 && split == H266Split.TernaryVertical))
      return H266ModeType.All;

    if (this._slice.IsIntra)
      return H266ModeType.Intra;

    var tree = node.Tree == H266Tree.Chroma ? 1 : 0;
    return this._cabac.Flag(Ctx.NonInterFlag + this._IntraNeighbours(tree, node.X, node.Y)) ? H266ModeType.Intra : H266ModeType.Inter;
  }

  private int _IntraNeighbours(int tree, int x, int y)
    => this._Left(this._modes[tree], x, y, H266CodingMode.Inter) == H266CodingMode.Intra
       || this._Above(this._modes[tree], x, y, H266CodingMode.Inter) == H266CodingMode.Intra ? 1 : 0;

  private void _ReadTree(in TreeNode node) {
    this._EnterGroups(node.X, node.Y, node.Subdivision, node.HasLumaGroup, node.HasChromaGroup);
    var allowed = this._FindAllowedSplits(node);
    if (!this._ReadIsSplit(node, allowed)) {
      this._ReadCodingUnit(node);
      return;
    }

    var split = this._ReadSplit(node, allowed);
    var modeType = this._ReadModeType(node, split);
    if (split != H266Split.Quad && ((node.X | node.Y) & 31) == 0 && node.MultiTypeDepth <= 1)
      this._largeSplits[node.MultiTypeDepth][(node.Y >> 5) * this._stride32 + (node.X >> 5)] = split;

    this._ReadParts(node with { ModeType = modeType, Tree = modeType == H266ModeType.Intra ? H266Tree.Luma : node.Tree }, split);
    if (node.ModeType == H266ModeType.All && modeType == H266ModeType.Intra)
      this._ReadTree(node with {
        HasLumaGroup = false,
        DepthOffset = 0,
        Part = 0,
        ParentSplit = split,
        Tree = H266Tree.Chroma,
        ModeType = modeType,
      });
  }

  private void _ReadParts(in TreeNode node, H266Split split) {
    var (x, y, width, height) = (node.X, node.Y, node.Width, node.Height);
    if (split == H266Split.Quad) {
      for (var i = 0; i < 4; ++i) {
        var partX = x + (i & 1) * (width >> 1);
        var partY = y + (i >> 1) * (height >> 1);
        if (partX < this._pps.Width && partY < this._pps.Height)
          this._ReadTree(node with {
            X = partX,
            Y = partY,
            Width = width >> 1,
            Height = height >> 1,
            Subdivision = node.Subdivision + 2,
            QuadDepth = node.QuadDepth + 1,
            MultiTypeDepth = 0,
            DepthOffset = 0,
            Part = i,
            ParentSplit = split,
          });
      }

      return;
    }

    var part = node with { MultiTypeDepth = node.MultiTypeDepth + 1, ParentSplit = split };
    switch (split) {
      case H266Split.BinaryVertical:
        part = part with {
          Width = width >> 1,
          Subdivision = node.Subdivision + 1,
          DepthOffset = node.DepthOffset + (x + width > this._pps.Width ? 1 : 0),
        };
        this._ReadTree(part with { Part = 0 });
        if (x + (width >> 1) < this._pps.Width)
          this._ReadTree(part with { X = x + (width >> 1), Part = 1 });

        return;
      case H266Split.BinaryHorizontal:
        part = part with {
          Height = height >> 1,
          Subdivision = node.Subdivision + 1,
          DepthOffset = node.DepthOffset + (y + height > this._pps.Height ? 1 : 0),
        };
        this._ReadTree(part with { Part = 0 });
        if (y + (height >> 1) < this._pps.Height)
          this._ReadTree(part with { Y = y + (height >> 1), Part = 1 });

        return;
    }

    var outer = node.Subdivision + 2;
    part = part with {
      HasLumaGroup = node.HasLumaGroup && outer <= this._LumaGroupDepth,
      HasChromaGroup = node.HasChromaGroup && outer <= this._ChromaGroupDepth,
    };
    if (split == H266Split.TernaryVertical) {
      this._ReadTree(part with { Width = width >> 2, Subdivision = outer, Part = 0 });
      this._ReadTree(part with { X = x + (width >> 2), Width = width >> 1, Subdivision = outer - 1, Part = 1 });
      this._ReadTree(part with { X = x + 3 * (width >> 2), Width = width >> 2, Subdivision = outer, Part = 2 });
    } else {
      this._ReadTree(part with { Height = height >> 2, Subdivision = outer, Part = 0 });
      this._ReadTree(part with { Y = y + (height >> 2), Height = height >> 1, Subdivision = outer - 1, Part = 1 });
      this._ReadTree(part with { Y = y + 3 * (height >> 2), Height = height >> 2, Subdivision = outer, Part = 2 });
    }
  }
}
