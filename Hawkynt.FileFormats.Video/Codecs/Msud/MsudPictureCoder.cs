using System;
using System.Collections.Generic;
using System.IO;

namespace FileFormat.Codecs.Msud;

/// <summary>
/// The coded picture of the MSU Lossless Video Codec's 4:2:0 modes, in both directions: key frames
/// (spatially predicted planes) and predicted frames (block motion over two half-sample references
/// plus residual planes). Planes are kept in bitstream order: luma, then the first coded chroma plane
/// (Cr), then the second (Cb). See <c>Codecs/Msud.md</c>.
/// </summary>
internal sealed class MsudPictureCoder {

  /// <summary>The key-frame model byte the 0.6.0 encoder writes; 0 means the same coder.</summary>
  internal const byte ContextModel = 2;

  private const byte _FREQUENCY_MODEL = 1;
  private const int _MACROBLOCK = 16;
  private const int _BLOCK = 8;

  private readonly int _width;
  private readonly int _height;
  private readonly int _chromaWidth;
  private readonly int _chromaHeight;
  private readonly int _macroblocksAcross;
  private readonly int _macroblocks;

  // Residual models of predicted frames: they adapt from key frame to key frame.
  private readonly MsudContextModel _lumaModel = MsudContextModel.ForLuma();
  private readonly MsudContextModel _firstChromaModel = MsudContextModel.ForChroma();
  private readonly MsudContextModel _secondChromaModel = MsudContextModel.ForChroma();

  private byte[][]? _last;
  private byte[][][]? _olderPhases;

  /// <param name="width">The coded width (twice the picture's for the interlaced mode).</param>
  /// <param name="height">The coded height (half the picture's for the interlaced mode).</param>
  internal MsudPictureCoder(int width, int height) {
    this._width = width;
    this._height = height;
    this._chromaWidth = width / 2;
    this._chromaHeight = height / 2;
    this._macroblocksAcross = (width + _MACROBLOCK - 1) / _MACROBLOCK;
    this._macroblocks = this._macroblocksAcross * ((height + _MACROBLOCK - 1) / _MACROBLOCK);
  }

  /// <summary>Whether predicted frames can exist at this size; the vendor walks whole 8x8 blocks.</summary>
  internal bool CanPredict => this._width % _BLOCK == 0 && this._height % _BLOCK == 0;

  internal int LumaSize => this._width * this._height;

  internal int ChromaSize => this._chromaWidth * this._chromaHeight;

  // ============================================================================================
  // Decoding
  // ============================================================================================

  /// <summary>Decodes one picture into its three planes, in bitstream order.</summary>
  internal byte[][] Decode(ReadOnlySpan<byte> packet, bool keyFrame) {
    if (keyFrame)
      return this._DecodeKey(packet);
    if (this._last == null)
      throw new InvalidDataException("An MSUD predicted frame arrived before any key frame.");
    if (!this.CanPredict)
      throw new InvalidDataException(
        $"An MSUD predicted frame at {this._width}x{this._height}: the vendor codes predicted frames in whole 8x8 blocks only.");
    return this._DecodePredicted(packet);
  }

  private byte[][] _DecodeKey(ReadOnlySpan<byte> packet) {
    if (packet.Length < 16)
      throw new InvalidDataException($"An MSUD key frame of {packet.Length} bytes is shorter than its model byte and three coded planes.");

    var model = packet[0];
    if (model == _FREQUENCY_MODEL)
      throw new NotSupportedException(
        "MSUD key frame coded with model 1, the frequency-table coder the 0.6.0 encoder writes only when its ModelNumber option is 1; it is not implemented.");
    if (model > ContextModel)
      throw new InvalidDataException($"MSUD key frame names model {model}; the vendor decoder knows 0, 1 and 2.");

    var luma = new byte[this.LumaSize];
    var first = new byte[this.ChromaSize];
    var second = new byte[this.ChromaSize];
    var position = 1;
    position += MsudResidualCoder.Decode(packet, position, MsudContextModel.ForLuma(), luma, this._width);
    var chroma = MsudContextModel.ForChroma();
    position += MsudResidualCoder.Decode(packet, position, chroma, first, this._chromaWidth);
    MsudResidualCoder.Decode(packet, position, chroma, second, this._chromaWidth);

    MsudPrediction.Reconstruct(luma, this._width, this._height);
    MsudPrediction.Reconstruct(first, this._chromaWidth, this._chromaHeight);
    MsudPrediction.Reconstruct(second, this._chromaWidth, this._chromaHeight);

    this._ResetPredictedModels();
    return this._last = [luma, first, second];
  }

