using System;
using System.IO;

namespace FileFormat.Codecs.H266;

internal enum H266AdaptationSetType {
  AdaptiveLoopFilter = 0,
  LumaMapping = 1,
  ScalingList = 2,
}

/// <summary>The filters an adaptation parameter set carries for the adaptive loop filter (clause 7.4.3.18).</summary>
internal sealed class H266AlfSet {

  internal const int LumaClasses = 25;
  internal const int LumaCoefficients = 12;
  internal const int ChromaCoefficients = 6;
  internal const int CrossCoefficients = 7;

  /// <summary>Per class of the luma filter, its coefficients and the numbers of its clipping values.</summary>
  internal readonly short[] Luma = new short[LumaClasses * LumaCoefficients];
  internal readonly byte[] LumaClip = new byte[LumaClasses * LumaCoefficients];

  internal int ChromaFilters = 1;
  internal readonly short[] Chroma = new short[8 * ChromaCoefficients];
  internal readonly byte[] ChromaClip = new byte[8 * ChromaCoefficients];

  /// <summary>Per chroma component, the filters that correct it from luma.</summary>
  internal readonly int[] CrossFilters = [1, 1];
  internal readonly short[][] Cross = [new short[4 * CrossCoefficients], new short[4 * CrossCoefficients]];

  internal static H266AlfSet Read(H266BitReader reader, bool hasChroma) {
    var set = new H266AlfSet();
    var hasLuma = reader.Flag();
    var hasChromaFilter = hasChroma && reader.Flag();
    Span<bool> hasCross = [hasChroma && reader.Flag(), hasChroma && reader.Flag()];
    if (hasLuma)
      set._ReadLuma(reader);

    if (hasChromaFilter) {
      var hasClipping = reader.Flag();
      set.ChromaFilters = reader.Ue(7, "alf_chroma_num_alt_filters_minus1") + 1;
      for (var i = 0; i < set.ChromaFilters; ++i) {
        var at = i * ChromaCoefficients;
        for (var j = 0; j < ChromaCoefficients; ++j)
          set.Chroma[at + j] = _ReadCoefficient(reader);
        for (var j = 0; hasClipping && j < ChromaCoefficients; ++j)
          set.ChromaClip[at + j] = (byte)reader.Int(2);
      }
    }

    for (var component = 0; component < 2; ++component) {
      if (!hasCross[component])
        continue;

      set.CrossFilters[component] = reader.Ue(3, "alf_cc_filters_signalled_minus1") + 1;
      for (var i = 0; i < set.CrossFilters[component] * CrossCoefficients; ++i) {
        var mapped = reader.Int(3);
        if (mapped != 0)
          set.Cross[component][i] = (short)(reader.Flag() ? -(1 << (mapped - 1)) : 1 << (mapped - 1));
      }
    }

    return set;
  }

  private void _ReadLuma(H266BitReader reader) {
    var hasClipping = reader.Flag();
    var count = reader.Ue(LumaClasses - 1, "alf_luma_num_filters_signalled_minus1") + 1;
    Span<int> filterOf = stackalloc int[LumaClasses];
    if (count > 1)
      foreach (ref var filter in filterOf) {
        filter = reader.Int(H266Math.CeilLog2(count));
        if (filter >= count)
          throw new InvalidDataException($"An H.266 loop filter class names filter {filter} of {count}.");
      }

    var coefficients = new short[count * LumaCoefficients];
    var clips = new byte[count * LumaCoefficients];
    foreach (ref var coefficient in coefficients.AsSpan())
      coefficient = _ReadCoefficient(reader);

    if (hasClipping)
      foreach (ref var clip in clips.AsSpan())
        clip = (byte)reader.Int(2);

    for (var i = 0; i < LumaClasses; ++i) {
      coefficients.AsSpan(filterOf[i] * LumaCoefficients, LumaCoefficients).CopyTo(this.Luma.AsSpan(i * LumaCoefficients));
      clips.AsSpan(filterOf[i] * LumaCoefficients, LumaCoefficients).CopyTo(this.LumaClip.AsSpan(i * LumaCoefficients));
    }
  }

