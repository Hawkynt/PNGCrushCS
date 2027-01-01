using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;

namespace FileFormat.Codecs.H265;

/// <summary>
/// The colour mapping of a lower layer — ITU-T H.265, clauses F.7.3.2.3.5, F.7.4.3.3.5 and H.8.1.4.4.
/// </summary>
/// <remarks>
/// A linear prediction of each component from all three, chosen by where the colour lies in a table of up to eight
/// slices of luma by two halves of each chroma component. It carries a layer of one colour volume over to another.
/// </remarks>
internal sealed class H265ColourMapping {

  private const int _COEFFICIENTS = 4;
  private const int _MAX_SLICES = 8;

  private readonly HashSet<int> _layers = [];
  private readonly int _octantDepth;
  private readonly int _lumaPartsLog2;
  private readonly int _shift;
  private readonly int _thresholdCb;
  private readonly int _thresholdCr;

  /// <summary>Coefficients by component, luma slice, Cb half, Cr half and position.</summary>
  private readonly int[] _table;

  internal int InputDepthLuma { get; }

  internal int InputDepthChroma { get; }

  internal int OutputDepthLuma { get; }

  internal int OutputDepthChroma { get; }

  internal bool AppliesTo(int layerId) => this._layers.Contains(layerId);

  internal static H265ColourMapping Parse(ref H265BitReader reader) => new(ref reader);

  private H265ColourMapping(ref H265BitReader reader) {
    var count = reader.ReadUnsignedExpGolomb() + 1;
    if (count > 62)
      throw new InvalidDataException($"An H.265 colour mapping names {count} layers; 62 is the most there are.");

    for (var i = 0; i < count; ++i)
      this._layers.Add(reader.ReadBits(6));

    this._octantDepth = reader.ReadBits(2);
    this._lumaPartsLog2 = reader.ReadBits(2);
    if (this._octantDepth > 1 || this._octantDepth + this._lumaPartsLog2 > 3)
      throw new InvalidDataException("An H.265 colour mapping splits its table further than clause F.7.4.3.3.5 allows.");

    this.InputDepthLuma = reader.ReadUnsignedExpGolomb() + 8;
    this.InputDepthChroma = reader.ReadUnsignedExpGolomb() + 8;
    this.OutputDepthLuma = reader.ReadUnsignedExpGolomb() + 8;
    this.OutputDepthChroma = reader.ReadUnsignedExpGolomb() + 8;
    if (this.InputDepthLuma > 16 || this.InputDepthChroma > 16
        || this.OutputDepthLuma < this.InputDepthLuma || this.OutputDepthLuma > 16
        || this.OutputDepthChroma < this.InputDepthChroma || this.OutputDepthChroma > 16)
      throw new InvalidDataException(
        $"An H.265 colour mapping goes from {this.InputDepthLuma} and {this.InputDepthChroma} bits to "
        + $"{this.OutputDepthLuma} and {this.OutputDepthChroma}; it may only widen, and to sixteen at most.");

    this._shift = 10 + this.InputDepthLuma - this.OutputDepthLuma;
    var quantiserBits = reader.ReadBits(2);
    var fixedBits = Math.Max(0, this._shift - quantiserBits - (reader.ReadBits(2) + 1));
    if (this._octantDepth == 1) {
      this._thresholdCb = reader.ReadSignedExpGolomb();
      this._thresholdCr = reader.ReadSignedExpGolomb();
    }

    this._thresholdCb += 1 << (this.InputDepthChroma - 1);
    this._thresholdCr += 1 << (this.InputDepthChroma - 1);

    var halves = 1 << this._octantDepth;
    var slices = halves << this._lumaPartsLog2;
    this._table = new int[3 * _MAX_SLICES * 4 * _COEFFICIENTS];
    this._ReadOctants(ref reader, 0, 0, 0, 0, halves, quantiserBits, fixedBits);

    // What was read are differences: to the slice of luma below, and in the lowest one to the identity.
    for (var component = 0; component < 3; ++component)
      for (var slice = 0; slice < slices; ++slice)
        for (var cb = 0; cb < halves; ++cb)
          for (var cr = 0; cr < halves; ++cr)
            for (var j = 0; j < _COEFFICIENTS; ++j)
              this._table[_IndexOf(component, slice, cb, cr) + j] += slice > 0
                ? this._table[_IndexOf(component, slice - 1, cb, cr) + j]
                : j == component ? 1024 : 0;

    foreach (var value in this._table)
      if (value is < -2048 or > 2047)
        throw new InvalidDataException($"An H.265 colour mapping uses the coefficient {value}; clause F.7.4.3.3.6 bounds it at 2^11.");
  }

  private static int _IndexOf(int component, int slice, int cb, int cr)
    => (((component * _MAX_SLICES + slice) * 2 + cb) * 2 + cr) * _COEFFICIENTS;

