using System;
using System.Collections.Generic;
using FileFormat.Codecs.H263;

namespace FileFormat.Codecs.RealVideo;

/// <summary>Encodes one RealVideo 2 intra or predicted picture as one or more slices.</summary>
/// <remarks>
/// The writing half of the syntax <see cref="Rv20PictureDecoder"/> reads, restricted to a subset every
/// RealVideo 2 decoder must accept: a constant quantiser (no DQUANT), Annex I intra pictures with DC
/// prediction only (AC prediction is never switched on), predicted pictures of skipped, one-vector
/// and plain intra macroblocks, no four-vector macroblocks, no B pictures and rounding always on.
/// Predictors are computed by the same rules the decoder applies, including the restart of prediction
/// at every slice; a slice is closed once it passes <see cref="SliceBytes"/> so that each fits one
/// RealMedia packet.
/// </remarks>
internal sealed class Rv20PictureEncoder {

  /// <summary>A slice is closed at the first macroblock boundary past this many bytes.</summary>
  internal const int SliceBytes = 48_000;

  /// <summary>The largest picture RealMedia carries whole, in one packet, as one slice.</summary>
  internal const int WholePictureBytes = 65_521;

  private const int _UNAVAILABLE = 1024;

  private static readonly Dictionary<int, int> _InterSymbols = _Symbols(Rv20Tables.InterRun, Rv20Tables.InterLevel);
  private static readonly Dictionary<int, int> _IntraSymbols = _Symbols(Rv20Tables.IntraRun, Rv20Tables.IntraLevel);

  private readonly Rv20Frame _source;
  private readonly Rv20Frame? _reference;
  private readonly int _quantiser;
  private readonly int _chromaQuantiser;
  private readonly int _sequence;
  private readonly int _macroblockWidth;
  private readonly int _macroblockHeight;
  private readonly short[] _dcLuma;
  private readonly short[] _dcCb;
  private readonly short[] _dcCr;
  private readonly int _lumaGrid;
  private readonly int _chromaGrid;
  private readonly short[] _vectorX;
  private readonly short[] _vectorY;
  private readonly int _motionStride;

  private int _x;
  private int _y;
  private int _resyncX;
  private bool _firstSliceLine;

  internal Rv20PictureEncoder(Rv20Frame source, int quantiser, Rv20Frame? reference, int sequence) {
    this._source = source;
    this._reference = reference;
    this._quantiser = quantiser;
    this._chromaQuantiser = Rv20Tables.ChromaQuantiser[quantiser];
    this._sequence = sequence;
    this._macroblockWidth = source.MacroblockWidth;
    this._macroblockHeight = source.MacroblockHeight;
    this._lumaGrid = this._macroblockWidth * 2 + 1;
    this._chromaGrid = this._macroblockWidth + 1;
    this._dcLuma = new short[this._lumaGrid * (this._macroblockHeight * 2 + 1)];
    this._dcCb = new short[this._chromaGrid * (this._macroblockHeight + 1)];
    this._dcCr = new short[this._dcCb.Length];
    this._dcLuma.AsSpan().Fill(_UNAVAILABLE);
    this._dcCb.AsSpan().Fill(_UNAVAILABLE);
    this._dcCr.AsSpan().Fill(_UNAVAILABLE);
    this._motionStride = source.MotionStride;
    this._vectorX = new short[source.MotionX.Length];
    this._vectorY = new short[source.MotionY.Length];
  }

  private bool _IsIntra => this._reference == null;

  /// <summary>Encodes the picture; <paramref name="sliceOffsets"/> receives where each slice begins.</summary>
  internal byte[] Encode(out int[] sliceOffsets) {
    var total = this._macroblockWidth * this._macroblockHeight;
    var slices = new List<byte[]>();
    var writer = this._BeginSlice(0);

    for (var address = 0; address < total; ++address) {
      if (address != 0 && writer.BitCount > SliceBytes * 8) {
        slices.Add(writer.ToArray());
        writer = this._BeginSlice(address);
      }

      this._x = address % this._macroblockWidth;
      this._y = address / this._macroblockWidth;
      if (this._IsIntra)
        this._EncodeIntraMacroblock(writer, advanced: true);
      else
        this._EncodePredictedMacroblock(writer);

      if (this._x + 1 == this._macroblockWidth ? this._resyncX == 0 : this._x + 1 == this._resyncX)
        this._firstSliceLine = false;
    }

    slices.Add(writer.ToArray());

    // A picture of several slices must be cut into several RealMedia packets at those slices; one
    // short enough to travel whole would reach the decoder with its slice table saying "one". Pad the
    // last slice with the zeroes a slice may end with until it cannot travel whole.
    var length = 0;
    foreach (var slice in slices)
      length += slice.Length;
    if (slices.Count > 1 && length <= WholePictureBytes) {
      var last = slices[^1];
      Array.Resize(ref last, last.Length + WholePictureBytes + 1 - length);
      slices[^1] = last;
      length = WholePictureBytes + 1;
    }

    var result = new byte[length];
    sliceOffsets = new int[slices.Count];
    var at = 0;
    for (var i = 0; i < slices.Count; ++i) {
      sliceOffsets[i] = at;
      slices[i].CopyTo(result, at);
      at += slices[i].Length;
    }

    return result;
  }

