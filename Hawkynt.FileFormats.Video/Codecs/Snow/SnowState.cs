using System;

namespace FileFormat.Codecs.Snow;

/// <summary>One prediction block: a motion vector into a reference, or a flat intra colour.</summary>
/// <remarks>
/// FFmpeg's <c>BlockNode</c>. The field widths are part of the format: a motion vector is held in 16
/// bits and a colour in 8, so a delta that leaves their range wraps rather than saturates, in the
/// prediction of the next block as much as in this one.
/// </remarks>
internal struct SnowBlockNode {
  internal short Mx;
  internal short My;
  internal byte Ref;
  internal byte Color0;
  internal byte Color1;
  internal byte Color2;
  internal byte Type;
  internal byte Level;

  internal const byte Intra = 1;

  /// <summary>The block that stands in for a neighbour outside the picture.</summary>
  internal static SnowBlockNode Null => new() { Color0 = 128, Color1 = 128, Color2 = 128 };

  internal readonly byte Color(int plane) => plane switch { 0 => this.Color0, 1 => this.Color1, _ => this.Color2 };

  /// <summary>Whether two blocks predict the same pixels (FFmpeg's <c>same_block</c>).</summary>
  internal static bool Same(in SnowBlockNode a, in SnowBlockNode b) {
    if ((a.Type & Intra) != 0 && (b.Type & Intra) != 0)
      return a.Color0 == b.Color0 && a.Color1 == b.Color1 && a.Color2 == b.Color2;

    return a.Mx == b.Mx && a.My == b.My && a.Ref == b.Ref && ((a.Type ^ b.Type) & Intra) == 0;
  }
}

/// <summary>A decoded picture: one 8-bit plane per component, each its own width by height.</summary>
internal sealed class SnowPicture {
  internal required byte[][] Planes { get; init; }
  internal required int[] Widths { get; init; }
  internal required int[] Heights { get; init; }
  internal required SnowPixelLayout Layout { get; init; }
  internal bool IsKeyFrame { get; set; }
}

/// <summary>The four sample layouts Snow codes.</summary>
internal enum SnowPixelLayout {
  Yuv420,
  Yuv444,
  Yuv410,
  Gray,
}

/// <summary>Where a subband's coefficients sit in its plane's coefficient buffer.</summary>
internal readonly record struct SnowBandGeometry(int Width, int Height, int Stride, int Offset);

/// <summary>A plane's motion-compensation filter and its size.</summary>
internal sealed class SnowPlaneParameters {
  internal int Width;
  internal int Height;
  internal int HTaps;
  internal readonly int[] HCoeff = new int[4];
  internal bool DiagMc;
  internal bool FastMc;

  // What the encoder last told the decoder, so it can tell when to say it again.
  internal int LastHTaps;
  internal readonly int[] LastHCoeff = new int[4];
  internal bool LastDiagMc;
}

/// <summary>
/// Everything a Snow stream carries from one frame to the next: the adaptive contexts, the header
/// values each frame states as a difference, the filter, the blocks and the reference pictures.
/// </summary>
/// <remarks>
/// Converted from FFmpeg's <c>SnowContext</c> and the shared helpers of <c>libavcodec/snow.c</c> and
/// <c>snow.h</c>, copyright (C) 2004 Michael Niedermayer, LGPL-2.1-or-later. Encoder and decoder hold
/// one each and must change it in the same order, which is why both use this one type.
/// </remarks>
internal sealed class SnowState {

  internal const int MaxDecompositions = 8;
  internal const int MaxRefFrames = 8;
  internal const int MaxPlanes = 3;
  internal const int MbSize = 16;
  internal const int LosslessQlog = -128;
  internal const int QShift = 5;
  internal const int QRoot = 1 << QShift;
  internal const int FracBits = 4;
  internal const int QExpShift = 7 - FracBits + 8;
  internal const int QBiasShift = 3;
  internal const int HTapsMax = 8;
  internal const int MidState = 128;

  internal readonly byte[] HeaderState = new byte[32];
  internal readonly byte[] BlockState = new byte[128 + 32 * 128];
  internal readonly byte[][][][] BandStates;
  internal readonly int[][][] BandQlog;
  internal readonly SnowPlaneParameters[] Planes = [new(), new(), new()];

  internal bool KeyFrame;
  internal int Version;
  internal bool AlwaysReset;
  internal int TemporalDecompositionType;
  internal int TemporalDecompositionCount;
  internal int SpatialDecompositionType;
  internal int SpatialDecompositionCount = 1;
  internal int ColorspaceType;
  internal int ChromaHShift;
  internal int ChromaVShift;
  internal int PlaneCount;
  internal bool SpatialScalability;
  internal int MaxRefFramesInUse = 1;
  internal int RefFrames;
  internal int Qlog;
  internal int MvScale;
  internal int QBias;
  internal int BlockMaxDepth;