  private void _ReadOctants(
    ref H265BitReader reader, int depth, int luma, int cb, int cr, int length, int quantiserBits, int fixedBits) {
    var parts = 1 << this._lumaPartsLog2;
    if (depth < this._octantDepth && reader.ReadFlag()) {
      var half = length / 2;
      for (var k = 0; k < 2; ++k)
        for (var m = 0; m < 2; ++m)
          for (var n = 0; n < 2; ++n)
            this._ReadOctants(
              ref reader, depth + 1, luma + parts * k * half, cb + m * half, cr + n * half, half, quantiserBits, fixedBits);

      return;
    }

    for (var i = 0; i < parts; ++i) {
      var slice = luma + (i << (this._octantDepth - depth));
      for (var j = 0; j < _COEFFICIENTS; ++j) {
        if (!reader.ReadFlag())
          continue;

        for (var component = 0; component < 3; ++component) {
          var quotient = reader.ReadUnsignedExpGolomb();
          if (quotient > 1 << 12)
            throw new InvalidDataException("An H.265 colour mapping coefficient lies outside the range of clause F.7.4.3.3.6.");

          var value = (quotient << fixedBits) + reader.ReadBits(fixedBits);
          if (value != 0 && reader.ReadFlag())
            value = -value;

          this._table[_IndexOf(component, slice, cb, cr) + j] = value << quantiserBits;
        }
      }
    }
  }

  /// <summary>Carries a picture over, at the size and in the chroma format it has.</summary>
  internal H265Picture Apply(H265Picture source) {
    var chromaArrayType = source.IsMonochrome ? 0 : source.ChromaShiftX == 0 ? 3 : source.ChromaShiftY == 0 ? 2 : 1;
    if (chromaArrayType == 0)
      throw new InvalidDataException("An H.265 colour mapping is applied to a picture without colour.");

    var result = H265Picture.SamplesOnly(source.Width, source.Height, chromaArrayType);
    Parallel.For(0, source.Height, y => this._MapLumaRow(source, result, y));
    Parallel.For(0, source.ChromaHeight, y => this._MapChromaRow(source, result, y));
    return result;
  }

  private void _MapLumaRow(H265Picture source, H265Picture target, int y) {
    var maximum = (1 << this.OutputDepthLuma) - 1;
    var width = source.ChromaWidth;
    var row = y >> source.ChromaShiftY;
    // At 4:2:0 a luma row lies a quarter of the way to the next chroma row above or below it.
    var other = source.ChromaShiftY == 0 ? row
      : (y & 1) == 0 ? Math.Max(0, row - 1)
      : Math.Min(row + 1, source.ChromaHeight - 1);

    for (var x = 0; x < source.Width; ++x) {
      var column = x >> source.ChromaShiftX;
      var next = source.ChromaShiftX != 0 && (x & 1) != 0 ? Math.Min(column + 1, width - 1) : column;
      var luma = source.Luma[y * source.Width + x];
      var cb = _ChromaAt(source.Cb, width, row, other, column, next, source.ChromaShiftY != 0);
      var cr = _ChromaAt(source.Cr, width, row, other, column, next, source.ChromaShiftY != 0);
      target.Luma[y * source.Width + x] = (ushort)Math.Clamp(this._Predict(0, luma, cb, cr), 0, maximum);
    }
  }

  private static int _ChromaAt(ushort[] plane, int width, int row, int other, int column, int next, bool betweenRows) {
    var here = plane[row * width + column];
    if (!betweenRows)
      return column == next ? here : (here + plane[row * width + next] + 1) >> 1;

    return column == next
      ? (here * 3 + plane[other * width + column] + 2) >> 2
      : ((here + plane[row * width + next]) * 3 + plane[other * width + column] + plane[other * width + next] + 4) >> 3;
  }

  private void _MapChromaRow(H265Picture source, H265Picture target, int y) {
    var maximum = (1 << this.OutputDepthChroma) - 1;
    for (var x = 0; x < source.ChromaWidth; ++x) {
      var at = (y << source.ChromaShiftY) * source.Width + (x << source.ChromaShiftX);
      int luma = source.Luma[at];
      if (source.ChromaShiftX != 0 && source.ChromaShiftY != 0)
        luma = (luma + source.Luma[at + source.Width] + 1) >> 1;

      var index = y * source.ChromaWidth + x;
      int cb = source.Cb[index];
      int cr = source.Cr[index];
      target.Cb[index] = (ushort)Math.Clamp(this._Predict(1, luma, cb, cr), 0, maximum);
      target.Cr[index] = (ushort)Math.Clamp(this._Predict(2, luma, cb, cr), 0, maximum);
    }
  }

  private int _Predict(int component, int luma, int cb, int cr) {
    var isSplit = this._octantDepth == 1;
    var at = _IndexOf(
      component, luma >> (this.InputDepthLuma - this._octantDepth - this._lumaPartsLog2),
      isSplit && cb >= this._thresholdCb ? 1 : 0, isSplit && cr >= this._thresholdCr ? 1 : 0);
    var table = this._table;
    return ((table[at] * luma + table[at + 1] * cb + table[at + 2] * cr + (1 << (this._shift - 1))) >> this._shift) + table[at + 3];
  }
}
