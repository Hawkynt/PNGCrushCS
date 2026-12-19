using System;
using System.Buffers.Binary;
using System.IO;
using FileFormat.Codecs.CineForm;

namespace FileFormat.Gpr;

/// <summary>GoPro's four-component Bayer profile of the SMPTE ST 2073 elementary bitstream.</summary>
internal static class GprVc5 {
  private const uint _Marker = 0x56432d35;
  private const int _MaxPixels = 64 * 1024 * 1024;
  private const int _DefaultPrescale = 0x2800;
  private const int _Maximum = 4095;

  internal static bool SupportsPattern(ReadOnlySpan<byte> pattern)
    => pattern.SequenceEqual(new byte[] { 0, 1, 1, 2 }) || pattern.SequenceEqual(new byte[] { 1, 2, 0, 1 });

  private static void _Validate(int width, int height, int white, ReadOnlySpan<byte> pattern) {
    if (width < 2 || height < 2 || width > ushort.MaxValue || height > ushort.MaxValue ||
        (long)width * height > _MaxPixels || (width & 1) != 0 || (height & 1) != 0)
      throw new InvalidDataException($"VC-5 Bayer tile geometry {width}x{height} is invalid or exceeds the supported allocation limit.");
    if (!SupportsPattern(pattern))
      throw new NotSupportedException("GPR supports RGGB and GBRG Bayer tiles.");
    if (white is < 1 or > 65535)
      throw new InvalidDataException("GPR white level must be an unsigned 16-bit value.");
  }

  private static int _OutputShift(int white) => 16 - (32 - System.Numerics.BitOperations.LeadingZeroCount((uint)white));

  private static ushort[] _LogTable(int white) {
    var table = new ushort[4096];
    var shift = _OutputShift(white);
    for (var i = 0; i < table.Length; ++i)
      table[i] = (ushort)((int)(65535.0 * (Math.Pow(113.0, i / 4095.0) - 1.0) / 112.0) >> shift);
    return table;
  }

