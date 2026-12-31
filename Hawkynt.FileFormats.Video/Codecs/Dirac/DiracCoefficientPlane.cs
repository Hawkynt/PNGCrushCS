using System;
using System.Collections.Generic;

namespace FileFormat.Codecs.Dirac;

/// <summary>One subband of one component: where its coefficients sit in the plane's buffer.</summary>
internal sealed class DiracSubband {
  internal int Level;
  internal int Orientation;
  internal int Width;
  internal int Height;

  /// <summary>Element index of the band's first coefficient in <see cref="DiracCoefficientPlane.Buffer"/>.</summary>
  internal int Offset;

  /// <summary>Elements between two rows of the band.</summary>
  internal int Stride;

  internal DiracSubband? Parent;
  internal int Quant;

  /// <summary>The coefficient buffer of the plane the band belongs to.</summary>
  internal int[] Buffer = [];
}

/// <summary>
/// The coefficient buffer of one picture component and the subband geometry laid over it.
/// </summary>
/// <remarks>
/// The geometry is FFmpeg's <c>init_planes</c> (libavcodec/diracdec.c, LGPL-2.1-or-later): the plane is
/// padded to a multiple of <c>2^depth</c> each way (ST 2042-1 13.2.3), the row stride rounded up to eight,
/// and <c>2^depth</c> zero rows precede the first coefficient so the arithmetic decoder may look one band
/// row above the top of any band and read zero, as the specification's neighbourhood rule requires.
/// <para/>
/// A VC-2 version 3 transform may halve the width alone some more times after the last level that halves
/// both (ST 2042-1:2022 12.4.4.3). Those levels are the coarsest, so they come first here; each has the one
/// high-pass band the standard calls H, kept as <see cref="OrientationHighLow"/>, and shares its rows with
/// the low-pass band beside it.
/// </remarks>
internal sealed class DiracCoefficientPlane {

  internal const int OrientationLowLow = 0;
  internal const int OrientationHighLow = 1;
  internal const int OrientationLowHigh = 2;
  internal const int OrientationHighHigh = 3;

  internal int Width;
  internal int Height;
  internal int PaddedWidth;
  internal int PaddedHeight;
  internal int Stride;
  internal int Origin;
  internal int[] Buffer = [];
  internal int[] Temp = [];
  internal DiracSubband[,] Bands = new DiracSubband[0, 4];
  internal int Depth;

  /// <summary>
  /// Lays out a <paramref name="width"/> by <paramref name="height"/> component for a transform of <paramref name="depth"/>
  /// levels both ways and <paramref name="horizontalDepth"/> more across only.
  /// </summary>
  internal void Configure(int width, int height, int depth, int horizontalDepth = 0) {
    var levels = depth + horizontalDepth;
    this.Width = width;
    this.Height = height;
    this.Depth = depth;
    this.PaddedWidth = _Pad(width, levels);
    this.PaddedHeight = _Pad(height, depth);
    this.Stride = (this.PaddedWidth + 7) & ~7;
    var topRows = 1 << depth;
    this.Origin = topRows * this.Stride;
    var needed = checked((long)(topRows + this.PaddedHeight + 1) * this.Stride);
    if (this.Buffer.Length != needed)
      this.Buffer = new int[needed];
    else
      Array.Clear(this.Buffer);

    if (this.Temp.Length < this.PaddedWidth + 16)
      this.Temp = new int[this.PaddedWidth + 16];

    this.Bands = new DiracSubband[Math.Max(levels, 1), 4];
    int w = this.PaddedWidth, h = this.PaddedHeight;
    for (var level = levels - 1; level >= 0; --level) {
      var acrossOnly = level < horizontalDepth;
      w >>= 1;
      if (!acrossOnly)
        h >>= 1;
      for (var orientation = level == 0 ? 0 : 1; orientation < (acrossOnly ? 2 : 4); ++orientation) {
        var stride = this.Stride << Math.Min(levels - level, depth);
        var offset = this.Origin;
        if ((orientation & 1) != 0)
          offset += w;
        if (orientation > 1)
          offset += stride >> 1;

        this.Bands[level, orientation] = new() {
          Level = level, Orientation = orientation, Width = w, Height = h, Offset = offset, Stride = stride, Buffer = this.Buffer,
        };
      }
    }

    if (horizontalDepth == 0)
      for (var level = 1; level < depth; ++level)
        for (var orientation = 1; orientation < 4; ++orientation)
          this.Bands[level, orientation].Parent = this.Bands[level - 1, orientation];

    if (levels == 0)
      this.Bands[0, 0] = new() {
        Level = 0, Orientation = 0, Width = w, Height = h, Offset = this.Origin, Stride = this.Stride, Buffer = this.Buffer,
      };
  }

  /// <summary>
  /// The subbands in coding order: the low-pass band, then the high-pass bands of each level from the
  /// coarsest, one for a level across only and three for any other. A transform of no levels has the
  /// low-pass band alone, which is the whole picture.
  /// </summary>
  internal static IEnumerable<(int Level, int Orientation)> CodingOrder(int depth, int horizontalDepth = 0) {
    yield return (0, OrientationLowLow);
    for (var level = 0; level < depth + horizontalDepth; ++level)
      for (var orientation = 1; orientation < (level < horizontalDepth ? 2 : 4); ++orientation)
        yield return (level, orientation);
  }

  private static int _Pad(int size, int depth) => ((size + (1 << depth) - 1) >> depth) << depth;
}