  private byte[][] _DecodePredicted(ReadOnlySpan<byte> packet) {
    var current = this._PhasesOfLast();
    var older = this._olderPhases ?? current;

    var position = 0;
    var flags = _ReadSymbols(packet, ref position, (this._macroblocks + 7) >> 3);
    var split = new bool[this._macroblocks];
    var blocks = 0;
    for (var m = 0; m < this._macroblocks; ++m) {
      split[m] = (flags[m >> 3] >> (m & 7) & 1) != 0;
      blocks += split[m] ? 4 : 1;
    }

    var data = _ReadSymbols(packet, ref position, blocks * 3);
    var (references, vectors) = this._Unpack(data, split, blocks);

    var luma = new byte[this.LumaSize];
    var first = new byte[this.ChromaSize];
    var second = new byte[this.ChromaSize];
    position += MsudResidualCoder.Decode(packet, position, this._lumaModel, luma, this._width);
    position += MsudResidualCoder.Decode(packet, position, this._firstChromaModel, first, this._chromaWidth);
    MsudResidualCoder.Decode(packet, position, this._secondChromaModel, second, this._chromaWidth);

    this._Compensate(luma, first, second, split, references, vectors, current, older, add: true);

    this._olderPhases = current;
    return this._last = [luma, first, second];
  }

  private static byte[] _ReadSymbols(ReadOnlySpan<byte> packet, ref int position, int count) {
    var decoder = new MsudRangeDecoder(packet, position, skipFirst: true);
    var models = new[] { new MsudSymbolModel(), new MsudSymbolModel() };
    var symbols = new byte[count];
    var previous = 0;
    for (var i = 0; i < count; ++i)
      previous = symbols[i] = (byte)decoder.DecodeSymbol(models[previous == 0 ? 0 : 1]);
    position += decoder.Consumed;
    return symbols;
  }

  private (int[] References, (int X, int Y)[] Vectors) _Unpack(byte[] data, bool[] split, int blocks) {
    var references = new int[blocks];
    var vectors = new (int X, int Y)[blocks];
    for (var i = 0; i < blocks; ++i)
      references[i] = (sbyte)data[i];
    for (var i = 0; i < blocks; ++i)
      vectors[i] = ((sbyte)data[blocks + 2 * i], (sbyte)data[blocks + 2 * i + 1]);

    foreach (var reference in references)
      if (reference is < 0 or > 7)
        throw new InvalidDataException($"An MSUD block names reference plane {reference}; there are eight (two pictures, four phases).");

    for (int m = 0, block = 0; m < this._macroblocks; ++m) {
      var mx = m % this._macroblocksAcross * _MACROBLOCK;
      var my = m / this._macroblocksAcross * _MACROBLOCK;
      var count = split[m] ? 4 : 1;
      for (var j = 0; j < count; ++j, ++block) {
        var size = split[m] ? _BLOCK : _MACROBLOCK;
        var x = mx + (split[m] ? (j & 1) * _BLOCK : 0);
        var y = my + (split[m] ? (j >> 1) * _BLOCK : 0);
        this._RequireInside(x, y, size, vectors[block]);
      }
    }

    return (references, vectors);
  }

  private void _RequireInside(int x, int y, int size, (int X, int Y) vector) {
    var right = Math.Min(x + size, this._width);
    var bottom = Math.Min(y + size, this._height);
    if (x + vector.X < -MsudPrediction.Margin || right + vector.X > this._width + MsudPrediction.Margin
        || y + vector.Y < -MsudPrediction.Margin || bottom + vector.Y > this._height + MsudPrediction.Margin)
      throw new InvalidDataException(
        $"An MSUD vector ({vector.X}, {vector.Y}) at ({x}, {y}) reaches past the {MsudPrediction.Margin}-sample edge the vendor extends its references by.");
  }

