using System;
using System.Buffers.Binary;
using System.IO;
using FileFormat.Codecs.MotionWavelets;
using FileFormat.Codecs.Mpeg;
using FileFormat.Core;
using Band = FileFormat.Codecs.MotionWavelets.MotionWaveletsLayout.Band;
using PlaneLayout = FileFormat.Codecs.MotionWavelets.MotionWaveletsLayout.PlaneLayout;

namespace FileFormat.Codecs;

/// <summary>Decodes Aware Motion Wavelets (MWV1) to the BGR24 pictures the vendor's VfW driver shows.</summary>
/// <remarks>
/// Implemented from the specification in MotionWavelets/SPEC.md, which describes the driver's 16-bit
/// fixed-point (MMX) reconstruction: dequantisation with per-level band gains, the saturating integer
/// lifting synthesis, the low-band offsets, the D7 luma rectangle, grayscale streams, both field modes
/// and the driver's fixed-point colour conversion. The pictures agree byte for byte with icmw_32.dll on
/// both public sample films.
/// <para/>
/// Two things are not reproduced exactly. DD chunks carry text the driver draws over the picture with
/// its own bitmap fonts; they are skipped, so the text is missing. Single-field streams with flag 0x10
/// have their missing lines filled by a per-byte average of the neighbouring field lines, which differs
/// from the driver by one in about a quarter of those bytes. Versions 1 and 2, asymmetric transform
/// depths and geometry the driver cannot draw are refused by name.
/// <para/>
/// An empty packet is a dropped frame and repeats the previous picture. A packet that ends before its
/// bands do is refused; the driver leaves its previous picture on screen in that case.
/// </remarks>
public sealed class MotionWaveletsVideoDecoder : IVideoCodecDecoder<MotionWaveletsVideoDecoder> {

  private const int _TAG_FRAME = 0xAA;
  private const int _TAG_SECOND_FIELD = 0xAB;
  private const int _TAG_BAND = 0xD1;
  private const int _TAG_RECTANGLE = 0xD7;

  private readonly MotionWaveletsLayout _layout;
  private byte[]? _previous;

  public static string CodecName => "Aware Motion Wavelets (MWV1)";

  public static bool Accepts(MediaStreamInfo stream) => MotionWaveletsLayout.Accepts(stream);

  public static MotionWaveletsVideoDecoder Create(MediaStreamInfo stream)
    => new(MotionWaveletsLayout.Create(stream));

  private MotionWaveletsVideoDecoder(MotionWaveletsLayout layout) => this._layout = layout;

  public bool TryDecode(CodedPacket packet, out RawImage frame) {
    var data = packet.Data.Span;
    var width = this._layout.Width;
    var height = this._layout.Height;

    byte[] pixels;
    if (data.IsEmpty) {
      // A dropped frame: the driver writes nothing, so the last picture stays.
      pixels = this._previous is null ? new byte[width * height * 3] : (byte[])this._previous.Clone();
    } else {
      pixels = this._previous is null ? new byte[width * height * 3] : (byte[])this._previous.Clone();
      this._DecodePacket(data, pixels);
    }

    this._previous = pixels;
    frame = new() {
      Width = width,
      Height = height,
      Format = PixelFormat.Bgr24,
      PixelData = (byte[])pixels.Clone(),
    };
    return true;
  }

  private void _DecodePacket(ReadOnlySpan<byte> data, byte[] pixels) {
    var layout = this._layout;
    var rowBytes = layout.Width * 3;
    var position = 0;
    var limit = data.Length;
    var first = this._DecodePicture(data, ref position, ref limit, _TAG_FRAME);

    switch (layout.FieldMode) {
      case MotionWaveletsFieldMode.Progressive:
        _ToBgr(first, layout, pixels, 0, 1);
        break;
      case MotionWaveletsFieldMode.TwoFields: {
        var second = this._DecodePicture(data, ref position, ref limit, _TAG_SECOND_FIELD);
        _ToBgr(first, layout, pixels, 0, 2);
        _ToBgr(second, layout, pixels, 1, 2);
        break;
      }
      default: {
        _ToBgr(first, layout, pixels, 1, 2);
        if (!layout.Interpolates)
          break;
        // Approximation of the driver's interpolating output stage (SPEC.md, "Fields"): the top line
        // repeats the first field line and the lines between average their neighbours per byte.
        pixels.AsSpan(rowBytes, rowBytes).CopyTo(pixels.AsSpan(0, rowBytes));
        for (var row = 2; row + 1 < layout.Height; row += 2) {
          var above = (row - 1) * rowBytes;
          var below = (row + 1) * rowBytes;
          var target = row * rowBytes;
          for (var i = 0; i < rowBytes; ++i)
            pixels[target + i] = (byte)((pixels[above + i] >> 1) + (pixels[below + i] >> 1));
        }
        break;
      }
    }
  }

