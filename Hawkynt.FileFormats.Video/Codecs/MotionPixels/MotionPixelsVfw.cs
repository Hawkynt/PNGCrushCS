using System;
using System.IO;
using System.Buffers.Binary;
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
  private readonly bool _staticLowResolution;
  private readonly bool _staticCrop;
  private readonly bool _goldenEnabled;
  private Configuration _configuration;
  private ushort[]? _golden;

  private record struct Configuration(int Mode, bool Smooth, bool LowResolution, int Top, int Bottom, bool Configured);
  private enum RectangleKind { Retained, Golden, Fill, LowResolution }

  internal MotionPixelsVfw(int width, int height, ushort flags) {
    this._width = width;
    this._height = height;
    this._extended = (flags & 0x0280) != 0;
    this._staticLowResolution = (flags & 0x0800) != 0;
    this._staticCrop = (flags & 0x0400) != 0;
    this._goldenEnabled = (flags & 0x1100) != 0;
    this._configuration = new(flags & 15, false, this._staticLowResolution, 0, 0, !this._extended);
  }

  internal void Decode(ReadOnlySpan<byte> packet, ushort[] canvas) {
    var reader = new Reader(packet);
    var configuration = this._configuration;
    var intra = this._DecodePicture(ref reader, canvas, ref configuration);

    // A compound golden packet stores its base picture after the change picture, on a
    // word boundary. Some streams omit the footer offset; scan aligned intra markers instead.
    var golden = this._golden;
    if (this._goldenEnabled && intra) {
      var minimum = (int)((reader.Position + 31) / 32 * 4);
      var baseOffset = _FindGoldenOffset(packet, minimum);
      if (baseOffset >= 0) {
        var baseReader = new Reader(packet[baseOffset..]);
        if (!this._DecodePicture(ref baseReader, canvas, ref configuration))
          throw new InvalidDataException("Motion Pixels golden base must be an intra picture.");
        golden = (ushort[])canvas.Clone();
      } else if (golden == null)
        throw new InvalidDataException("Motion Pixels initial golden base picture is missing.");
    }

    // Only publish persistent state after every part of the packet has been checked.
    this._configuration = configuration;
    this._golden = golden;
  }

  private static int _FindGoldenOffset(ReadOnlySpan<byte> packet, int minimum) {
    if (packet.Length - minimum < 4)
      return -1;
    var footer = BinaryPrimitives.ReadUInt32LittleEndian(packet[^4..]);
    if (footer >= (uint)minimum && footer <= (uint)(packet.Length - 8) && (footer & 3) == 0
        && (packet[(int)footer + 3] & 0x80) != 0)
      return (int)footer;
    if (packet.Length - minimum <= 16)
      return -1;
    for (var offset = minimum; offset <= packet.Length - 8; offset += 4)
      if ((packet[offset + 3] & 0x80) != 0)
        return offset;
    return -1;
  }

  private bool _DecodePicture(ref Reader reader, ushort[] canvas, ref Configuration configuration) {
    var intra = reader.Read(1) != 0;
    if (intra) {
      var crop = this._staticCrop;
      if (this._extended) {
        configuration.Mode = reader.Read(3);
        if (configuration.Mode > 4)
          throw new NotSupportedException($"Motion Pixels VfW color mode {configuration.Mode} is not supported.");
        configuration.LowResolution = reader.Read(1) != 0;
        configuration.Smooth = reader.Read(1) != 0;
        if (reader.Read(1) != 0)
          reader.Read(20); // encoder serial is metadata, not a reconstruction parameter
        crop = reader.Read(1) != 0;
      }

      configuration.Top = crop ? reader.Read(8) : 0;
      configuration.Bottom = crop ? reader.Read(8) : 0;
      if (configuration.Top + configuration.Bottom >= this._height)
        throw new InvalidDataException("Motion Pixels crop leaves no active rows.");
      if (configuration.LowResolution && (configuration.Mode == 0 || !configuration.Smooth && configuration.Mode != 4))
        throw new NotSupportedException("Motion Pixels low-resolution RGB or classic non-4x4 coding is not supported.");
      configuration.Configured = true;
    } else if (!configuration.Configured)
      throw new InvalidDataException("Motion Pixels extended inter picture has no preceding intra configuration.");

    var marked = new bool[canvas.Length];
    var lowResolution = configuration.LowResolution ? new bool[canvas.Length] : Array.Empty<bool>();
    var first = configuration.Top * this._width;
    var end = (this._height - configuration.Bottom) * this._width;
    marked.AsSpan(0, first).Fill(true);
    marked.AsSpan(end).Fill(true);
    if (!intra)
      this._ReadRectangles(ref reader, marked, lowResolution, canvas, first, end, RectangleKind.Retained);
    if (this._goldenEnabled)
      this._ReadRectangles(ref reader, marked, lowResolution, canvas, first, end, RectangleKind.Golden);
    this._ReadRectangles(ref reader, marked, lowResolution, canvas, first, end, RectangleKind.Fill);
    if (configuration.LowResolution)
      this._ReadRectangles(ref reader, marked, lowResolution, canvas, first, end, RectangleKind.LowResolution);

    var count = reader.Read(4);
    if (count != 0) {
      if (!marked[first]) {
        canvas[first] = (ushort)reader.Read(15);
        marked[first] = true;
      }
      var fields = _ReadFields(ref reader, count, end - first);
      if (fields.Total != 0)
        this._Predict(canvas, marked, lowResolution, configuration, fields);
    }
    return intra;
  }

  private void _ReadRectangles(ref Reader reader, bool[] marked, bool[] lowResolution, ushort[] canvas,
    int first, int end, RectangleKind kind) {
    var step = this._extended ? 8192 : end;
    var countBits = this._extended ? 8 : 12;
    var offsetBits = this._extended ? 13 : OffsetBits(this._width, (end - first) / this._width, true);
    for (var start = this._extended ? first : 0; start < end; start += step) {
      var large = reader.Read(countBits);
      var small = reader.Read(countBits);
      for (var index = 0; index < large + small; ++index) {
        var offset = start + reader.Read(offsetBits);
        var bits = index < large ? 8 : 4;
        var width = reader.Read(bits) + 1;
        var height = reader.Read(bits) + 1;
        var color = kind == RectangleKind.Fill ? (ushort)reader.Read(15) : (ushort)0;
        if (width == 256)
          throw new InvalidDataException("Motion Pixels VfW rectangle width 256 cannot be represented in the change map.");
        if (offset < first || offset >= end)
          continue;
        width = Math.Min(width, this._width - offset % this._width);
        height = Math.Min(height, (end - offset + this._width - 1) / this._width);
        for (var row = 0; row < height; ++row, offset += this._width) {
          marked.AsSpan(offset, width).Fill(true);
          switch (kind) {
            case RectangleKind.Fill:
              canvas.AsSpan(offset, width).Fill(color);
              break;
            case RectangleKind.Golden:
              if (this._golden == null)
                canvas.AsSpan(offset, width).Clear();
              else
                this._golden.AsSpan(offset, width).CopyTo(canvas.AsSpan(offset, width));
              break;
            case RectangleKind.LowResolution:
              lowResolution.AsSpan(offset, width).Fill(true);
              break;
          }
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

  private void _Predict(ushort[] canvas, bool[] marked, bool[] lowResolution, Configuration configuration, FieldSymbols fields) {
    var mode = configuration.Mode;
    var smooth = configuration.Smooth;
    var rgb = mode == 0;
    var sampleWidth = mode switch { 0 => 1, 1 or 2 => 2, _ => 4 };
    var sampleHeight = mode switch { 0 or 1 => 1, 2 or 3 => 2, _ => 4 };
    var rowGroup = mode == 1 && smooth ? 2 : sampleHeight;
    var activeRows = this._height - configuration.Top - configuration.Bottom;
    if (activeRows % rowGroup != 0 || configuration.Top % rowGroup != 0 && !(mode == 2 && smooth))
      throw new NotSupportedException("Motion Pixels VfW prediction with partial vertical field groups is not supported.");

    var column = new Yuv[activeRows];
    var predictor = new Predictor(rgb, smooth);
    for (var y = 0; y < activeRows; ++y) {
      var offset = (y + configuration.Top) * this._width;
      if (marked[offset])
        predictor.Seed(canvas[offset]);
      else {
        predictor.Advance(fields, 0, y % sampleHeight == sampleHeight - 1);
        canvas[offset] = predictor.Color;
      }
      column[y] = predictor.Value;
    }

    var chroma = new Yuv[(this._width + sampleWidth - 1) / sampleWidth];
    for (var visit = 0; visit < activeRows; ++visit) {
      var row = visit / rowGroup * rowGroup + rowGroup - 1 - visit % rowGroup;
      var field = rowGroup == 1 ? 1 - (visit & 1) : visit & 1;
      var carrier = visit % sampleHeight == 0;
      var offset = (row + configuration.Top) * this._width;
      predictor.Value = column[row];
      predictor.Reset();
      for (var x = marked[offset] ? 0 : 1; x < this._width;) {
        if (lowResolution.Length != 0 && lowResolution[offset + x]) {
          x = this._InterpolateSpan(canvas, marked, lowResolution, offset, x, visit,
            mode, smooth, sampleWidth, carrier, field, fields, chroma, ref predictor);
          continue;
        }

        if (marked[offset + x]) {
          do {
            if (carrier && x % sampleWidth == 0)
              chroma[x / sampleWidth] = _Components(canvas[offset + x], rgb);
            ++x;
          } while (x < this._width && marked[offset + x]
            && (lowResolution.Length == 0 || !lowResolution[offset + x]));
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

  // Low-resolution spans consume one luminance delta for an interpolated/full pair.
  // The pending delta belongs to the pair, not to the pixel; chroma is sampled only
  // at full positions and reused at the block boundaries on the other field.
  private int _InterpolateSpan(ushort[] canvas, bool[] marked, bool[] lowResolution, int offset,
    int x, int visit, int mode, bool smooth, int sampleWidth, bool carrier, int field,
    FieldSymbols fields, Yuv[] chroma, ref Predictor predictor) {
    var start = x;
    var end = x + 1;
    while (end < this._width && lowResolution[offset + end])
      ++end;
    var parity = mode == 1 ? 0 : visit & 1;
    var interpolateTail = false;
    if (end < this._width && (end & 1) == parity) {
      if (marked[offset + end])
        interpolateTail = true;
      else
        ++end;
    }

    var fullEnd = interpolateTail ? end - 1 : end;
    int? pending = null;
    for (; x < fullEnd; ++x) {
      if ((x & 1) != parity) {
        var delta = predictor.LumaDelta(fields, field, false);
        pending = delta;
        var value = predictor.Value;
        if (parity == 1 && x % sampleWidth == 0) {
          value.V = chroma[x / sampleWidth].V;
          value.U = chroma[x / sampleWidth].U;
        }
        value.Y = Math.Clamp(value.Y + (delta >> 1), 0, 31);
        canvas[offset + x] = (ushort)Pack(value);
        continue;
      }

      var firstFull = x == start;
      var firstOddTwo = smooth && mode == 2 && parity == 1 && firstFull && fullEnd - start > 1;
      var useSmooth = firstFull && !(smooth && mode == 2 && parity == 1 && !firstOddTwo);
      var luma = pending ?? predictor.LumaDelta(fields, field, useSmooth);
      pending = null;
      predictor.Value.Y = Math.Clamp(predictor.Value.Y + luma, 0, 31);
      if (x % sampleWidth == parity) {
        if (carrier) {
          predictor.AdvanceChroma(fields, field);
          chroma[x / sampleWidth] = predictor.Value;
        } else if (!firstOddTwo)
          predictor.ReuseChroma(chroma[x / sampleWidth]);
      }
      canvas[offset + x] = predictor.Color;
    }

    if (interpolateTail) {
      var value = predictor.Value;
      var target = Inverse[canvas[offset + end]];
      value.Y = Math.Clamp(value.Y + ((target.Y - value.Y) >> 1), 0, 31);
      canvas[offset + x] = (ushort)Pack(value);
      ++x;
    }
    return x;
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
      this.Value.Y = Math.Clamp(this.Value.Y + this.LumaDelta(fields, field, true), 0, 31);
      if (allComponents)
        this.AdvanceChroma(fields, field);
    }

    internal int LumaDelta(FieldSymbols fields, int field, bool allowSmooth)
      => smooth && !allowSmooth ? fields.Take(field) : this._Delta(fields, field, ref this._aScale);

    internal void AdvanceChroma(FieldSymbols fields, int field) {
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

  private sealed class FieldSymbols {
    private readonly sbyte[] _values;
    private readonly int _firstLength;
    private int _first;
    private int _second;

    internal FieldSymbols(sbyte[] values, int firstLength) {
      this._values = values;
      this._firstLength = firstLength;
      this._second = firstLength;
    }

    internal int Total => this._values.Length;

    internal int Take(int field) {
      if (field == 0) {
        if (this._first >= this._firstLength)
          throw new InvalidDataException("Motion Pixels first field ran out of delta symbols.");
        return this._values[this._first++];
      }

      if (this._second >= this._values.Length)
        throw new InvalidDataException("Motion Pixels second field ran out of delta symbols.");
      return this._values[this._second++];
    }

    internal void ValidateConsumed() {
      if (this._first != this._firstLength || this._values.Length - this._second > 2)
        throw new InvalidDataException("Motion Pixels field delta count disagrees with the reconstructed picture.");
    }
  }
}