  /// <summary>Writes a slice header and resets the predictors, as the decoder resets them.</summary>
  private H263BitWriter _BeginSlice(int firstMacroblock) {
    var writer = new H263BitWriter();
    writer.Write(this._IsIntra ? 1 : 2, 2);
    writer.WriteBit(0);
    writer.Write(this._quantiser, 5);
    writer.Write(this._sequence & 0xFF, 8);
    writer.Write(firstMacroblock, Rv20Tables.MacroblockAddressBits(this._macroblockWidth * this._macroblockHeight));
    writer.WriteBit(0); // rounding on
    this._resyncX = firstMacroblock % this._macroblockWidth;
    this._firstSliceLine = true;
    return writer;
  }

  // ============================================================================================
  // Macroblocks
  // ============================================================================================

  private void _EncodeIntraMacroblock(H263BitWriter writer, bool advanced) {
    Span<short> levels = stackalloc short[6 * 64];
    var pattern = 0;
    for (var n = 0; n < 6; ++n) {
      var block = levels.Slice(n * 64, 64);
      if (advanced ? this._QuantiseAdvancedIntra(n, block) : this._QuantisePlainIntra(n, block))
        pattern |= 32 >> n;
    }

    var chroma = pattern & 3;
    if (advanced) {
      _WriteSymbol(writer, Rv20Tables.IntraMcbpc, chroma);
      writer.WriteBit(0); // no AC prediction
    } else {
      writer.WriteBit(0); // not skipped
      _WriteSymbol(writer, Rv20Tables.InterMcbpc, 4 | chroma);
    }

    _WriteSymbol(writer, Rv20Tables.Cbpy, pattern >> 2);
    for (var n = 0; n < 6; ++n) {
      var block = levels.Slice(n * 64, 64);
      if (!advanced)
        writer.Write(_IntraDcCode(block[0]), 8);
      if ((pattern & (32 >> n)) != 0)
        _WriteCoefficients(writer, block, advanced ? 0 : 1, advanced ? _IntraSymbols : _InterSymbols,
          advanced ? Rv20Tables.IntraCoefficient : Rv20Tables.InterCoefficient);
    }

    this._SetVector(0, 0);
  }

  private void _EncodePredictedMacroblock(H263BitWriter writer) {
    var (predX, predY) = Rv20PictureDecoder.PredictVector(
      this._vectorX, this._vectorY, this._motionStride, this._MotionIndex(), 0, this._firstSliceLine, this._x == this._resyncX);
    var (mx, my, cost) = this._Search(predX, predY);

    if (this._IntraCost() + 500 < cost) {
      this._EncodeIntraMacroblock(writer, advanced: false);
      return;
    }

    Span<byte> prediction = stackalloc byte[384];
    this._Predict(mx, my, prediction);

    Span<short> levels = stackalloc short[6 * 64];
    var pattern = 0;
    for (var n = 0; n < 6; ++n)
      if (this._QuantiseInter(n, prediction, levels.Slice(n * 64, 64)))
        pattern |= 32 >> n;

    if (pattern == 0 && mx == 0 && my == 0) {
      writer.WriteBit(1);
      this._SetVector(0, 0);
      return;
    }

    writer.WriteBit(0);
    _WriteSymbol(writer, Rv20Tables.InterMcbpc, pattern & 3);
    _WriteSymbol(writer, Rv20Tables.Cbpy, (pattern >> 2) ^ 0xF);
    _WriteVector(writer, mx - predX);
    _WriteVector(writer, my - predY);
    for (var n = 0; n < 6; ++n)
      if ((pattern & (32 >> n)) != 0)
        _WriteCoefficients(writer, levels.Slice(n * 64, 64), 0, _InterSymbols, Rv20Tables.InterCoefficient);

    this._SetVector(mx, my);
  }