  // ============================================================================================
  // Chunks and bands
  // ============================================================================================

  /// <summary>Reads one header, its auxiliary chunks and all of its bands, and returns the reconstructed planes.</summary>
  private short[][] _DecodePicture(ReadOnlySpan<byte> data, ref int position, ref int limit, int headerTag) {
    var layout = this._layout;
    if (_TagAt(data, position, limit) != headerTag)
      throw new InvalidDataException($"An MWV1 picture does not start with its 0x{headerTag:X2} header.");
    position += 5;

    // Header: length (counting itself), one low-band offset per plane, a field byte from version 2 on,
    // and from version 5 on the packet length in the first header only.
    var planeCount = layout.Planes.Length;
    var fields = 4 + 2 * planeCount + 1;
    var hasLength = headerTag == _TAG_FRAME && layout.Version >= 5;
    if (hasLength)
      fields += 4;
    if (position + fields > limit)
      throw new InvalidDataException("The MWV1 picture header is truncated.");
    var headerLength = BinaryPrimitives.ReadUInt32BigEndian(data[position..]);
    if (headerLength < fields || headerLength > (uint)(limit - position))
      throw new InvalidDataException($"The MWV1 picture header states a length of {headerLength} bytes.");
    Span<int> offsets = stackalloc int[3];
    for (var plane = 0; plane < planeCount; ++plane)
      offsets[plane] = BinaryPrimitives.ReadUInt16BigEndian(data[(position + 4 + 2 * plane)..]);
    if (hasLength) {
      var stated = BinaryPrimitives.ReadUInt32BigEndian(data[(position + fields - 4)..]);
      if (stated < limit)
        limit = (int)stated;
    }
    position += (int)headerLength;

    (int X, int Y, int Width, int Height, int Shift)? rectangle = null;
    while (true) {
      var tag = _TagAt(data, position, limit);
      if (tag == _TAG_BAND)
        break;
      if (position + 9 > limit)
        throw new InvalidDataException($"The MWV1 chunk 0x{tag:X2} is truncated.");
      var length = BinaryPrimitives.ReadUInt32BigEndian(data[(position + 5)..]);
      if (length < 4 || length > (uint)(limit - position - 5))
        throw new InvalidDataException($"The MWV1 chunk 0x{tag:X2} states a length of {length} bytes.");
      if (tag == _TAG_RECTANGLE) {
        if (length < 13)
          throw new InvalidDataException("The MWV1 D7 rectangle chunk is shorter than its fields.");
        var fieldsAt = data[(position + 9)..];
        rectangle = (BinaryPrimitives.ReadUInt16BigEndian(fieldsAt), BinaryPrimitives.ReadUInt16BigEndian(fieldsAt[2..]),
          BinaryPrimitives.ReadUInt16BigEndian(fieldsAt[4..]), BinaryPrimitives.ReadUInt16BigEndian(fieldsAt[6..]), fieldsAt[8]);
      }
      // DD text overlays and any other chunk are skipped by their length.
      position += 5 + (int)length;
    }

    var planes = new short[planeCount][];
    for (var plane = 0; plane < planeCount; ++plane)
      planes[plane] = new short[layout.Planes[plane].Width * layout.Planes[plane].Height];

    foreach (var band in layout.Bands) {
      if (_TagAt(data, position, limit) != _TAG_BAND)
        throw new InvalidDataException("An MWV1 picture ends before all of its bands.");
      position += 5;
      if (position >= limit)
        throw new InvalidDataException("An MWV1 band header is truncated.");
      var mode = data[position++];
      if (mode == 0)
        continue;
      if (mode is not (1 or 2 or 5 or 9 or 10))
        throw new InvalidDataException($"MWV1 band mode {mode} is not defined.");
      if (position + 4 > limit)
        throw new InvalidDataException("An MWV1 band quantiser is truncated.");
      var quantiser = BinaryPrimitives.ReadUInt32BigEndian(data[position..]);
      position += 4;
      var reader = new MpegBitReader(data[position..limit]);
      _DecodeBand(ref reader, planes[band.Plane], layout.Planes[band.Plane].Width, band, mode, quantiser);
      position += (reader.BitPosition + 7) >> 3;
    }

    for (var plane = 0; plane < planeCount; ++plane)
      _Reconstruct(planes[plane], layout.Planes[plane], offsets[plane]);
    if (rectangle is { } r)
      _ApplyRectangle(planes[0], layout, r.X, r.Y, r.Width, r.Height, r.Shift);
    return planes;
  }

