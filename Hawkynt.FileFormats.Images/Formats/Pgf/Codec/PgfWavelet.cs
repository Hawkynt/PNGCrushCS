using System;

namespace FileFormat.Pgf.Codec;

/// <summary>The four subbands of a wavelet level.</summary>
internal enum PgfOrientation { LL = 0, HL = 1, LH = 2, HH = 3 }

/// <summary>One subband: its size and, while it is in use, its coefficients.</summary>
internal sealed class PgfSubband(int width, int height, int level, PgfOrientation orientation) {
  public int Width { get; } = width;
  public int Height { get; } = height;
  public int Level { get; } = level;
  public PgfOrientation Orientation { get; } = orientation;
  public int[]? Data { get; set; }
  public int Position { get; set; }

  /// <summary>The quantization step exponent's offset for this band's level and orientation.</summary>
  public int QuantOffset => this.Orientation switch {
    PgfOrientation.LL => this.Level + 1,
    PgfOrientation.HH => this.Level - 1,
    _ => this.Level,
  };

  public int[] Allocate() => this.Data ??= new int[(long)this.Width * this.Height];

  /// <summary>Uniform rounding quantization for LL, dead-zone quantization for the detail bands.</summary>
  public void Quantize(int quantParam) {
    var data = this.Data!;
    quantParam -= this.QuantOffset;
    if (quantParam <= 0)
      return;

    if (this.Orientation == PgfOrientation.LL) {
      --quantParam;
      for (var i = 0; i < data.Length; ++i)
        data[i] = data[i] < 0 ? -(((-data[i] >> quantParam) + 1) >> 1) : ((data[i] >> quantParam) + 1) >> 1;

      return;
    }

    var threshold = ((1 << quantParam) * 7) / 5;
    --quantParam;
    for (var i = 0; i < data.Length; ++i)
      data[i] = data[i] < -threshold ? -(((-data[i] >> quantParam) + 1) >> 1)
        : data[i] > threshold ? ((data[i] >> quantParam) + 1) >> 1
        : 0;
  }
}

/// <summary>
/// The PGF wavelet pyramid of one channel and its integer 5/3 lifting transform: low pass
/// 1/8[-1, 2, 6, 2, -1] at even positions, high pass 1/4[-2, 4, -2] at odd positions.
/// </summary>
/// <remarks>Converted from libpgf's <c>CWaveletTransform</c> (LGPL-2.1-or-later), without the ROI buffer offsets.</remarks>
internal sealed class PgfWavelet {

  /// <summary>Taps of the longer filter; smaller rows and columns are not filtered.</summary>
  public const int FilterSize = 5;

  private readonly PgfSubband[,] _bands;

  /// <summary>Builds the subband pyramid of a <paramref name="width"/> x <paramref name="height"/> channel over <paramref name="levels"/> transforms.</summary>
  public PgfWavelet(int width, int height, int levels) {
    this.Levels = levels;
    this._bands = new PgfSubband[levels + 1, 4];
    int loWidth = width, hiWidth = width, loHeight = height, hiHeight = height;
    for (var level = 0; level <= levels; ++level) {
      this._bands[level, 0] = new(loWidth, loHeight, level, PgfOrientation.LL);
      this._bands[level, 1] = new(hiWidth, loHeight, level, PgfOrientation.HL);
      this._bands[level, 2] = new(loWidth, hiHeight, level, PgfOrientation.LH);
      this._bands[level, 3] = new(hiWidth, hiHeight, level, PgfOrientation.HH);
      hiWidth = loWidth >> 1;
      hiHeight = loHeight >> 1;
      loWidth = (loWidth + 1) >> 1;
      loHeight = (loHeight + 1) >> 1;
    }
  }

  public int Levels { get; }

  public PgfSubband this[int level, PgfOrientation orientation] => this._bands[level, (int)orientation];

  /// <summary>Total coefficients the pyramid's coded bands hold, for size validation before decoding.</summary>
  public long CodedCoefficients {
    get {
      long total = (long)this._bands[this.Levels, 0].Width * this._bands[this.Levels, 0].Height;
      for (var level = 1; level <= this.Levels; ++level)
        for (var b = 1; b < 4; ++b)
          total += (long)this._bands[level, b].Width * this._bands[level, b].Height;

      return total;
    }
  }

