using System;
using System.Runtime.CompilerServices;

namespace FileFormat.Codecs.H266;

internal enum H266CodingMode : byte {
  Inter,
  Intra,
  BlockCopy,
  Palette,
}

/// <summary>Which components a coding tree carries.</summary>
internal enum H266Tree : byte {
  Single,
  Luma,
  Chroma,
}

/// <summary>What the blocks of a coding tree may be predicted from.</summary>
internal enum H266ModeType : byte {
  All,
  Inter,
  Intra,
}

internal enum H266Split : byte {
  None,
  TernaryHorizontal,
  BinaryHorizontal,
  TernaryVertical,
  BinaryVertical,
  Quad,
}

/// <summary>What later blocks and the deblocking filter have to know of a block; the affine model takes the bits from 5 on.</summary>
[Flags]
internal enum H266BlockFlags : byte {
  None = 0,
  Subblock = 1,
  Skip = 2,
  Combined = 4,
  LumaBdpcm = 8,
  ChromaBdpcm = 16,
}

/// <summary>What the deblocking filter has to know of a transform block.</summary>
[Flags]
internal enum H266TransformFlags : byte {
  None = 0,
  IsWide8 = 1,
  IsHigh8 = 2,
  IsWide32 = 4,
  IsHigh32 = 8,
  HasLuma = 16,
  HasCb = 32,
  HasCr = 64,
  IsJoint = 128,
}

internal static class H266BlockFlagsExtensions {
  internal const int ModelShift = 5;

  internal static int Model(this H266BlockFlags flags) => (int)flags >> ModelShift;
}

internal static class H266IntraMode {
  internal const int Planar = 0;
  internal const int Dc = 1;
  internal const int Horizontal = 18;
  internal const int Diagonal = 34;
  internal const int Vertical = 50;
  internal const int VerticalDiagonal = 66;
  internal const int CrossComponent = 81;
  internal const int CrossComponentLeft = 82;
  internal const int CrossComponentTop = 83;
}

[InlineArray(3)]
internal struct H266ComponentFlags {
  private bool _first;
}

/// <summary>The motion a block carries in the bitstream.</summary>
internal struct H266MotionInfo {
  /// <summary>0 for a shift, 1 for four and 2 for six affine parameters.</summary>
  internal byte Model;
  internal byte Prediction;
  internal byte Weight;
  internal bool IsHalfPel;
  internal H266ReferencePair Reference;
  internal H266ControlPoints Points;
}

internal sealed class H266TransformBlock {
  internal int X, Y;

  /// <summary>Not always powers of two: the part without coefficients of a subblock transform may be three quarters of the block.</summary>
  internal int Width, Height;
  internal int Log2Width, Log2Height;
  internal int Component;

  /// <summary>Where the coefficients, later the residual samples, start.</summary>
  internal int Offset;
  internal bool HasCoefficients, IsSkipped;

  /// <summary>The corner of the area that holds coefficients.</summary>
  internal int LastX, LastY;
}

internal sealed class H266TransformUnit {
  internal int X, Y, Width, Height;
  internal bool IsJoint;
  internal H266ComponentFlags IsCoded;
  internal int BlockCount;
  internal readonly H266TransformBlock[] Blocks = [new(), new(), new()];

  internal bool HasLuma => this.BlockCount > 0 && this.Blocks[0].Component == 0;
  internal bool HasChroma => this.BlockCount > 0 && this.Blocks[this.BlockCount - 1].Component > 0;
}

/// <summary>The block being decoded; one instance serves all blocks of a picture in turn.</summary>
internal sealed class H266CodingUnit {
  internal int X, Y, Width, Height;
  internal H266Tree Tree;
  internal H266CodingMode Mode;
  internal bool IsSkipped, IsCoded, IsColourTransformed;

  // Intra prediction.
  internal int LumaMode, ChromaMode;
  internal bool IsMatrix, IsMatrixForChroma;
  internal int ReferenceLine;

  /// <summary>0 for none, 1 for rows and 2 for columns.</summary>
  internal int SubpartitionSplit;
  internal int SubpartitionCount;
  internal H266ComponentFlags IsBdpcm;

  // Transforms.
  internal int SecondaryTransform, MultipleTransform;
  internal H266ComponentFlags HasSecondaryTransform;
  internal bool HasSubblockTransform, IsSubblockTransformHorizontal, IsSubblockTransformLast;

  /// <summary>The quantisers of luma, Cb, Cr and the joint residual.</summary>
  internal readonly int[] Qp = new int[4];

  // Inter prediction.
  internal bool IsMerged, IsSubblockMerged, IsAffine, IsCombined, IsGeometric, HasMergeDifference, IsSymmetric;
  internal bool HasRefinedVectors, HasOpticalFlow;
  internal int PartsX, PartsY;
  internal int GeometricPartition;
  internal readonly H266Motion[] GeometricMotion = new H266Motion[2];
  internal H266MotionInfo Info;
  internal readonly bool[] HasRefinement = new bool[2];
  internal readonly int[][] RefinementX = [new int[16], new int[16]];
  internal readonly int[][] RefinementY = [new int[16], new int[16]];

  internal H266TransformUnit[] Units = [new(), new(), new(), new()];
  internal int UnitCount;

  internal bool HasLuma => this.Tree != H266Tree.Chroma;

  internal void Reset(int x, int y, int width, int height, H266Tree tree) {
    this.X = x;
    this.Y = y;
    this.Width = width;
    this.Height = height;
    this.Tree = tree;
    this.Mode = H266CodingMode.Intra;
    this.IsSkipped = this.IsColourTransformed = false;
    this.IsCoded = true;
    this.LumaMode = this.ChromaMode = 0;
    this.IsMatrix = this.IsMatrixForChroma = false;
    this.ReferenceLine = this.SubpartitionSplit = 0;
    this.SubpartitionCount = 1;
    this.IsBdpcm = default;
    this.SecondaryTransform = this.MultipleTransform = 0;
    this.HasSecondaryTransform = default;
    this.HasSubblockTransform = this.IsSubblockTransformHorizontal = this.IsSubblockTransformLast = false;
    this.IsMerged = this.IsSubblockMerged = this.IsAffine = this.IsCombined = this.IsGeometric = false;
    this.HasMergeDifference = this.IsSymmetric = this.HasRefinedVectors = this.HasOpticalFlow = false;
    this.PartsX = this.PartsY = 1;
    this.Info = default;
    this.UnitCount = 0;
  }

  internal H266TransformUnit AddUnit(int x, int y, int width, int height) {
    if (this.UnitCount == this.Units.Length) {
      Array.Resize(ref this.Units, 2 * this.UnitCount);
      for (var i = this.UnitCount; i < this.Units.Length; ++i)
        this.Units[i] = new();
    }

    var unit = this.Units[this.UnitCount++];
    unit.X = x;
    unit.Y = y;
    unit.Width = width;
    unit.Height = height;
    unit.IsJoint = false;
    unit.IsCoded = default;
    unit.BlockCount = 0;
    return unit;
  }
}