  private static int _TagAt(ReadOnlySpan<byte> data, int position, int limit) {
    if (position + 5 > limit || BinaryPrimitives.ReadUInt32BigEndian(data[position..]) != uint.MaxValue)
      throw new InvalidDataException("An MWV1 chunk marker is missing or truncated.");
    return data[position + 4];
  }

  // ============================================================================================
  // Dequantisation
  // ============================================================================================

  /// <summary>The reconstruction step of a band: the quantiser times 2^-15, then times its gain, both in single precision.</summary>
  internal static float Step(uint quantiser, Band band) {
    var step = (float)(quantiser / 32768.0);
    return band.IsLowBand ? step : step * (float)(1 << band.Detail);
  }

  private static void _DecodeBand(ref MpegBitReader bits, short[] plane, int stride, Band band, int mode, uint quantiser) {
    var step = Step(quantiser, band);
    // Integer form of the step: a 15-bit mantissa and the shift that scales it back.
    var pattern = BitConverter.SingleToUInt32Bits(step);
    var multiplier = 0x4000 | (int)((pattern >> 9) & 0x3FFF);
    var shift = 141 - (int)((pattern >> 23) & 0xFF);
    // A zero quantiser, or one so large that no shift is left, has no defined fixed-point step.
    if (shift is < 1 or > 30)
      throw new InvalidDataException($"MWV1 band quantiser {quantiser} is outside the range of the fixed-point dequantiser.");
    var half = 1L << (shift - 1);
    var bias = mode is 9 or 10 ? (multiplier + 1) >> 1 : 0;
    var alternate = mode is 2 or 10;

    var total = band.Width * band.Height;
    var position = 0;
    var accumulator = 0;
    short last = 0;
    while (position < total) {
      var symbol = MotionWaveletsCodebooks.Read(ref bits, alternate);
      var (value, run, escaped) = alternate ? _AlternateSymbol(ref bits, symbol) : _OrdinarySymbol(ref bits, symbol);
      if (run > 0) {
        if (run > total - position)
          throw new InvalidDataException("An MWV1 run extends beyond its band.");
        var fill = mode == 5 ? last : (short)0;
        for (var end = position + run; position < end; ++position)
          _Store(plane, stride, band, position, fill);
        continue;
      }

      short coefficient;
      if (mode == 5) {
        accumulator += (short)value;
        var scaled = accumulator * (double)step;
        coefficient = unchecked((short)(long)Math.Truncate(scaled < 0 ? scaled - 0.5 : scaled + 0.5));
        last = coefficient;
      } else if (value == 0)
        coefficient = 0;
      else if (escaped)
        coefficient = unchecked((short)(((short)value * (long)multiplier + half + (value >= 0 ? bias : -bias)) >> shift));
      else {
        var magnitude = Math.Abs(value);
        var result = alternate
          ? (long)Math.Truncate((magnitude + (mode == 10 ? 0.5 : 0.0)) * step + 0.5)
          : (magnitude * (long)multiplier + half + bias) >> shift;
        coefficient = unchecked((short)(value > 0 ? result : -result));
      }
      _Store(plane, stride, band, position++, coefficient);
    }
  }

