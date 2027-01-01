using System;

namespace FileFormat.Ecw;

/// <summary>One step of the wavelet pyramid: the quantised subbands of every band at one size.</summary>
internal sealed class EcwStage(int width, int height, uint[] steps) {

  /// <summary>Subbands of each band: the base, which only the coarsest stage has, and three of details.</summary>
  public const int SubbandCount = 4;

  public int Width => width;
  public int Height => height;

  /// <summary>The quantisation step of each band.</summary>
  public uint[] Steps => steps;

  /// <summary>The coefficients, <c>[band * 4 + subband]</c>; <c>null</c> where every coefficient is zero.</summary>
  public short[]?[] Subbands { get; } = new short[]?[steps.Length * SubbandCount];

  public int TilesAcross(int tileWidth) => (width - 1) / tileWidth + 1;
  public int TilesDown(int tileHeight) => (height - 1) / tileHeight + 1;

  /// <summary>The subband to write coefficients to.</summary>
  public short[] Claim(int index) => this.Subbands[index] ??= new short[checked(width * height)];

  public ReadOnlySpan<short> Row(int index, int row)
    => this.Subbands[index] is { } plane ? plane.AsSpan(row * width, width) : default;
}