  /// <summary>
  /// Adds (decoding) or subtracts (encoding) the block prediction to or from the residual planes, in
  /// place, walking 8x8 luma blocks with their 4x4 chroma blocks.
  /// </summary>
  private void _Compensate(
    byte[] luma, byte[] first, byte[] second, bool[] split, int[] references, (int X, int Y)[] vectors,
    byte[][][] current, byte[][][] older, bool add) {
    var firstBlock = new int[this._macroblocks];
    for (int m = 0, block = 0; m < this._macroblocks; ++m) {
      firstBlock[m] = block;
      block += split[m] ? 4 : 1;
    }

    var lumaStride = this._width + 2 * MsudPrediction.Margin;
    var chromaStride = this._chromaWidth + 2 * MsudPrediction.Margin;
    for (var by = 0; by < this._height; by += _BLOCK)
    for (var bx = 0; bx < this._width; bx += _BLOCK) {
      var m = (by >> 4) * this._macroblocksAcross + (bx >> 4);
      var block = firstBlock[m] + (split[m] ? ((by & 8) >> 2) + ((bx & 8) >> 3) : 0);
      var (vx, vy) = vectors[block];
      var reference = references[block];
      var phases = reference < 4 ? current : older;
      var phase = reference & 3;

      _Apply(luma, this._width, bx, by, _BLOCK, phases[0][phase], lumaStride, bx + vx, by + vy, add);
      var cx = bx >> 1;
      var cy = by >> 1;
      var hx = vx / 2;
      var hy = vy / 2;
      _Apply(first, this._chromaWidth, cx, cy, _BLOCK / 2, phases[1][phase], chromaStride, cx + hx, cy + hy, add);
      _Apply(second, this._chromaWidth, cx, cy, _BLOCK / 2, phases[2][phase], chromaStride, cx + hx, cy + hy, add);
    }
  }

  private static void _Apply(byte[] plane, int width, int x, int y, int size, byte[] reference, int stride, int rx, int ry, bool add) {
    for (var row = 0; row < size; ++row) {
      var target = (y + row) * width + x;
      var source = (ry + row + MsudPrediction.Margin) * stride + rx + MsudPrediction.Margin;
      for (var column = 0; column < size; ++column)
        plane[target + column] = add
          ? unchecked((byte)(plane[target + column] + reference[source + column]))
          : unchecked((byte)(plane[target + column] - reference[source + column]));
    }
  }

  private byte[][][] _PhasesOfLast() => [
    MsudPrediction.Phases(this._last![0], this._width, this._height),
    MsudPrediction.Phases(this._last[1], this._chromaWidth, this._chromaHeight),
    MsudPrediction.Phases(this._last[2], this._chromaWidth, this._chromaHeight),
  ];

  private void _ResetPredictedModels() {
    this._lumaModel.Reset();
    this._firstChromaModel.Reset();
    this._secondChromaModel.Reset();
  }

  // ============================================================================================
  // Encoding
  // ============================================================================================

  /// <summary>Whether the next picture may be coded as a predicted frame.</summary>
  internal bool CanPredictNext => this._last != null && this.CanPredict;

  /// <summary>Codes one picture given as its three planes in bitstream order.</summary>
  internal byte[] Encode(byte[][] planes, bool keyFrame, int searchRange) {
    var output = new List<byte>();
    if (keyFrame || !this.CanPredictNext) {
      output.Add(ContextModel);
      var residuals = new byte[this.LumaSize];
      MsudPrediction.Residuals(planes[0], residuals, this._width, this._height);
      MsudResidualCoder.Encode(output, MsudContextModel.ForLuma(), residuals, this._width);

      var chroma = MsudContextModel.ForChroma();
      var chromaResiduals = new byte[this.ChromaSize];
      MsudPrediction.Residuals(planes[1], chromaResiduals, this._chromaWidth, this._chromaHeight);
      MsudResidualCoder.Encode(output, chroma, chromaResiduals, this._chromaWidth);
      MsudPrediction.Residuals(planes[2], chromaResiduals, this._chromaWidth, this._chromaHeight);
      MsudResidualCoder.Encode(output, chroma, chromaResiduals, this._chromaWidth);

      this._ResetPredictedModels();
      this._last = [(byte[])planes[0].Clone(), (byte[])planes[1].Clone(), (byte[])planes[2].Clone()];
      return output.ToArray();
    }

    var current = this._PhasesOfLast();
    var (references, vectors) = this._Search(planes[0], current[0], searchRange);
    var split = new bool[this._macroblocks];

    _WriteSymbols(output, new byte[(this._macroblocks + 7) >> 3]);
    var data = new byte[this._macroblocks * 3];
    for (var m = 0; m < this._macroblocks; ++m) {
      data[m] = (byte)references[m];
      data[this._macroblocks + 2 * m] = unchecked((byte)vectors[m].X);
      data[this._macroblocks + 2 * m + 1] = unchecked((byte)vectors[m].Y);
    }
    _WriteSymbols(output, data);

    var luma = (byte[])planes[0].Clone();
    var first = (byte[])planes[1].Clone();
    var second = (byte[])planes[2].Clone();
    this._Compensate(luma, first, second, split, references, vectors, current, current, add: false);
    MsudResidualCoder.Encode(output, this._lumaModel, luma, this._width);
    MsudResidualCoder.Encode(output, this._firstChromaModel, first, this._chromaWidth);
    MsudResidualCoder.Encode(output, this._secondChromaModel, second, this._chromaWidth);

    this._olderPhases = current;
    this._last = [(byte[])planes[0].Clone(), (byte[])planes[1].Clone(), (byte[])planes[2].Clone()];
    return output.ToArray();
  }