  /// <summary>Stores a coefficient along the band's scan: even rows left to right, odd rows right to left.</summary>
  private static void _Store(short[] plane, int stride, Band band, int position, short value) {
    var row = position / band.Width;
    var column = position % band.Width;
    if ((row & 1) != 0)
      column = band.Width - 1 - column;
    plane[(band.Y + row) * stride + band.X + column] = value;
  }

  private static (int Value, int Run, bool Escaped) _OrdinarySymbol(ref MpegBitReader bits, int symbol) => symbol switch {
    0 => (_Escape(ref bits, 8, 124), 0, true),
    1 => (_Escape(ref bits, 12, 252), 0, true),
    128 => (_Escape(ref bits, 16, 2300), 0, true),
    2 => (0, bits.ReadBits(4) + 5, false),
    3 => (0, bits.ReadBits(8) + 21, false),
    4 => (0, bits.ReadBits(12) + 277, false),
    >= 252 => (0, symbol - 251, false),
    _ => (symbol - 128, 0, false),
  };

  private static (int Value, int Run, bool Escaped) _AlternateSymbol(ref MpegBitReader bits, int symbol) {
    if (symbol <= 64)
      return (symbol - 32, 0, false);
    if (symbol <= 123)
      return (0, symbol - 64, false);
    if (symbol is >= 239 and <= 250) {
      var index = symbol - 239;
      return (0, MotionWaveletsCodebooks.AlternateRunStarts[index] + bits.ReadBits(MotionWaveletsCodebooks.AlternateRunWidths[index]), false);
    }

    return symbol switch {
      254 => (_Escape(ref bits, 14, 545), 0, true),
      255 => (_Escape(ref bits, 10, 33), 0, true),
      _ => throw new InvalidDataException($"MWV1 alternate codebook symbol {symbol} is unassigned."),
    };
  }

  private static int _Escape(ref MpegBitReader bits, int width, int positiveBase) {
    var signed = bits.ReadBits(width) - (1 << (width - 1));
    return signed < 0 ? signed - positiveBase + 1 : signed + positiveBase;
  }

  // ============================================================================================
  // Synthesis
  // ============================================================================================

  private static short _Saturate(int value) => (short)Math.Clamp(value, short.MinValue, short.MaxValue);

  /// <summary>Adds the low-band offset, then synthesises every level, coarsest first.</summary>
  private static void _Reconstruct(short[] samples, PlaneLayout plane, int offset) {
    var levels = plane.Levels;
    var low = plane.Sizes[levels];
    var added = unchecked((short)((offset - 128) << levels));
    for (var y = 0; y < low.Height; ++y)
      for (var x = 0; x < low.Width; ++x) {
        ref var sample = ref samples[y * plane.Width + x];
        sample = _Saturate(sample + added);
      }

    var stride = plane.Width;
    var line = new short[Math.Max(plane.Width, plane.Height)];
    var result = new short[line.Length];
    for (var level = levels - 1; level >= 0; --level) {
      var size = plane.Sizes[level];
      var half = plane.Sizes[level + 1];
      for (var y = 0; y < size.Height; ++y) {
        var row = samples.AsSpan(y * stride, size.Width);
        _Synthesize(row, half.Width, result, 4, 3, false);
        result.AsSpan(0, size.Width).CopyTo(row);
      }

      // The last vertical step also takes the transform's scale out and puts mid-grey back.
      int rounding, shift;
      if (level > 0)
        (rounding, shift) = (4, 3);
      else
        (rounding, shift) = (unchecked((short)((1 << (levels + 2)) + (128 << (levels + 3)))), levels + 3);
      for (var x = 0; x < size.Width; ++x) {
        for (var y = 0; y < size.Height; ++y)
          line[y] = samples[y * stride + x];
        _Synthesize(line.AsSpan(0, size.Height), half.Height, result, rounding, shift, true);
        for (var y = 0; y < size.Height; ++y)
          samples[y * stride + x] = result[y];
      }
    }
  }