  internal int BlockWidth;
  internal int BlockHeight;
  internal SnowBlockNode[] Blocks = [];

  /// <summary>FFmpeg's <c>last_picture</c>: the pictures inter blocks may point into, newest first.</summary>
  internal readonly SnowPicture?[] References = new SnowPicture?[MaxRefFrames];

  /// <summary>FFmpeg's <c>current_picture</c> between frames: the one decoded last.</summary>
  internal SnowPicture? Current;

  internal readonly int Width;
  internal readonly int Height;

  internal SnowState(int width, int height) {
    this.Width = width;
    this.Height = height;

    this.BandStates = new byte[MaxPlanes][][][];
    this.BandQlog = new int[MaxPlanes][][];
    for (var plane = 0; plane < MaxPlanes; ++plane) {
      this.BandStates[plane] = new byte[MaxDecompositions][][];
      this.BandQlog[plane] = new int[MaxDecompositions][];
      for (var level = 0; level < MaxDecompositions; ++level) {
        this.BandStates[plane][level] = new byte[4][];
        this.BandQlog[plane][level] = new int[4];
        for (var orientation = 0; orientation < 4; ++orientation)
          this.BandStates[plane][level][orientation] = new byte[34 * 32];
      }
    }
  }

  /// <summary>The sample layout the stated colour space and chroma shifts make up.</summary>
  internal SnowPixelLayout Layout => this.ColorspaceType == 1
    ? SnowPixelLayout.Gray
    : (this.ChromaHShift, this.ChromaVShift) switch {
      (0, 0) => SnowPixelLayout.Yuv444,
      (2, 2) => SnowPixelLayout.Yuv410,
      _ => SnowPixelLayout.Yuv420,
    };

  /// <summary>Puts every adaptive context back to the middle (FFmpeg's <c>ff_snow_reset_contexts</c>).</summary>
  internal void ResetContexts() {
    foreach (var plane in this.BandStates)
      foreach (var level in plane)
        foreach (var band in level)
          Array.Fill(band, (byte)MidState);

    Array.Fill(this.HeaderState, (byte)MidState);
    Array.Fill(this.BlockState, (byte)MidState);
  }

  /// <summary>Sizes the planes for the current chroma shifts (part of <c>ff_snow_common_init_after_header</c>).</summary>
  internal void SizePlanes() {
    for (var plane = 0; plane < this.PlaneCount; ++plane) {
      var w = this.Width;
      var h = this.Height;
      if (plane != 0) {
        w = -((-w) >> this.ChromaHShift);
        h = -((-h) >> this.ChromaVShift);
      }

      this.Planes[plane].Width = w;
      this.Planes[plane].Height = h;
    }
  }

  /// <summary>Where each subband of a plane sits (the rest of <c>ff_snow_common_init_after_header</c>).</summary>
  internal SnowBandGeometry[][] BandLayout(int plane) {
    var count = this.SpatialDecompositionCount;
    var planeWidth = this.Planes[plane].Width;
    var w = planeWidth;
    var h = this.Planes[plane].Height;
    var bands = new SnowBandGeometry[count][];

    for (var level = count - 1; level >= 0; --level) {
      bands[level] = new SnowBandGeometry[4];
      for (var orientation = level != 0 ? 1 : 0; orientation < 4; ++orientation) {
        var stride = planeWidth << (count - level);
        var offset = 0;
        if ((orientation & 1) != 0)
          offset += (w + 1) >> 1;
        if (orientation > 1)
          offset += stride >> 1;

        bands[level][orientation] = new(
          (w + ((orientation & 1) == 0 ? 1 : 0)) >> 1,
          (h + (orientation > 1 ? 0 : 1)) >> 1,
          stride,
          offset);
      }

      w = (w + 1) >> 1;
      h = (h + 1) >> 1;
    }

    return bands;
  }

  /// <summary>Allocates the block array for the current depth (FFmpeg's <c>ff_snow_alloc_blocks</c>).</summary>
  internal void AllocateBlocks() {
    this.BlockWidth = (this.Width + MbSize - 1) >> 4;
    this.BlockHeight = (this.Height + MbSize - 1) >> 4;
    this.Blocks = new SnowBlockNode[(this.BlockWidth * this.BlockHeight) << (this.BlockMaxDepth * 2)];
  }