  /// <summary>Transforms the LL band of <paramref name="level"/> into the four bands of the next level and quantizes them.</summary>
  public void Forward(int level, int quant) {
    var destLevel = level + 1;
    var source = this[level, PgfOrientation.LL];
    var width = source.Width;
    var height = source.Height;
    var src = source.Data!;
    for (var i = 0; i < 4; ++i) {
      this._bands[destLevel, i].Allocate();
      this._bands[destLevel, i].Position = 0;
    }

    if (height >= FilterSize) {
      int row0 = 0, row1 = width, row2 = 2 * width;
      _ForwardRow(src, row0, width);
      _ForwardRow(src, row1, width);
      _ForwardRow(src, row2, width);
      for (var k = 0; k < width; ++k) {
        src[row1 + k] -= (src[row0 + k] + src[row2 + k] + 1) >> 1;
        src[row0 + k] += (src[row1 + k] + 1) >> 1;
      }

      this._InterleavedToSubbands(destLevel, src, row0, row1, width);
      row0 = row1;
      row1 = row2;
      row2 += width;
      var row3 = row2 + width;
      for (var i = 3; i < height - 1; i += 2) {
        _ForwardRow(src, row2, width);
        _ForwardRow(src, row3, width);
        for (var k = 0; k < width; ++k) {
          src[row2 + k] -= (src[row1 + k] + src[row3 + k] + 1) >> 1;
          src[row1 + k] += (src[row0 + k] + src[row2 + k] + 2) >> 2;
        }

        this._InterleavedToSubbands(destLevel, src, row1, row2, width);
        row0 = row2;
        row1 = row3;
        row2 = row3 + width;
        row3 = row2 + width;
      }

      if ((height & 1) != 0) {
        for (var k = 0; k < width; ++k)
          src[row1 + k] += (src[row0 + k] + 1) >> 1;

        this._InterleavedToSubbands(destLevel, src, row1, -1, width);
      } else {
        _ForwardRow(src, row2, width);
        for (var k = 0; k < width; ++k) {
          src[row2 + k] -= src[row1 + k];
          src[row1 + k] += (src[row0 + k] + src[row2 + k] + 2) >> 2;
        }

        this._InterleavedToSubbands(destLevel, src, row1, row2, width);
      }
    } else {
      int row0 = 0, row1 = width;
      for (var k = 1; k < height; k += 2) {
        _ForwardRow(src, row0, width);
        _ForwardRow(src, row1, width);
        this._InterleavedToSubbands(destLevel, src, row0, row1, width);
        row0 += width << 1;
        row1 += width << 1;
      }

      if ((height & 1) != 0)
        this._InterleavedToSubbands(destLevel, src, row0, -1, width);
    }

    if (quant > 0) {
      for (var i = 1; i < 4; ++i)
        this._bands[destLevel, i].Quantize(quant);

      if (destLevel == this.Levels)
        this._bands[destLevel, 0].Quantize(quant);
    }

    source.Data = null;
  }

  private static void _ForwardRow(int[] s, int o, int width) {
    if (width < FilterSize)
      return;

    var i = 3;
    s[o + 1] -= (s[o] + s[o + 2] + 1) >> 1;
    s[o] += (s[o + 1] + 1) >> 1;
    for (; i < width - 1; i += 2) {
      s[o + i] -= (s[o + i - 1] + s[o + i + 1] + 1) >> 1;
      s[o + i - 1] += (s[o + i - 2] + s[o + i] + 2) >> 2;
    }

    if ((width & 1) != 0)
      s[o + i - 1] += (s[o + i - 2] + 1) >> 1;
    else {
      s[o + i] -= s[o + i - 1];
      s[o + i - 1] += (s[o + i - 2] + s[o + i] + 2) >> 2;
    }
  }

  private void _InterleavedToSubbands(int level, int[] src, int lo, int hi, int width) {
    var ll = this._bands[level, 0];
    var hl = this._bands[level, 1];
    var lh = this._bands[level, 2];
    var hh = this._bands[level, 3];
    var half = width >> 1;
    for (var i = 0; i < half; ++i) {
      ll.Data![ll.Position++] = src[lo++];
      hl.Data![hl.Position++] = src[lo++];
      if (hi < 0)
        continue;

      lh.Data![lh.Position++] = src[hi++];
      hh.Data![hh.Position++] = src[hi++];
    }

    if ((width & 1) == 0)
      return;

    ll.Data![ll.Position++] = src[lo];
    if (hi >= 0)
      lh.Data![lh.Position++] = src[hi];
  }