  /// <summary>One lifting step: a low half and a high half become one sequence (SPEC.md, "Synthesis").</summary>
  private static void _Synthesize(ReadOnlySpan<short> input, int lowCount, Span<short> output, int rounding, int shift, bool vertical) {
    var length = input.Length;
    var highCount = length - lowCount;
    // Odd rows of 3, 5 or 7 modulo 8 take the last neighbour from one sample further in.
    var lastNext = !vertical && (length & 1) != 0 && length % 8 != 1 && lowCount >= 2 ? lowCount - 2 : lowCount - 1;
    for (var k = 0; k < lowCount; ++k) {
      var previous = input[Math.Max(k - 1, 0)];
      var next = input[k < lowCount - 1 ? k + 1 : lastNext];
      var high = k < highCount ? input[lowCount + k] : 0;
      var correction = _Saturate(previous - next);
      var term = _Saturate(unchecked((short)(high * 8)) + correction);
      var low = unchecked((short)(input[k] * 8));
      output[2 * k] = (short)(_Saturate(_Saturate(low + term) + rounding) >> shift);
      if (2 * k + 1 < length)
        output[2 * k + 1] = (short)(_Saturate(_Saturate(low - term) + rounding) >> shift);
    }
    if (vertical && (length & 1) != 0)
      output[length - 1] = (short)(_Saturate(unchecked((short)(input[lowCount - 1] * 8)) + rounding) >> shift);
  }

  // ============================================================================================
  // Picture
  // ============================================================================================

  /// <summary>The D7 rectangle: outside it, luma is shifted left by n-1 in pairs of rows and groups of four columns.</summary>
  private static void _ApplyRectangle(short[] luma, MotionWaveletsLayout layout, int x, int y, int width, int height, int count) {
    if (count <= 1)
      return;
    if ((layout.Flags & MotionWaveletsLayout.FlagInterlaced) != 0) {
      y >>= 1;
      height >>= 1;
    }
    var rows = layout.CodedHeight;
    var columns = layout.Width;
    if (x + width > columns || y + height > rows)
      throw new NotSupportedException("An MWV1 D7 rectangle reaching outside the picture is not implemented; its effect is unverified.");

    var top = rows - height - y;
    var left = x & ~3;
    var span = width & ~3;
    _Shift(luma, columns, 0, top, 0, columns, count);
    _Shift(luma, columns, top, height, 0, left, count);
    _Shift(luma, columns, top, height, left + span, columns - span - left, count);
    _Shift(luma, columns, top + height, rows - height - top, 0, columns, count);
  }

  private static void _Shift(short[] luma, int stride, int row, int rows, int column, int columns, int count) {
    if (rows <= 0 || columns <= 0)
      return;
    rows &= ~1;
    columns &= ~3;
    for (var r = row; r < row + rows; ++r)
      for (var c = column; c < column + columns; ++c) {
        ref var sample = ref luma[r * stride + c];
        sample = count - 1 >= 16 ? (short)0 : unchecked((short)(sample << (count - 1)));
      }
  }

  /// <summary>The driver's fixed-point BT.601 conversion, writing picture line k to output line first + k * step.</summary>
  private static void _ToBgr(short[][] planes, MotionWaveletsLayout layout, byte[] pixels, int first, int step) {
    var width = layout.Width;
    var luma = planes[0];
    var chromaWidth = width / 2;
    for (var y = 0; y < layout.CodedHeight; ++y) {
      var target = first + y * step;
      if (target >= layout.Height)
        break;
      var output = target * width * 3;
      for (var x = 0; x < width; ++x) {
        int cb, cr;
        if (planes.Length == 1)
          cb = cr = 0;
        else {
          var c = (y >> 1) * chromaWidth + (x >> 1);
          cb = unchecked((short)(planes[1][c] - 128));
          cr = unchecked((short)(planes[2][c] - 128));
        }
        var scaled = unchecked((short)(_Saturate(luma[y * width + x] - 16) * 74));
        var green = _Saturate(25 * cb + 52 * cr);
        pixels[output++] = _Clip(unchecked((short)(scaled + unchecked((short)(129 * cb)))));
        pixels[output++] = _Clip(unchecked((short)(scaled - green)));
        pixels[output++] = _Clip(unchecked((short)(scaled + unchecked((short)(102 * cr)))));
      }
    }
  }

  private static byte _Clip(short value) => (byte)Math.Clamp(value >> 6, 0, 255);
}