  /// <summary>
  /// Moves the reference list along by one and counts how many of its pictures a frame may use
  /// (FFmpeg's <c>ff_snow_frames_prepare</c>).
  /// </summary>
  /// <returns>Whether a non-key frame has a reference to predict from.</returns>
  internal bool PrepareFrames() {
    for (var i = this.MaxRefFramesInUse - 1; i > 0; --i)
      this.References[i] = this.References[i - 1];
    this.References[0] = this.Current;
    this.Current = null;

    if (this.KeyFrame) {
      this.RefFrames = 0;
      return true;
    }

    var count = 0;
    for (; count < this.MaxRefFramesInUse && this.References[count] != null; ++count)
      if (count != 0 && this.References[count - 1]!.IsKeyFrame)
        break;

    this.RefFrames = count;
    return count != 0;
  }

  /// <summary>Drops the oldest reference once a frame is done, as FFmpeg does after each frame.</summary>
  internal void ReleaseOldest() => this.References[this.MaxRefFramesInUse - 1] = null;

  /// <summary>Writes one block's values over every leaf it covers (FFmpeg's <c>set_blocks</c>).</summary>
  internal void SetBlocks(int level, int x, int y, int l, int cb, int cr, int mx, int my, int reference, int type) {
    var w = this.BlockWidth << this.BlockMaxDepth;
    var remaining = this.BlockMaxDepth - level;
    var index = (x + y * w) << remaining;
    var size = 1 << remaining;
    var block = new SnowBlockNode {
      Color0 = (byte)l,
      Color1 = (byte)cb,
      Color2 = (byte)cr,
      Mx = (short)mx,
      My = (short)my,
      Ref = (byte)reference,
      Type = (byte)type,
      Level = (byte)level,
    };

    for (var j = 0; j < size; ++j)
      for (var i = 0; i < size; ++i)
        this.Blocks[index + i + j * w] = block;
  }

  /// <summary>The median of three (FFmpeg's <c>mid_pred</c>).</summary>
  internal static int Median(int a, int b, int c) => Math.Max(Math.Min(a, b), Math.Min(Math.Max(a, b), c));

  /// <summary>FFmpeg's <c>av_log2</c>: the index of the highest set bit, and 0 for 0.</summary>
  internal static int Log2(int value) => value == 0 ? 0 : 31 - int.LeadingZeroCount(value);

  /// <summary>Predicts a block's motion vector from its neighbours (FFmpeg's <c>pred_mv</c>).</summary>
  internal void PredictMotion(out int mx, out int my, int reference, in SnowBlockNode left, in SnowBlockNode top, in SnowBlockNode topRight) {
    if (this.RefFrames == 1) {
      mx = Median(left.Mx, top.Mx, topRight.Mx);
      my = Median(left.My, top.My, topRight.My);
      return;
    }

    mx = Median(
      (left.Mx * _ScaleMvRef(reference, left.Ref) + 128) >> 8,
      (top.Mx * _ScaleMvRef(reference, top.Ref) + 128) >> 8,
      (topRight.Mx * _ScaleMvRef(reference, topRight.Ref) + 128) >> 8);
    my = Median(
      (left.My * _ScaleMvRef(reference, left.Ref) + 128) >> 8,
      (top.My * _ScaleMvRef(reference, top.Ref) + 128) >> 8,
      (topRight.My * _ScaleMvRef(reference, topRight.Ref) + 128) >> 8);
  }

  /// <summary>FFmpeg's <c>ff_scale_mv_ref[i][j] = 256 * (i + 1) / (j + 1)</c>.</summary>
  private static int _ScaleMvRef(int i, int j) => 256 * (i + 1) / (j + 1);

  /// <summary>The neighbours a block's coding depends on, with FFmpeg's stand-ins at the edges.</summary>
  internal (SnowBlockNode Left, SnowBlockNode Top, SnowBlockNode TopLeft, SnowBlockNode TopRight) Neighbours(int level, int x, int y) {
    var w = this.BlockWidth << this.BlockMaxDepth;
    var remaining = this.BlockMaxDepth - level;
    var index = (x + y * w) << remaining;
    var trx = (x + 1) << remaining;
    var left = x != 0 ? this.Blocks[index - 1] : SnowBlockNode.Null;
    var top = y != 0 ? this.Blocks[index - w] : SnowBlockNode.Null;
    var topLeft = y != 0 && x != 0 ? this.Blocks[index - w - 1] : left;
    var topRight = y != 0 && trx < w && ((x & 1) == 0 || level == 0) ? this.Blocks[index - w + (1 << remaining)] : topLeft;
    return (left, top, topLeft, topRight);
  }

  /// <summary>The dequantiser step of a band: <c>(qmul, qadd)</c> at the clipped log scale.</summary>
  internal (int Mul, int Add) Quantiser(int bandQlog) {
    var qlog = (int)Math.Clamp(this.Qlog + (long)bandQlog, 0, QRoot * 16);
    var mul = SnowTables.QExp[qlog & (QRoot - 1)] << (qlog >> QShift);
    var add = (this.QBias * mul) >> QBiasShift;
    return (mul, add);
  }
}