  internal static ushort[] Decode(ReadOnlyMemory<byte> packet, int width, int height, int white, ReadOnlySpan<byte> pattern) {
    _Validate(width, height, white, pattern);
    var span = packet.Span;
    if (span.Length < 4 || BinaryPrimitives.ReadUInt32BigEndian(span) != _Marker)
      throw new InvalidDataException("GPR tile does not start with the VC-5 marker.");

    // Geometry is carried by the TIFF tile and checked against the bitstream header.
    var widths = new int[4];
    var heights = new int[4];
    widths[0] = width / 2;
    heights[0] = height / 2;
    for (var i = 1; i < 4; ++i) {
      widths[i] = (widths[i - 1] + 1) / 2;
      heights[i] = (heights[i - 1] + 1) / 2;
    }

    var bands = new int[4][][];
    for (var i = 0; i < 4; ++i)
      bands[i] = new int[10][];
    var channel = 0;
    var subband = 0;
    var precision = 16;
    var quantization = 1;
    var prescale = _DefaultPrescale;
    var seen = 0;
    var hasWidth = false;
    var hasHeight = false;
    var hasFormat = false;
    var at = 4;
    while (seen < 40) {
      if (span.Length - at < 4)
        throw new InvalidDataException("GPR tile ends before all forty VC-5 codeblocks.");
      var signedTag = BinaryPrimitives.ReadInt16BigEndian(span[at..]);
      var tag = Math.Abs((int)signedTag);
      var optional = signedTag < 0;
      var value = (int)BinaryPrimitives.ReadUInt16BigEndian(span[(at + 2)..]);
      at += 4;

      switch (tag) {
        case 12: _Require(value == 4, "channel count"); break;
        case 14: _Require(value == 10, "subband count"); break;
        case 20: _Require(value == width, "image width"); hasWidth = true; break;
        case 21: _Require(value == height, "image height"); hasHeight = true; break;
        case 35: _Require(value is >= 8 and <= 16, "lowpass precision"); precision = value; break;
        case 48: _Require(value < 10, "subband number"); subband = value; break;
        case 53: _Require(value <= short.MaxValue, "quantisation"); quantization = value; break; // Cameras write 0 for the lowpass band.
        case 62: _Require(value < 4, "channel number"); if (channel != value) subband = 0; channel = value; break;
        case 84: _Require(value == 4, "RAW image format"); hasFormat = true; break;
        case 101: case 102: _Require(value == 12, "component precision"); break;
        case 104: _Require(value == width / 2, "channel width"); break;
        case 105: _Require(value == height / 2, "channel height"); break;
        case 106: case 107: _Require(value == 2, "Bayer pattern dimension"); break;
        case 108: _Require(value == 1, "components per sample"); break;
        case 109: prescale = value; break;
        default: {
          // A section size precedes nested tag/value pairs. Do not skip its children.
          var isLarge = (tag & 0x2000) != 0;
          var isSmall = (tag & 0x4000) != 0;
          var segments = isLarge ? ((tag & 255) << 16) | value : isSmall ? value : 0;
          var length = (long)segments * 4;
          if (length > span.Length - at)
            throw new InvalidDataException("GPR VC-5 chunk extends outside the tile.");

          if ((tag & 0xff00) == 0x6000) {
            _Require(hasWidth && hasHeight && hasFormat, "required image header");
            _Require(channel < 4 && subband < 10, "codeblock position");
            if (bands[channel][subband] != null)
              throw new InvalidDataException("Duplicate VC-5 channel/subband codeblock.");
            var level = subband == 0 ? 3 : 3 - (subband - 1) / 3;
            var count = checked(widths[level] * heights[level]);
            var block = packet.Slice(at, (int)length);
            bands[channel][subband] = subband == 0
              ? _ReadLowpass(block, count, precision)
              : _ReadHighpass(block, count, quantization > 0 ? quantization : throw new InvalidDataException("Invalid VC-5 highpass quantisation."));
            at += (int)length;
            ++seen;
            if (++subband == 10) {
              subband = 0;
              ++channel;
            }
          } else if (tag is >= 0x2000 and <= 0x27ff) {
            // Part 6 image/header/channel/wavelet/subband sections.
          } else if (tag is 0x4001 or 0x4002 or 0x4003) {
            throw new NotSupportedException("GPR custom inverse component permutations/transforms are not supported.");
          } else if (optional) {
            at += (int)length;
          } else {
            throw new NotSupportedException($"Unsupported required VC-5 tag 0x{tag:X4}.");
          }
          break;
        }
      }
    }

    var planes = new int[4][];
    for (var c = 0; c < 4; ++c) {
      var ll = bands[c][0];
      for (var level = 3; level > 0; --level) {
        var b = 1 + (3 - level) * 3;
        var shift = (prescale >> (14 - (level - 1) * 2)) & 3;
        if (shift is not (0 or 2))
          throw new NotSupportedException($"GPR VC-5 prescale {shift} is unsupported.");
        if (widths[level] < 3 || heights[level] < 3)
          throw new NotSupportedException("VC-5 inverse 2/6 filter needs at least three coefficients per dimension.");
        var reconstructed = CineFormWavelet.InverseSpatial(ll, bands[c][b], bands[c][b + 1], bands[c][b + 2],
          widths[level], heights[level], out var stride, out var rows, shift);
        var w = widths[level - 1];
        var h = heights[level - 1];
        if (stride == w && rows == h)
          ll = reconstructed;
        else {
          ll = new int[w * h];
          for (var y = 0; y < h; ++y)
            reconstructed.AsSpan(y * stride, w).CopyTo(ll.AsSpan(y * w));
        }

        // Each reconstructed band is stored as 16-bit coefficients, and the last one is limited to
        // the 14-bit range before the Bayer transform, as RawSpeed's reconstruction does; without the
        // clamp a lowpass overshoot below zero lands one log step away from its reading.
        for (var i = 0; i < ll.Length; ++i)
          ll[i] = level == 1 ? Math.Clamp(ll[i], 0, 16383) : (short)ll[i];
      }
      planes[c] = ll;
    }

    var log = _LogTable(white);
    var output = new ushort[width * height];
    var swapped = pattern[0] == 1;
    for (var y = 0; y < heights[0]; ++y)
      for (var x = 0; x < widths[0]; ++x) {
        var i = y * widths[0] + x;
        var g = planes[0][i];
        var r = log[Math.Clamp(g + 2 * (planes[1][i] - 2048), 0, _Maximum)];
        var b = log[Math.Clamp(g + 2 * (planes[2][i] - 2048), 0, _Maximum)];
        var gd = planes[3][i] - 2048;
        var g1 = log[Math.Clamp(g + gd, 0, _Maximum)];
        var g2 = log[Math.Clamp(g - gd, 0, _Maximum)];
        var top = (2 * y + (swapped ? 1 : 0)) * width + 2 * x;
        var bottom = (2 * y + (swapped ? 0 : 1)) * width + 2 * x;
        output[top] = r; output[top + 1] = swapped ? g2 : g1;
        output[bottom] = swapped ? g1 : g2; output[bottom + 1] = b;
      }
    return output;
  }

