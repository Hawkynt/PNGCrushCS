using System;
using System.IO;
using static FileFormat.Codecs.MotionPixelsCoding;

namespace FileFormat.Codecs;

/// <summary>Video for Windows field prediction, separate from the DOS packet layout.</summary>
/// <remarks>Original parameterized reconstruction from the packet/field behavior specified in
/// MotionPixels/SPEC.md. The LGPL native codec's integer color conversion and Huffman reader
/// are shared; no NihAV implementation code is used.</remarks>
internal sealed class MotionPixelsVfw {
  private readonly int _width;
  private readonly int _height;
  private readonly bool _extended;
  private int _mode;
  private bool _smooth;
  private bool _configured;

  internal MotionPixelsVfw(int width, int height, ushort flags) {
    this._width = width;
    this._height = height;
    this._extended = (flags & 0x0280) != 0;
    this._mode = flags & 15;
    this._configured = !this._extended;
  }

  internal void Decode(ReadOnlySpan<byte> packet, ushort[] canvas) {
    var reader = new Reader(packet);
    var intra = reader.Read(1) != 0;
    var mode = this._mode;
    var smooth = this._smooth;
    if (intra && this._extended) {
      mode = reader.Read(3);
      if (mode > 4)
        throw new NotSupportedException($"Motion Pixels VfW color mode {mode} is not supported.");
      var lowResolution = reader.Read(1) != 0;
      smooth = reader.Read(1) != 0;
      var serial = reader.Read(1) != 0;
      if (lowResolution || serial)
        throw new NotSupportedException("Motion Pixels extended low-resolution and serial modes are not supported.");
      if (reader.Read(1) != 0)
        throw new NotSupportedException("Motion Pixels extended cropping is not supported.");
    } else if (!this._configured)
      throw new InvalidDataException("Motion Pixels extended inter picture has no preceding intra configuration.");

    var marked = new bool[canvas.Length];
    if (intra)
      Array.Clear(canvas);
    else
      this._ReadRectangles(ref reader, marked, canvas, false);
    this._ReadRectangles(ref reader, marked, canvas, true);

    var count = reader.Read(4);
    if (count != 0) {
      if (!marked[0]) {
        canvas[0] = (ushort)reader.Read(15);
        marked[0] = true;
      }
      var fields = _ReadFields(ref reader, count, canvas.Length);
      if (fields.Total != 0)
        this._Predict(canvas, marked, mode, smooth, fields);
    }

    // Only publish configuration after the complete packet has been checked.
    this._mode = mode;
    this._smooth = smooth;
    this._configured = true;
  }

  private void _ReadRectangles(ref Reader reader, bool[] marked, ushort[] canvas, bool fill) {
    var step = this._extended ? 8192 : canvas.Length;
    var countBits = this._extended ? 8 : 12;
    var offsetBits = this._extended ? 13 : OffsetBits(this._width, this._height, true);
    for (var start = 0; start < canvas.Length; start += step) {
      var large = reader.Read(countBits);
      var small = reader.Read(countBits);
      for (var index = 0; index < large + small; ++index) {
        var offset = start + reader.Read(offsetBits);
        var bits = index < large ? 8 : 4;
        var width = reader.Read(bits) + 1;
        var height = reader.Read(bits) + 1;
        var color = fill ? (ushort)reader.Read(15) : (ushort)0;
        if (width == 256)
          throw new InvalidDataException("Motion Pixels VfW rectangle width 256 cannot be represented in the change map.");
        if (offset >= canvas.Length)
          continue;
        width = Math.Min(width, this._width - offset % this._width);
        height = Math.Min(height, this._height - offset / this._width);
        for (var row = 0; row < height; ++row, offset += this._width) {
          marked.AsSpan(offset, width).Fill(true);
          if (fill)
            canvas.AsSpan(offset, width).Fill(color);
        }
      }
    }
  }

  private static FieldSymbols _ReadFields(ref Reader reader, int count, int area) {
    var symbols = new int[count];
    var lengths = new int[count];
    var codes = new int[count];
    var max = count == 1 ? 0 : reader.Read(4);
    for (var i = 0; i < count; ++i) {
      symbols[i] = reader.Read(4);
      if (symbols[i] > 14)
        throw new InvalidDataException("Motion Pixels VfW delta is outside -7..7.");
    }

    if (count > 1) {
      var leaves = 0;
      ReadLengths(ref reader, lengths, ref leaves, 0, max);
      if (leaves != count)
        throw new InvalidDataException("Motion Pixels VfW Huffman leaf count disagrees with its header.");
      var next = 0;
      for (var i = count - 1; i >= 0; --i) {
        codes[i] = next >> (max - lengths[i]);
        next += 1 << (max - lengths[i]);
      }
      if (next != 1 << max)
        throw new InvalidDataException("Incomplete Motion Pixels VfW Huffman tree.");
    }

    var bits = area > 320 * 240 ? 19 : 18;
    var first = reader.Read(bits);
    var second = reader.Read(bits);
    var values = new sbyte[first + second];
    if (count == 1)
      Array.Fill(values, (sbyte)(symbols[0] - 7));
    else
      for (var i = 0; i < values.Length; ++i)
        values[i] = (sbyte)(ReadSymbol(ref reader, symbols, lengths, codes, max) - 7);
    return new(values, first);
  }