  /// <summary>Combines the four bands of <paramref name="srcLevel"/> into the LL band of the level below and returns it.</summary>
  public int[] Inverse(int srcLevel) {
    var destBand = this[srcLevel - 1, PgfOrientation.LL];
    var width = destBand.Width;
    var height = destBand.Height;
    var dst = destBand.Allocate();
    for (var i = 0; i < 4; ++i)
      this._bands[srcLevel, i].Position = 0;

    if (height >= FilterSize) {
      int row0 = 0, row1 = width;
      this._SubbandsToInterleaved(srcLevel, dst, row0, row1, width);
      for (var k = 0; k < width; ++k)
        dst[row0 + k] -= (dst[row1 + k] + 1) >> 1;

      int row2 = row1 + width, row3 = row2 + width;
      for (var i = 2; i < height - 1; i += 2) {
        this._SubbandsToInterleaved(srcLevel, dst, row2, row3, width);
        for (var k = 0; k < width; ++k) {
          dst[row2 + k] -= (dst[row1 + k] + dst[row3 + k] + 2) >> 2;
          dst[row1 + k] += (dst[row0 + k] + dst[row2 + k] + 1) >> 1;
        }

        _InverseRow(dst, row0, width);
        _InverseRow(dst, row1, width);
        row0 = row2;
        row1 = row3;
        row2 = row1 + width;
        row3 = row2 + width;
      }

      if ((height & 1) != 0) {
        this._SubbandsToInterleaved(srcLevel, dst, row2, -1, width);
        for (var k = 0; k < width; ++k) {
          dst[row2 + k] -= (dst[row1 + k] + 1) >> 1;
          dst[row1 + k] += (dst[row0 + k] + dst[row2 + k] + 1) >> 1;
        }

        _InverseRow(dst, row0, width);
        _InverseRow(dst, row1, width);
        _InverseRow(dst, row2, width);
      } else {
        for (var k = 0; k < width; ++k)
          dst[row1 + k] += dst[row0 + k];

        _InverseRow(dst, row0, width);
        _InverseRow(dst, row1, width);
      }
    } else {
      int row0 = 0, row1 = width;
      for (var k = 1; k < height; k += 2) {
        this._SubbandsToInterleaved(srcLevel, dst, row0, row1, width);
        _InverseRow(dst, row0, width);
        _InverseRow(dst, row1, width);
        row0 += width << 1;
        row1 += width << 1;
      }

      if ((height & 1) != 0) {
        this._SubbandsToInterleaved(srcLevel, dst, row0, -1, width);
        _InverseRow(dst, row0, width);
      }
    }

    for (var i = 0; i < 4; ++i)
      this._bands[srcLevel, i].Data = null;

    return dst;
  }

  private static void _InverseRow(int[] d, int o, int width) {
    if (width < FilterSize)
      return;

    var i = 2;
    d[o] -= (d[o + 1] + 1) >> 1;
    for (; i < width - 1; i += 2) {
      d[o + i] -= (d[o + i - 1] + d[o + i + 1] + 2) >> 2;
      d[o + i - 1] += (d[o + i - 2] + d[o + i] + 1) >> 1;
    }

    if ((width & 1) != 0) {
      d[o + i] -= (d[o + i - 1] + 1) >> 1;
      d[o + i - 1] += (d[o + i - 2] + d[o + i] + 1) >> 1;
    } else
      d[o + i - 1] += d[o + i - 2];
  }

  private void _SubbandsToInterleaved(int level, int[] dst, int lo, int hi, int width) {
    var ll = this._bands[level, 0];
    var hl = this._bands[level, 1];
    var lh = this._bands[level, 2];
    var hh = this._bands[level, 3];
    var half = width >> 1;
    for (var i = 0; i < half; ++i) {
      dst[lo++] = ll.Data![ll.Position++];
      dst[lo++] = hl.Data![hl.Position++];
      if (hi < 0)
        continue;

      dst[hi++] = lh.Data![lh.Position++];
      dst[hi++] = hh.Data![hh.Position++];
    }

    if ((width & 1) == 0)
      return;

    dst[lo] = ll.Data![ll.Position++];
    if (hi >= 0)
      dst[hi] = lh.Data![lh.Position++];
  }
}