  private static void _Require(bool condition, string parameter) {
    if (!condition)
      throw new InvalidDataException($"Invalid VC-5 {parameter}.");
  }

  private static int[] _ReadLowpass(ReadOnlyMemory<byte> block, int count, int precision) {
    if ((long)count * precision > (long)block.Length * 8)
      throw new InvalidDataException("Truncated VC-5 lowpass codeblock.");
    var reader = new CineFormBitReader(block, 0);
    var result = new int[count];
    for (var i = 0; i < count; ++i) {
      result[i] = (int)reader.Peek(precision);
      reader.Advance(precision);
    }
    return result;
  }

  private static int[] _ReadHighpass(ReadOnlyMemory<byte> block, int count, int quantization) {
    var reader = new CineFormBitReader(block, 0);
    var result = new int[count];
    var at = 0;
    var bits = (long)block.Length * 8;
    while (at < count) {
      if (!CineFormCodebook.TryDecodeRun(reader, out var run, out var magnitude) ||
          reader.BitPosition > bits || run <= 0 || run > count - at)
        throw new InvalidDataException("Invalid or truncated VC-5 highpass run.");
      if (magnitude != 0) {
        if (reader.BitPosition >= bits || run != 1)
          throw new InvalidDataException("Truncated VC-5 coefficient sign.");
        var negative = reader.Peek(1) != 0;
        reader.Advance(1);
        var decoded = CineFormWavelet.CompandedMagnitude(magnitude) * quantization;
        if (decoded > short.MaxValue)
          throw new InvalidDataException("VC-5 dequantised coefficient exceeds its signed 16-bit range.");
        result[at] = negative ? -decoded : decoded;
      }
      at += run;
    }
    if (!CineFormCodebook.TryDecodeRun(reader, out var endRun, out var endValue) ||
        reader.BitPosition > bits || endRun != 0 || endValue != CineFormCodebook.BandEndMarkerValue)
      throw new InvalidDataException("Missing VC-5 end-of-band marker.");
    return result;
  }