  private static void _WriteSymbols(List<byte> output, byte[] symbols) {
    var encoder = new MsudRangeEncoder(output);
    var models = new[] { new MsudSymbolModel(), new MsudSymbolModel() };
    var previous = 0;
    foreach (var symbol in symbols) {
      encoder.EncodeSymbol(models[previous == 0 ? 0 : 1], symbol);
      previous = symbol;
    }
    encoder.Finish();
  }

  /// <summary>
  /// One vector a macroblock against the last picture: the whole-sample offset within
  /// <paramref name="range"/> with the least absolute luma difference, then the best of the three
  /// half-sample phases at it. Ties keep the smaller offset, so a still picture codes nought vectors.
  /// </summary>
  private (int[] References, (int X, int Y)[] Vectors) _Search(byte[] luma, byte[][] phases, int range) {
    var references = new int[this._macroblocks];
    var vectors = new (int X, int Y)[this._macroblocks];
    var stride = this._width + 2 * MsudPrediction.Margin;
    for (var m = 0; m < this._macroblocks; ++m) {
      var x = m % this._macroblocksAcross * _MACROBLOCK;
      var y = m / this._macroblocksAcross * _MACROBLOCK;
      var size = Math.Min(_MACROBLOCK, this._width - x);
      var rows = Math.Min(_MACROBLOCK, this._height - y);
      var best = _Difference(luma, this._width, x, y, size, rows, phases[0], stride, x, y, int.MaxValue);
      var bestVector = (X: 0, Y: 0);
      var bestPhase = 0;
      if (best != 0) {
        for (var dy = -range; dy <= range; ++dy)
        for (var dx = -range; dx <= range; ++dx) {
          if (!this._Inside(x, y, size, rows, dx, dy))
            continue;
          var cost = _Difference(luma, this._width, x, y, size, rows, phases[0], stride, x + dx, y + dy, best);
          if (cost < best || cost == best && Math.Abs(dx) + Math.Abs(dy) < Math.Abs(bestVector.X) + Math.Abs(bestVector.Y)) {
            best = cost;
            bestVector = (dx, dy);
          }
        }

        for (var phase = 1; phase < 4; ++phase) {
          var cost = _Difference(luma, this._width, x, y, size, rows, phases[phase], stride, x + bestVector.X, y + bestVector.Y, best);
          if (cost < best) {
            best = cost;
            bestPhase = phase;
          }
        }
      }

      references[m] = bestPhase;
      vectors[m] = bestVector;
    }
    return (references, vectors);
  }

  private bool _Inside(int x, int y, int size, int rows, int dx, int dy)
    => x + dx >= -MsudPrediction.Margin && x + size + dx <= this._width + MsudPrediction.Margin
       && y + dy >= -MsudPrediction.Margin && y + rows + dy <= this._height + MsudPrediction.Margin;

  private static int _Difference(byte[] plane, int width, int x, int y, int size, int rows, byte[] reference, int stride, int rx, int ry, int limit) {
    var sum = 0;
    for (var row = 0; row < rows && sum <= limit; ++row) {
      var target = (y + row) * width + x;
      var source = (ry + row + MsudPrediction.Margin) * stride + rx + MsudPrediction.Margin;
      for (var column = 0; column < size; ++column)
        sum += Math.Abs(plane[target + column] - reference[source + column]);
    }
    return sum;
  }
}