  private int _MotionIndex() => (this._y * 2) * this._motionStride + this._x * 2;

  private void _SetVector(int x, int y) {
    var at = this._MotionIndex();
    this._vectorX[at] = this._vectorX[at + 1] = this._vectorX[at + this._motionStride] = this._vectorX[at + this._motionStride + 1] = (short)x;
    this._vectorY[at] = this._vectorY[at + 1] = this._vectorY[at + this._motionStride] = this._vectorY[at + this._motionStride + 1] = (short)y;
  }

  // ============================================================================================
  // Motion search
  // ============================================================================================

  /// <summary>
  /// A small diamond search in whole samples from the better of the predictor and zero, refined to half
  /// samples. Every vector stays within the -32..31 half samples the baseline vector range wraps at.
  /// </summary>
  private (int X, int Y, int Cost) _Search(int predX, int predY) {
    var bestX = 0;
    var bestY = 0;
    var best = this._Cost(0, 0);
    var startX = Math.Clamp(predX & ~1, -32, 30);
    var startY = Math.Clamp(predY & ~1, -32, 30);
    if (startX != 0 || startY != 0) {
      var cost = this._Cost(startX, startY);
      if (cost < best)
        (bestX, bestY, best) = (startX, startY, cost);
    }

    ReadOnlySpan<(int X, int Y)> diamond = [(2, 0), (-2, 0), (0, 2), (0, -2)];
    for (var step = 0; step < 16; ++step) {
      var moved = false;
      foreach (var (dx, dy) in diamond) {
        var x = bestX + dx;
        var y = bestY + dy;
        if (x is < -32 or > 30 || y is < -32 or > 30)
          continue;
        var cost = this._Cost(x, y);
        if (cost < best) {
          (bestX, bestY, best) = (x, y, cost);
          moved = true;
        }
      }

      if (!moved)
        break;
    }

    var centreX = bestX;
    var centreY = bestY;
    for (var dy = -1; dy <= 1; ++dy)
      for (var dx = -1; dx <= 1; ++dx) {
        var x = centreX + dx;
        var y = centreY + dy;
        if ((dx == 0 && dy == 0) || x is < -32 or > 31 || y is < -32 or > 31)
          continue;
        var cost = this._Cost(x, y);
        if (cost < best)
          (bestX, bestY, best) = (x, y, cost);
      }

    return (bestX, bestY, best);
  }

  private int _Cost(int mx, int my) {
    Span<byte> prediction = stackalloc byte[256];
    var baseX = this._x * 16;
    var baseY = this._y * 16;
    Rv20MotionCompensation.Predict(prediction, 16, 0, 0, this._reference!.Luma, this._reference.LumaStride,
      this._reference.MacroblockHeight * 16, baseX + (mx >> 1), baseY + (my >> 1), mx & 1, my & 1, 16, rounding: true);
    var sum = 0;
    var stride = this._source.LumaStride;
    for (var y = 0; y < 16; ++y)
      for (var x = 0; x < 16; ++x)
        sum += Math.Abs(this._source.Luma[(baseY + y) * stride + baseX + x] - prediction[y * 16 + x]);
    return sum;
  }

  private int _IntraCost() {
    var stride = this._source.LumaStride;
    var origin = this._y * 16 * stride + this._x * 16;
    var mean = 0;
    for (var y = 0; y < 16; ++y)
      for (var x = 0; x < 16; ++x)
        mean += this._source.Luma[origin + y * stride + x];
    mean = (mean + 128) >> 8;
    var sum = 0;
    for (var y = 0; y < 16; ++y)
      for (var x = 0; x < 16; ++x)
        sum += Math.Abs(this._source.Luma[origin + y * stride + x] - mean);
    return sum;
  }

