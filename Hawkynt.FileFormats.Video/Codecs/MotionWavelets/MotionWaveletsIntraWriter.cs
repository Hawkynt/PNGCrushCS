using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using FileFormat.Codecs.Mpeg;
using Band = FileFormat.Codecs.MotionWavelets.MotionWaveletsLayout.Band;
using PlaneLayout = FileFormat.Codecs.MotionWavelets.MotionWaveletsLayout.PlaneLayout;

namespace FileFormat.Codecs.MotionWavelets;

/// <summary>Writes one progressive MWV1 picture the way the vendor's encoder lays it out.</summary>
/// <remarks>
/// An AA header for version 6 (mid-grey low-band offsets, a zero field byte and the packet length),
/// then every band: low bands differentially (mode 5), detail bands as biased absolute values with
/// whichever of the two codebooks is shorter (modes 9 and 10), or as absent (mode 0) when nothing in
/// them survives quantisation. The analysis is the exact inverse of the decoder's lifting steps, done
/// in double precision; every band is quantised with the same effective step.
/// </remarks>
internal static class MotionWaveletsIntraWriter {

  private const int _ORDINARY_LIMIT = 2300 + 32767;
  private const int _ALTERNATE_LIMIT = 545 + 8191;

  /// <summary>Codes a picture given as 8-bit planes: luma, then (for colour streams) the two 4:2:0 chroma planes.</summary>
  internal static byte[] Encode(MotionWaveletsLayout layout, ReadOnlySpan<byte> luma, ReadOnlySpan<byte> cb, ReadOnlySpan<byte> cr, double step) {
    var coefficients = new double[layout.Planes.Length][];
    for (var plane = 0; plane < coefficients.Length; ++plane)
      coefficients[plane] = _Analyze(plane switch { 0 => luma, 1 => cb, _ => cr }, layout.Planes[plane]);

    var packet = new List<byte>(1024);
    packet.AddRange([255, 255, 255, 255, 0xAA]);
    var headerLength = 4 + 2 * layout.Planes.Length + 1 + 4;
    _PutU32(packet, (uint)headerLength);
    for (var plane = 0; plane < layout.Planes.Length; ++plane) {
      packet.Add(0);
      packet.Add(128);
    }
    packet.Add(0);
    var lengthAt = packet.Count;
    _PutU32(packet, 0);

    foreach (var band in layout.Bands)
      _WriteBand(packet, coefficients[band.Plane], layout.Planes[band.Plane], band, step);

    var bytes = packet.ToArray();
    BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(lengthAt), (uint)bytes.Length);
    return bytes;
  }

  // ============================================================================================
  // Analysis
  // ============================================================================================

  /// <summary>Centres the samples, scales them by 2^levels and splits each level, rows of columns first.</summary>
  private static double[] _Analyze(ReadOnlySpan<byte> samples, PlaneLayout plane) {
    var stride = plane.Width;
    var values = new double[stride * plane.Height];
    var centre = plane.Levels == 0 ? 0 : 128;
    var scale = (double)(1 << plane.Levels);
    for (var i = 0; i < values.Length; ++i)
      values[i] = (samples[i] - centre) * scale;

    var line = new double[Math.Max(plane.Width, plane.Height)];
    var split = new double[line.Length];
    for (var level = 0; level < plane.Levels; ++level) {
      var size = plane.Sizes[level];
      for (var x = 0; x < size.Width; ++x) {
        for (var y = 0; y < size.Height; ++y)
          line[y] = values[y * stride + x];
        _Split(line.AsSpan(0, size.Height), split, true);
        for (var y = 0; y < size.Height; ++y)
          values[y * stride + x] = split[y];
      }
      for (var y = 0; y < size.Height; ++y) {
        var row = values.AsSpan(y * stride, size.Width);
        _Split(row, split, false);
        split.AsSpan(0, size.Width).CopyTo(row);
      }
    }
    return values;
  }

  /// <summary>The inverse of one synthesis step: low half first, then high half.</summary>
  private static void _Split(ReadOnlySpan<double> input, Span<double> output, bool vertical) {
    var length = input.Length;
    var lowCount = (length + 1) / 2;
    var highCount = length / 2;
    for (var k = 0; k < highCount; ++k)
      output[k] = (input[2 * k] + input[2 * k + 1]) / 2;

    // The synthesis' last-neighbour rule for odd lengths decides how the unpaired sample is kept.
    var reachesFurther = !vertical && (length & 1) != 0 && length % 8 != 1 && lowCount >= 2;
    if ((length & 1) != 0)
      output[lowCount - 1] = !vertical && !reachesFurther && lowCount >= 2
        ? (8 * input[length - 1] - output[lowCount - 2]) / 7
        : input[length - 1];

    var lastNext = reachesFurther ? lowCount - 2 : lowCount - 1;
    for (var k = 0; k < highCount; ++k) {
      var previous = output[Math.Max(k - 1, 0)];
      var next = output[k < lowCount - 1 ? k + 1 : lastNext];
      output[lowCount + k] = (input[2 * k] - input[2 * k + 1]) / 2 - (previous - next) / 8;
    }
  }

  // ============================================================================================
  // Bands
  // ============================================================================================

  private static void _WriteBand(List<byte> packet, double[] values, PlaneLayout plane, Band band, double step) {
    packet.AddRange([255, 255, 255, 255, 0xD1]);
    var gain = band.IsLowBand ? 1 : 1 << band.Detail;
    var quantiser = (uint)Math.Clamp(Math.Round(step * (1 << plane.Levels) * 32768 / gain), 1, int.MaxValue);
    var reconstruction = (double)MotionWaveletsVideoDecoder.Step(quantiser, band);

    var count = band.Width * band.Height;
    var indices = new int[count];
    var any = false;
    for (var position = 0; position < count; ++position) {
      var row = position / band.Width;
      var column = position % band.Width;
      if ((row & 1) != 0)
        column = band.Width - 1 - column;
      var value = values[(band.Y + row) * plane.Width + band.X + column] / reconstruction;
      // Low bands are rounded; detail bands are truncated, the decoder adding half a step back.
      var index = band.IsLowBand
        ? (int)Math.Clamp(Math.Round(value, MidpointRounding.AwayFromZero), -16000, 16000)
        : (int)Math.Clamp(Math.Truncate(value), -short.MaxValue, short.MaxValue);
      indices[position] = index;
      any |= index != 0;
    }

    if (band.IsLowBand) {
      packet.Add(5);
      _PutU32(packet, quantiser);
      packet.AddRange(_Differential(indices));
      return;
    }
    if (!any) {
      packet.Add(0);
      return;
    }

    var ordinary = _Absolute(indices, false);
    var alternate = _Absolute(indices, true);
    var useAlternate = alternate != null && alternate.Length < ordinary!.Length;
    packet.Add(useAlternate ? (byte)10 : (byte)9);
    _PutU32(packet, quantiser);
    packet.AddRange(useAlternate ? alternate! : ordinary!);
  }

  /// <summary>Mode 5: the differences of successive indices; a repeated index is a run, which repeats the last value.</summary>
  private static byte[] _Differential(int[] indices) {
    var bits = new MpegBitWriter();
    var last = 0;
    var run = 0;
    foreach (var index in indices) {
      if (index == last) {
        ++run;
        continue;
      }
      _OrdinaryRun(bits, run);
      run = 0;
      _OrdinaryValue(bits, index - last);
      last = index;
    }
    _OrdinaryRun(bits, run);
    return bits.ToArray();
  }

  /// <summary>Modes 9 and 10: absolute indices with zero runs, or null where a value has no code in that book.</summary>
  private static byte[]? _Absolute(int[] indices, bool alternate) {
    var bits = new MpegBitWriter();
    var run = 0;
    foreach (var index in indices) {
      if (index == 0) {
        ++run;
        continue;
      }
      if (Math.Abs(index) > (alternate ? _ALTERNATE_LIMIT : _ORDINARY_LIMIT))
        return null;
      if (alternate) {
        _AlternateRun(bits, run);
        _AlternateValue(bits, index);
      } else {
        _OrdinaryRun(bits, run);
        _OrdinaryValue(bits, index);
      }
      run = 0;
    }
    if (alternate)
      _AlternateRun(bits, run);
    else
      _OrdinaryRun(bits, run);
    return bits.ToArray();
  }

  private static void _OrdinaryRun(MpegBitWriter bits, int count) {
    while (count > 0) {
      var (symbol, width, start, take) = count switch {
        <= 4 => (251 + count, 0, 0, count),
        <= 20 => (2, 4, 5, count),
        <= 276 => (3, 8, 21, count),
        _ => (4, 12, 277, Math.Min(count, 277 + 4095)),
      };
      MotionWaveletsCodebooks.WriteOrdinary(bits, symbol);
      if (width > 0)
        bits.WriteBits(take - start, width);
      count -= take;
    }
  }

  private static void _OrdinaryValue(MpegBitWriter bits, int value) {
    var magnitude = Math.Abs(value);
    if (magnitude <= 123) {
      MotionWaveletsCodebooks.WriteOrdinary(bits, value + 128);
      return;
    }
    var (symbol, width, start) = magnitude switch {
      <= 251 => (0, 8, 124),
      <= 2299 => (1, 12, 252),
      _ => (128, 16, 2300),
    };
    MotionWaveletsCodebooks.WriteOrdinary(bits, symbol);
    _WriteEscape(bits, value, width, start);
  }

  private static void _AlternateRun(MpegBitWriter bits, int count) {
    var widths = MotionWaveletsCodebooks.AlternateRunWidths;
    var starts = MotionWaveletsCodebooks.AlternateRunStarts;
    while (count > 0) {
      if (count <= 59) {
        MotionWaveletsCodebooks.WriteAlternate(bits, 64 + count);
        return;
      }
      // The twelve long-run symbols cover 60 to 84025 without a gap; longer runs are split.
      var index = 0;
      while (index < 11 && count < starts[index])
        ++index;
      var take = Math.Min(count, starts[index] + (1 << widths[index]) - 1);
      MotionWaveletsCodebooks.WriteAlternate(bits, 239 + index);
      bits.WriteBits(take - starts[index], widths[index]);
      count -= take;
    }
  }

  private static void _AlternateValue(MpegBitWriter bits, int value) {
    var magnitude = Math.Abs(value);
    if (magnitude <= 32) {
      MotionWaveletsCodebooks.WriteAlternate(bits, value + 32);
      return;
    }
    var (symbol, width, start) = magnitude <= 32 + 512 ? (255, 10, 33) : (254, 14, 545);
    MotionWaveletsCodebooks.WriteAlternate(bits, symbol);
    _WriteEscape(bits, value, width, start);
  }

  /// <summary>Escape payload: magnitudes from <paramref name="start"/> up, negative values in the lower half of the field.</summary>
  private static void _WriteEscape(MpegBitWriter bits, int value, int width, int start) {
    var signed = value < 0 ? value + start - 1 : value - start;
    bits.WriteBits(signed + (1 << (width - 1)), width);
  }

  private static void _PutU32(List<byte> packet, uint value) {
    packet.Add((byte)(value >> 24));
    packet.Add((byte)(value >> 16));
    packet.Add((byte)(value >> 8));
    packet.Add((byte)value);
  }
}