  internal static byte[] Encode(ReadOnlySpan<ushort> samples, int width, int height, int white, ReadOnlySpan<byte> pattern) {
    _Validate(width, height, white, pattern);
    if (width < 48 || height < 48 || (width & 15) != 0 || (height & 15) != 0 || samples.Length != width * height)
      throw new ArgumentException("The GPR writer requires an edge-padded tile of at least 48x48 and dimensions divisible by sixteen.");

    var w = width / 2;
    var h = height / 2;
    var planes = new int[4][];
    for (var i = 0; i < 4; ++i)
      planes[i] = new int[w * h];
    var log = _LogTable(white);
    var forward = new int[log[^1] + 1];
    var code = 0;
    for (var i = 0; i < forward.Length; ++i) {
      while (code < _Maximum && Math.Abs(i - log[code + 1]) <= Math.Abs(i - log[code]))
        ++code;
      forward[i] = code;
    }

    var swapped = pattern[0] == 1;
    for (var y = 0; y < h; ++y)
      for (var x = 0; x < w; ++x) {
        var top = (2 * y + (swapped ? 1 : 0)) * width + 2 * x;
        var bottom = (2 * y + (swapped ? 0 : 1)) * width + 2 * x;
        var r = forward[Math.Min(samples[top], forward.Length - 1)];
        var g1 = forward[Math.Min(samples[swapped ? bottom : top + 1], forward.Length - 1)];
        var g2 = forward[Math.Min(samples[swapped ? top + 1 : bottom], forward.Length - 1)];
        var b = forward[Math.Min(samples[bottom + 1], forward.Length - 1)];
        var g = (g1 + g2) / 2;
        var i = y * w + x;
        planes[0][i] = g;
        planes[1][i] = 2048 + ((r - g) >> 1);
        planes[2][i] = 2048 + ((b - g) >> 1);
        planes[3][i] = 2048 + ((g1 - g2) >> 1);
      }

    using var stream = new MemoryStream();
    void Tag(int tag, int value) {
      Span<byte> pair = stackalloc byte[4];
      BinaryPrimitives.WriteUInt16BigEndian(pair, unchecked((ushort)tag));
      BinaryPrimitives.WriteUInt16BigEndian(pair[2..], checked((ushort)value));
      stream.Write(pair);
    }
    void Block(byte[] block) {
      var segments = block.Length / 4;
      if (segments > 0xffffff)
        throw new NotSupportedException("VC-5 codeblock exceeds its 24-bit segment count.");
      Tag(-(0x6000 | (segments >> 16)), segments & 0xffff);
      stream.Write(block);
    }

    stream.Write("VC-5"u8);
    Tag(20, width); Tag(21, height); Tag(12, 4); Tag(14, 10);
    Tag(84, 4); Tag(106, 2); Tag(107, 2); Tag(108, 1); Tag(102, 12);
    Tag(-109, _DefaultPrescale);
    Tag(35, 16);

    for (var c = 0; c < 4; ++c) {
      var ll = planes[c];
      var tw = w;
      var th = h;
      var high = new (int[] Lh, int[] Hl, int[] Hh, int Width, int Height)[3];
      for (var level = 0; level < 3; ++level) {
        // Prescale the input before the two-dimensional filter on the two coarse levels.
        if (level != 0)
          for (var i = 0; i < ll.Length; ++i)
            ll[i] = (ll[i] + 2) >> 2;
        var transformed = CineFormWavelet.ForwardSpatial(ll, tw, th);
        tw /= 2;
        th /= 2;
        high[level] = (transformed.Lh, transformed.Hl, transformed.Hh, tw, th);
        ll = transformed.Ll;
      }

      // RawSpeed files the prescale under whichever channel is current, so state it for each one.
      Tag(62, c); Tag(-109, _DefaultPrescale); Tag(48, 0); Tag(35, 16);
      var low = new CineFormBitWriter();
      foreach (var sample in ll)
        low.WriteBits((uint)Math.Clamp(sample, 0, ushort.MaxValue), 16);
      Block(low.ToSegmentAlignedArray());

      var bandNumber = 1;
      for (var level = 2; level >= 0; --level) {
        var band = high[level];
        foreach (var coefficients in new[] { band.Lh, band.Hl, band.Hh }) {
          var encoded = CineFormEntropyEncoder.Encode(coefficients, band.Width, band.Height, padRows: false);
          Tag(48, bandNumber++);
          Tag(53, encoded.Quantization);
          Block(encoded.Data);
        }
      }
    }
    return stream.ToArray();
  }
}