  private void _Predict(ushort[] canvas, bool[] marked, int mode, bool smooth, FieldSymbols fields) {
    var rgb = mode == 0;
    var sampleWidth = mode switch { 0 => 1, 1 or 2 => 2, _ => 4 };
    var sampleHeight = mode switch { 0 or 1 => 1, 2 or 3 => 2, _ => 4 };
    var rowGroup = mode == 1 && smooth ? 2 : sampleHeight;
    if (this._height % rowGroup != 0)
      throw new NotSupportedException("Motion Pixels VfW prediction with partial vertical field groups is not supported.");

    var column = new Yuv[this._height];
    var predictor = new Predictor(rgb, smooth);
    for (var y = 0; y < this._height; ++y) {
      var offset = y * this._width;
      if (marked[offset])
        predictor.Seed(canvas[offset]);
      else {
        predictor.Advance(fields, 0, y % sampleHeight == sampleHeight - 1);
        canvas[offset] = predictor.Color;
      }
      column[y] = predictor.Value;
    }

    var chroma = new Yuv[(this._width + sampleWidth - 1) / sampleWidth];
    for (var visit = 0; visit < this._height; ++visit) {
      var row = visit / rowGroup * rowGroup + rowGroup - 1 - visit % rowGroup;
      var field = rowGroup == 1 ? 1 - (visit & 1) : visit & 1;
      var carrier = visit % sampleHeight == 0;
      var offset = row * this._width;
      predictor.Value = column[row];
      predictor.Reset();
      for (var x = marked[offset] ? 0 : 1; x < this._width;) {
        if (marked[offset + x]) {
          do {
            if (carrier && x % sampleWidth == 0)
              chroma[x / sampleWidth] = _Components(canvas[offset + x], rgb);
            ++x;
          } while (x < this._width && marked[offset + x]);
          predictor.Seed(canvas[offset + x - 1]);
          continue;
        }

        var boundary = x % sampleWidth == 0;
        predictor.Advance(fields, field, boundary && carrier);
        if (boundary && !rgb) {
          if (carrier)
            chroma[x / sampleWidth] = predictor.Value;
          else
            predictor.ReuseChroma(chroma[x / sampleWidth]);
        }
        canvas[offset + x] = predictor.Color;
        ++x;
      }
    }

    fields.ValidateConsumed();
  }

  private static Yuv _Components(ushort color, bool rgb)
    => rgb ? new((color >> 10) & 31, (color >> 5) & 31, color & 31) : Inverse[color];

  // Three predictor components and independent adaptation state. RGB mode uses the same
  // component arithmetic but no YUV transform or signed chroma range.
  private struct Predictor(bool rgb, bool smooth) {
    internal Yuv Value;
    private int _aScale;
    private int _bScale;
    private int _cScale;

    internal readonly ushort Color => (ushort)(rgb
      ? (this.Value.Y << 10) | (this.Value.V << 5) | this.Value.U
      : Pack(this.Value));

    internal void Reset() => this._aScale = this._bScale = this._cScale = 1;

    internal void Seed(ushort color) {
      this.Value = _Components(color, rgb);
      this.Reset();
    }

    internal void ReuseChroma(Yuv cached) {
      this.Value.V = cached.V;
      this.Value.U = cached.U;
    }

    internal void Advance(FieldSymbols fields, int field, bool allComponents) {
      this.Value.Y = Math.Clamp(this.Value.Y + this._Delta(fields, field, ref this._aScale), 0, 31);
      if (!allComponents)
        return;
      var minimum = rgb ? 0 : -31;
      this.Value.V = Math.Clamp(this.Value.V + this._Delta(fields, field, ref this._bScale), minimum, 31);
      this.Value.U = Math.Clamp(this.Value.U + this._Delta(fields, field, ref this._cScale), minimum, 31);
    }

    private int _Delta(FieldSymbols fields, int field, ref int scale) {
      var symbol = fields.Take(field);
      if (!smooth) {
        var delta = symbol * scale;
        scale = Math.Abs(symbol) == 7 ? 2 : 1;
        return delta;
      }

      var result = symbol;
      while (Math.Abs(symbol) == 7) {
        symbol = fields.Take(field);
        result += symbol * 2;
        if (Math.Abs(result) >= 64)
          throw new InvalidDataException("Motion Pixels smooth delta exceeds its range.");
      }
      return result;
    }
  }

  private sealed class FieldSymbols(sbyte[] values, int firstLength) {
    private int _first;
    private int _second = firstLength;

    internal int Total => values.Length;

    internal int Take(int field) {
      if (field == 0) {
        if (this._first >= firstLength)
          throw new InvalidDataException("Motion Pixels first field ran out of delta symbols.");
        return values[this._first++];
      }

      if (this._second >= values.Length)
        throw new InvalidDataException("Motion Pixels second field ran out of delta symbols.");
      return values[this._second++];
    }

    internal void ValidateConsumed() {
      if (this._first != firstLength || values.Length - this._second > 2)
        throw new InvalidDataException("Motion Pixels field delta count disagrees with the reconstructed picture.");
    }
  }
}
