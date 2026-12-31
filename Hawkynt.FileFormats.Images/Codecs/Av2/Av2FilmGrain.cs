using System;

namespace FileFormat.Codecs.Av2;

/// <summary>The film grain a frame asks for.</summary>
internal sealed class Av2FilmGrain {
  internal bool ApplyGrain;
  internal int ArCoeffLag;
  internal int ArCoeffShiftMinus6;
  internal int[] ArCoeffsCb = new int[26];
  internal int[] ArCoeffsCr = new int[26];
  internal int[] ArCoeffsY = new int[25];
  internal int CbLumaMult;
  internal int CbMult;
  internal int CbOffset;
  internal bool ChromaScalingFromLuma;
  internal bool ClipToRestrictedRange;
  internal int CrLumaMult;
  internal int CrMult;
  internal int CrOffset;
  internal bool FgMcIdentity;
  internal bool FilmGrainBlockSize;
  internal int GrainScaleShift;
  internal int GrainScalingMinus8;
  internal int GrainSeed;
  internal int NumCbPoints;
  internal int NumCrPoints;
  internal int NumYPoints;
  internal bool OverlapFlag;
  internal int[] PointCbScaling = new int[16];
  internal int[] PointCbValue = new int[16];
  internal int[] PointCrScaling = new int[16];
  internal int[] PointCrValue = new int[16];
  internal int[] PointYScaling = new int[16];
  internal int[] PointYValue = new int[16];

  internal Av2FilmGrain Clone() {
    var result = (Av2FilmGrain)this.MemberwiseClone();
    result.ArCoeffsCb = (int[])this.ArCoeffsCb.Clone();
    result.ArCoeffsCr = (int[])this.ArCoeffsCr.Clone();
    result.ArCoeffsY = (int[])this.ArCoeffsY.Clone();
    result.PointCbScaling = (int[])this.PointCbScaling.Clone();
    result.PointCbValue = (int[])this.PointCbValue.Clone();
    result.PointCrScaling = (int[])this.PointCrScaling.Clone();
    result.PointCrValue = (int[])this.PointCrValue.Clone();
    result.PointYScaling = (int[])this.PointYScaling.Clone();
    result.PointYValue = (int[])this.PointYValue.Clone();
    return result;
  }
}