  /// <summary>The prediction the decoder forms for a one-vector macroblock: luma, then Cb, then Cr.</summary>
  private void _Predict(int mx, int my, Span<byte> prediction) {
    var reference = this._reference!;
    var baseX = this._x * 16;
    var baseY = this._y * 16;
    Rv20MotionCompensation.Predict(prediction[..256], 16, 0, 0, reference.Luma, reference.LumaStride,
      reference.MacroblockHeight * 16, baseX + (mx >> 1), baseY + (my >> 1), mx & 1, my & 1, 16, rounding: true);
    var halfX = (mx & 3) != 0 ? 1 : 0;
    var halfY = (my & 3) != 0 ? 1 : 0;
    var sourceX = (baseX + (mx >> 1)) >> 1;
    var sourceY = (baseY + (my >> 1)) >> 1;
    Rv20MotionCompensation.Predict(prediction.Slice(256, 64), 8, 0, 0, reference.Cb, reference.ChromaStride,
      reference.MacroblockHeight * 8, sourceX, sourceY, halfX, halfY, 8, rounding: true);
    Rv20MotionCompensation.Predict(prediction.Slice(320, 64), 8, 0, 0, reference.Cr, reference.ChromaStride,
      reference.MacroblockHeight * 8, sourceX, sourceY, halfX, halfY, 8, rounding: true);
  }

  // ============================================================================================
  // Quantisation
  // ============================================================================================

  private void _Samples(int n, Span<int> samples) {
    var source = this._source;
    var (plane, stride, origin) = n switch {
      < 4 => (source.Luma, source.LumaStride,
        (this._y * 16 + (n >> 1) * 8) * source.LumaStride + this._x * 16 + (n & 1) * 8),
      4 => (source.Cb, source.ChromaStride, this._y * 8 * source.ChromaStride + this._x * 8),
      _ => (source.Cr, source.ChromaStride, this._y * 8 * source.ChromaStride + this._x * 8),
    };
    for (var y = 0; y < 8; ++y)
      for (var x = 0; x < 8; ++x)
        samples[y * 8 + x] = plane[origin + y * stride + x];
  }

  /// <summary>Annex I levels: DC as a difference from its neighbours' reconstructed DC, AC as level·2Q.</summary>
  private bool _QuantiseAdvancedIntra(int n, Span<short> levels) {
    Span<int> samples = stackalloc int[64];
    Span<double> coefficients = stackalloc double[64];
    this._Samples(n, samples);
    H263ForwardDct.Transform(samples, coefficients);

    var quantiser = n < 4 ? this._quantiser : this._chromaQuantiser;
    short[] dc;
    int at, wrap, scale;
    if (n < 4) {
      wrap = this._lumaGrid;
      at = (this._y * 2 + (n >> 1) + 1) * wrap + this._x * 2 + (n & 1) + 1;
      dc = this._dcLuma;
      scale = Rv20Tables.AdvancedIntraDcScale[this._quantiser];
    } else {
      wrap = this._chromaGrid;
      at = (this._y + 1) * wrap + this._x + 1;
      dc = n == 4 ? this._dcCb : this._dcCr;
      scale = Rv20Tables.AdvancedIntraDcScale[this._chromaQuantiser];
    }

    int left = dc[at - 1];
    int above = dc[at - wrap];
    if (this._firstSliceLine && n != 3) {
      if (n != 2)
        above = _UNAVAILABLE;
      if (n != 1 && this._x == this._resyncX)
        left = _UNAVAILABLE;
    }

    var prediction = left != _UNAVAILABLE && above != _UNAVAILABLE ? (left + above) >> 1
      : left != _UNAVAILABLE ? left : above;

    var dcLevel = (int)Math.Round((coefficients[0] - prediction) / scale, MidpointRounding.AwayFromZero);
    dcLevel = Math.Clamp(dcLevel, -1023, 1023);
    var reconstructed = dcLevel * scale + prediction;
    dc[at] = (short)(reconstructed < 0 ? 0 : reconstructed | 1);

    levels[0] = (short)dcLevel;
    var coded = dcLevel != 0;
    for (var i = 1; i < 64; ++i) {
      var raster = Rv20Tables.ZigZag[i];
      var magnitude = Math.Abs(coefficients[raster]);
      var level = Math.Min(1023, (int)((magnitude + quantiser) / (2 * quantiser)));
      levels[i] = (short)(coefficients[raster] < 0 ? -level : level);
      coded |= level != 0;
    }

    return coded;
  }