  private static short _ReadCoefficient(H266BitReader reader) {
    var value = reader.Ue(128, "alf_coeff_abs");
    return (short)(value != 0 && reader.Flag() ? -value : value);
  }
}

/// <summary>The luma mapping an adaptation parameter set carries, before a bit depth is known (clause 7.4.3.19).</summary>
internal sealed class H266LumaMappingSet {

  internal int MinimumBin, MaximumBin, ChromaDelta;
  internal readonly int[] Deltas = new int[16];

  internal static H266LumaMappingSet Read(H266BitReader reader, bool hasChroma) {
    var set = new H266LumaMappingSet {
      MinimumBin = reader.Ue(15, "lmcs_min_bin_idx"),
      MaximumBin = 15 - reader.Ue(15, "lmcs_delta_max_bin_idx"),
    };
    var bits = reader.Ue(14, "lmcs_delta_cw_prec_minus1") + 1;
    if (set.MaximumBin < set.MinimumBin)
      throw new InvalidDataException("The luma mapping of an H.266 stream ends before the piece it begins with.");

    for (var i = set.MinimumBin; i <= set.MaximumBin; ++i)
      set.Deltas[i] = _ReadSigned(reader, bits);

    if (hasChroma)
      set.ChromaDelta = _ReadSigned(reader, 3);

    return set;
  }

  private static int _ReadSigned(H266BitReader reader, int bits) {
    var value = reader.Int(bits);
    return value != 0 && reader.Flag() ? -value : value;
  }
}

/// <summary>The tables of luma mapping with chroma scaling for one bit depth (clauses 7.4.3.19, 8.7.5.2 and 8.8.2).</summary>
internal sealed class H266LumaMapping {

  private readonly int[] _pivots = new int[17];
  private readonly int[] _chromaScales = new int[16];
  private readonly int _minimumBin;
  private readonly int _maximumBin;

  internal readonly ushort[] Forward;
  internal readonly ushort[] Inverse;

  internal H266LumaMapping(H266LumaMappingSet set, int bitDepth) {
    var range = 1 << bitDepth;
    var original = range / 16;
    var shift = bitDepth - 4;
    this._minimumBin = set.MinimumBin;
    this._maximumBin = set.MaximumBin;
    Span<int> scale = stackalloc int[16];
    Span<int> inverse = stackalloc int[16];
    for (var i = 0; i < 16; ++i) {
      var width = i >= set.MinimumBin && i <= set.MaximumBin ? original + set.Deltas[i] : 0;
      if (width < 0)
        throw new InvalidDataException("The luma mapping of an H.266 stream falls.");

      this._pivots[i + 1] = this._pivots[i] + width;
      scale[i] = ((width << 11) + (1 << (shift - 1))) >> shift;
      this._chromaScales[i] = 1 << 11;
      if (width == 0)
        continue;

      if (width + set.ChromaDelta <= 0)
        throw new InvalidDataException("The luma mapping of an H.266 stream has no scale for chroma.");

      inverse[i] = (original << 11) / width;
      this._chromaScales[i] = (original << 11) / (width + set.ChromaDelta);
    }

    if (this._pivots[16] >= range)
      throw new InvalidDataException("The luma mapping of an H.266 stream leaves the range of its samples.");

    this.Forward = new ushort[range];
    this.Inverse = new ushort[range];
    for (var sample = 0; sample < range; ++sample) {
      var bin = sample >> shift;
      this.Forward[sample] = (ushort)H266Math.ClipSample(
        this._pivots[bin] + (int)(((long)scale[bin] * (sample - bin * original) + (1 << 10)) >> 11), range - 1);
      bin = Math.Min(15, this._Bin(sample));
      this.Inverse[sample] = (ushort)H266Math.ClipSample(
        bin * original + (int)(((long)inverse[bin] * (sample - this._pivots[bin]) + (1 << 10)) >> 11), range - 1);
    }
  }

