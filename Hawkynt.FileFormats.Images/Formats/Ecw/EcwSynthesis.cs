using System;

namespace FileFormat.Ecw;

/// <summary>Puts one band together again, row by row: every stage keeps two rows of its subbands and asks the coarser one for its base.</summary>
internal sealed class EcwSynthesis {

  private readonly EcwStage _stage;
  private readonly EcwSynthesis? _coarser;
  private readonly int _band;
  private readonly float _step;
  private readonly int _width;
  private readonly int _columns;
  private readonly float[] _base;
  private float[][] _upper = new float[EcwStage.SubbandCount][];
  private float[][] _lower = new float[EcwStage.SubbandCount][];
  private int _inputRow;
  private int _outputRow;

  private EcwSynthesis(EcwStage stage, EcwSynthesis? coarser, int band, int divisor, int width) {
    this._stage = stage;
    this._coarser = coarser;
    this._band = band;
    this._step = (float)stage.Steps[band] / divisor;
    this._width = width;

    // One column before the first and as many behind as the last sample reaches.
    this._columns = width / 2 + 2;
    this._base = new float[Math.Max(stage.Width, 1)];
    for (var i = 0; i < EcwStage.SubbandCount; ++i)
      (this._upper[i], this._lower[i]) = (new float[this._columns], new float[this._columns]);
  }

  /// <summary>Starts at the top row of a band of the file.</summary>
  public static EcwSynthesis Start(EcwFile file, int band) {
    EcwSynthesis? result = null;
    for (var i = 0; i < file.Stages.Length; ++i)
      result = new(file.Stages[i], result, band, file.Divisor, i + 1 < file.Stages.Length ? file.Stages[i + 1].Width : file.Width);

    return result!;
  }

  /// <summary>Gives the next row.</summary>
  public void Next(Span<float> row) {
    row = row[..this._width];
    var isOdd = (this._outputRow & 1) != 0;
    if (this._outputRow == 0) {
      this._Load(this._lower);
      for (var i = 0; i < EcwStage.SubbandCount; ++i)
        this._lower[i].CopyTo(this._upper[i], 0);
    } else if (isOdd) {
      (this._upper, this._lower) = (this._lower, this._upper);
      if (this._inputRow < this._stage.Height)
        this._Load(this._lower);
      else
        for (var i = 0; i < EcwStage.SubbandCount; ++i)
          this._upper[i].CopyTo(this._lower[i], 0);
    }

    ++this._outputRow;
    if (isOdd)
      this._OddRow(row);
    else
      this._EvenRow(row);
  }

  private void _Load(float[][] rows) {
    for (var subband = 0; subband < EcwStage.SubbandCount; ++subband) {
      var source = this._base.AsSpan();
      if (subband == 0 && this._coarser != null)
        this._coarser.Next(source);
      else {
        var coefficients = this._stage.Row(this._band * EcwStage.SubbandCount + subband, this._inputRow);
        if (coefficients.IsEmpty) {
          Array.Clear(rows[subband]);
          continue;
        }

        for (var x = 0; x < source.Length; ++x)
          source[x] = coefficients[x] * this._step;
      }

      var target = rows[subband].AsSpan();
      target[0] = source[0];
      var count = Math.Min(source.Length, target.Length - 1);
      source[..count].CopyTo(target[1..]);
      target[(count + 1)..].Fill(source[^1]);
    }

    ++this._inputRow;
  }

  private void _EvenRow(Span<float> row) {
    ReadOnlySpan<float> base1 = this._lower[0], vertical0 = this._upper[1], vertical1 = this._lower[1], horizontal1 = this._lower[2],
      diagonal0 = this._upper[3], diagonal1 = this._lower[3];
    for (int x = 0, a = 0; x < row.Length; ++a) {
      var b = a + 1;
      row[x++] = base1[b] - (vertical0[b] + vertical1[b] + horizontal1[a] + horizontal1[b]) * 0.5f
        + (diagonal0[a] + diagonal0[b] + diagonal1[a] + diagonal1[b]) * 0.25f;
      if (x >= row.Length)
        break;

      var c = b + 1;
      row[x++] = (base1[b] + base1[c] - (diagonal0[b] + diagonal1[b])) * 0.5f
        - (vertical0[b] + vertical0[c] + vertical1[b] + vertical1[c]) * 0.25f + horizontal1[b];
    }
  }

  private void _OddRow(Span<float> row) {
    ReadOnlySpan<float> base0 = this._upper[0], base1 = this._lower[0], vertical0 = this._upper[1], horizontal0 = this._upper[2],
      horizontal1 = this._lower[2], diagonal0 = this._upper[3];
    for (int x = 0, a = 0; x < row.Length; ++a) {
      var b = a + 1;
      row[x++] = (base0[b] + base1[b] - (diagonal0[a] + diagonal0[b])) * 0.5f + vertical0[b]
        - (horizontal0[a] + horizontal0[b] + horizontal1[a] + horizontal1[b]) * 0.25f;
      if (x >= row.Length)
        break;

      var c = b + 1;
      row[x++] = (base0[b] + base0[c] + base1[b] + base1[c]) * 0.25f
        + (vertical0[b] + vertical0[c] + horizontal0[b] + horizontal1[b]) * 0.5f + diagonal0[b];
    }
  }
}