  /// <summary>A plain H.263 intra block of a predicted picture: an 8-bit DC and level·2Q±(Q−1|1) AC.</summary>
  private bool _QuantisePlainIntra(int n, Span<short> levels) {
    Span<int> samples = stackalloc int[64];
    Span<double> coefficients = stackalloc double[64];
    this._Samples(n, samples);
    H263ForwardDct.Transform(samples, coefficients);

    var quantiser = n < 4 ? this._quantiser : this._chromaQuantiser;
    levels[0] = (short)Math.Clamp((int)Math.Round(coefficients[0] / 8, MidpointRounding.AwayFromZero), 1, 254);
    return _QuantiseResidual(coefficients, levels, quantiser, 1);
  }

  private bool _QuantiseInter(int n, ReadOnlySpan<byte> prediction, Span<short> levels) {
    Span<int> samples = stackalloc int[64];
    Span<double> coefficients = stackalloc double[64];
    this._Samples(n, samples);
    var offset = n < 4 ? (n >> 1) * 128 + (n & 1) * 8 : n == 4 ? 256 : 320;
    var stride = n < 4 ? 16 : 8;
    for (var y = 0; y < 8; ++y)
      for (var x = 0; x < 8; ++x)
        samples[y * 8 + x] -= prediction[offset + y * stride + x];
    H263ForwardDct.Transform(samples, coefficients);
    return _QuantiseResidual(coefficients, levels, n < 4 ? this._quantiser : this._chromaQuantiser, 0);
  }

  /// <summary>H.263 levels for scan positions from <paramref name="first"/> on, reconstructed as level·2Q±(Q−1|1).</summary>
  private static bool _QuantiseResidual(ReadOnlySpan<double> coefficients, Span<short> levels, int quantiser, int first) {
    var addend = (quantiser - 1) | 1;
    var coded = false;
    for (var i = first; i < 64; ++i) {
      var raster = Rv20Tables.ZigZag[i];
      var magnitude = Math.Abs(coefficients[raster]);
      var level = magnitude <= addend ? 0 : Math.Min(1023, (int)((magnitude - addend + quantiser) / (2 * quantiser)));
      levels[i] = (short)(coefficients[raster] < 0 ? -level : level);
      coded |= level != 0;
    }

    return coded;
  }

  // ============================================================================================
  // Writing
  // ============================================================================================

  private static int _IntraDcCode(int level) => level == 128 ? 255 : level;

  private static void _WriteSymbol(H263BitWriter writer, Rv20Vlc table, int symbol)
    => writer.Write(table.Codes[symbol], table.CodeLengths[symbol]);

  private static void _WriteVector(H263BitWriter writer, int difference) {
    var wrapped = ((difference + 32) & 63) - 32;
    _WriteSymbol(writer, Rv20Tables.MotionVector, Math.Abs(wrapped));
    if (wrapped != 0)
      writer.WriteBit(wrapped < 0 ? 1 : 0);
  }

  /// <summary>Writes the run-level codes of scan positions from <paramref name="first"/> on.</summary>
  private static void _WriteCoefficients(
    H263BitWriter writer, ReadOnlySpan<short> levels, int first, Dictionary<int, int> symbols, Rv20Vlc table) {
    var last = 63;
    while (last >= first && levels[last] == 0)
      --last;

    var run = 0;
    for (var i = first; i <= last; ++i) {
      int level = levels[i];
      if (level == 0) {
        ++run;
        continue;
      }

      var isLast = i == last;
      var magnitude = Math.Abs(level);
      if (symbols.TryGetValue(_Key(isLast, run, magnitude), out var symbol)) {
        _WriteSymbol(writer, table, symbol);
        writer.WriteBit(level < 0 ? 1 : 0);
      } else {
        _WriteSymbol(writer, table, Rv20Tables.CoefficientEscape);
        writer.WriteBit(isLast ? 1 : 0);
        writer.Write(run, 6);
        if (magnitude <= 127) {
          writer.Write(level & 0xFF, 8);
        } else {
          writer.Write(0x80, 8);
          writer.Write(level & 31, 5);
          writer.Write((level >> 5) & 63, 6);
        }
      }

      run = 0;
    }
  }

  private static int _Key(bool last, int run, int level) => (last ? 1 << 20 : 0) | (run << 12) | level;

  private static Dictionary<int, int> _Symbols(byte[] runs, byte[] levels) {
    var result = new Dictionary<int, int>();
    for (var symbol = 0; symbol < runs.Length; ++symbol)
      result[_Key(symbol >= Rv20Tables.CoefficientFirstLast, runs[symbol], levels[symbol])] = symbol;
    return result;
  }
}