  /// <summary>The piece of the mapping a mapped sample lies in (clause 8.8.2.3).</summary>
  private int _Bin(int sample) {
    var bin = this._minimumBin;
    while (bin <= this._maximumBin && sample >= this._pivots[bin + 1])
      ++bin;

    return bin;
  }

  internal int ChromaScale(int averageLuma) => this._chromaScales[Math.Min(15, this._Bin(averageLuma))];
}

/// <summary>The scaling factors an adaptation parameter set carries (clause 7.4.3.20).</summary>
internal sealed class H266ScalingSet {

  private const int _FIRST_WITH_DC = 14;
  private readonly byte[][] _matrices = new byte[28][];
  private readonly byte[] _dc = new byte[28];

  internal static H266ScalingSet Read(H266BitReader reader, bool hasChroma) {
    var set = new H266ScalingSet();
    Span<int> coefficients = stackalloc int[64];
    for (var id = 0; id < 28; ++id) {
      var log2 = id < 2 ? 1 : id < 8 ? 2 : 3;
      var size = 1 << log2;
      var isCopy = true;
      var isPredicted = false;
      var delta = 0;
      var next = 0;
      coefficients.Clear();
      if (hasChroma || id % 3 == 2 || id == 27) {
        isCopy = reader.Flag();
        isPredicted = !isCopy && reader.Flag();
        if ((isCopy || isPredicted) && id is not (0 or 2 or 8))
          delta = reader.Ue(id < 2 ? id : id < 8 ? id - 2 : id - 8, "scaling_list_pred_id_delta");

        if (!isCopy) {
          if (id >= _FIRST_WITH_DC)
            next = reader.Se(-128, 127, "scaling_list_dc_coef");

          set._dc[id] = (byte)next;
          var scan = H266Scan.Diagonal(3, 3);
          for (var i = 0; i < size * size; ++i) {
            // The highest frequencies of 64-sample blocks are never coded.
            if (id <= 25 || scan.X[i] < 4 || scan.Y[i] < 4)
              next += reader.Se(-128, 127, "scaling_list_delta_coef");
            coefficients[i] = next;
          }
        }
      }

      var source = delta == 0 ? null : set._matrices[id - delta];
      var flat = isCopy || isPredicted ? 16 : 8;
      var baseDc = source == null ? flat : id - delta >= _FIRST_WITH_DC ? set._dc[id - delta] : source[0];
      set._dc[id] = (byte)(set._dc[id] + baseDc);
      var matrix = set._matrices[id] = new byte[size * size];
      var order = H266Scan.Diagonal(log2, log2);
      for (var i = 0; i < matrix.Length; ++i) {
        var at = order.Y[i] * size + order.X[i];
        matrix[at] = (byte)((source == null ? flat : source[at]) + coefficients[i]);
      }
    }

    return set;
  }

  /// <summary>Fills the factors <c>m[x][y]</c> of a transform block (clause 8.7.3).</summary>
  internal void Fill(Span<byte> factors, int stride, int log2Width, int log2Height, int component, bool isIntra, int columns, int rows) {
    var largest = Math.Max(log2Width, log2Height);
    var id = largest switch {
      1 => component - 1,
      6 when component == 0 => isIntra ? 26 : 27,
      6 => 20 + component + (isIntra ? 0 : 3),
      _ => 2 + 6 * (largest - 2) + component + (isIntra ? 0 : 3),
    };
    var matrix = this._matrices[id];
    var log2 = id < 2 ? 1 : id < 8 ? 2 : 3;
    for (var y = 0; y < rows; ++y)
    for (var x = 0; x < columns; ++x)
      factors[y * stride + x] = matrix[(_Scale(y, log2, log2Height) << log2) + _Scale(x, log2, log2Width)];

    if (id >= _FIRST_WITH_DC)
      factors[0] = this._dc[id];

    return;

    static int _Scale(int position, int log2, int log2Size) => log2 >= log2Size ? position << (log2 - log2Size) : position >> (log2Size - log2);
  }
}
