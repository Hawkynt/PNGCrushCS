using System;
using System.Collections.Generic;

namespace FileFormat.Codecs.Bink;

/// <summary>
/// Codes one plane of a Bink 1 revision-<c>i</c> picture: chooses each 8x8 block's type by rate and
/// distortion, keeps the reconstruction a decoder will hold, and writes the bundles and DCT blocks in the
/// order <see cref="BinkPictureDecoder"/> reads them.
/// </summary>
/// <remarks>
/// Converted from <c>libavcodec/binkvideoenc.c</c> of the mobipeg FFmpeg fork (quatric, based on Justin
/// Marshall's LibBink encoder; LGPL-2.1-or-later — see <c>THIRD-PARTY-NOTICE.FFmpeg-Bink.txt</c>).
/// <para/>
/// <b>Block types used.</b> Skip (unchanged from the previous picture), fill, two-colour pattern split at
/// the block's mean, motion copy within ±<see cref="MotionRange"/> pixels, intra DCT, motion plus inter DCT,
/// and raw. The scaled, run and residue types are not produced. Every Huffman tree is stated as tree 0,
/// the identity, so every symbol is a plain four-bit value.
/// <para/>
/// <b>Exactness.</b> A DCT block is kept only when its integer reconstruction (the decoder's own
/// dequantisation and inverse transform, <see cref="BinkDsp"/>) stays within 32 bits and inside 0..255,
/// so every decoder computes the same pixels this encoder records as the reference for the next picture.
/// With <see cref="Lambda"/> zero the choice is by distortion alone and every block is exact.
/// </remarks>
internal sealed class BinkPlaneEncoder {

  internal const int BLOCK_SKIP = 0;
  internal const int BLOCK_MOTION = 2;
  internal const int BLOCK_INTRA = 5;
  internal const int BLOCK_FILL = 6;
  internal const int BLOCK_INTER = 7;
  internal const int BLOCK_PATTERN = 8;
  internal const int BLOCK_RAW = 9;

  private const int _SRC_BLOCK_TYPES = 0;
  private const int _SRC_SUB_BLOCK_TYPES = 1;
  private const int _SRC_COLORS = 2;
  private const int _SRC_PATTERN = 3;
  private const int _SRC_X_OFF = 4;
  private const int _SRC_Y_OFF = 5;
  private const int _SRC_INTRA_DC = 6;
  private const int _SRC_INTER_DC = 7;
  private const int _SRC_RUN = 8;
  private const int _SOURCES = 9;

  private static readonly double[,] _BASIS = _BuildBasis();

  /// <summary>The DCT quantiser index, 0 (finest) to 15.</summary>
  internal int Quantiser { get; init; } = 11;

  /// <summary>The rate-distortion weight in squared error per bit; zero codes every block exactly.</summary>
  internal double Lambda { get; init; }

  /// <summary>Rounding offset for intra coefficient magnitudes.</summary>
  internal double IntraRounding { get; init; } = 0.4;

  /// <summary>Rounding offset for inter coefficient magnitudes.</summary>
  internal double InterRounding { get; init; } = 0.3;

  /// <summary>How far, in pixels, motion is searched.</summary>
  internal int MotionRange { get; init; } = 15;

  /// <summary>One plane, padded to whole blocks, its stride its width.</summary>
  internal sealed class Plane(int width, int height) {
    internal readonly byte[] Pixels = new byte[width * height];
    internal readonly int Width = width;
    internal readonly int Height = height;
  }

  private struct _DctBlock {
    internal short[] Coefficients;
    internal int Quantiser;
  }

  private enum _Kind { Nibble, Color, Pattern, Motion, DcUnsigned, DcSigned }

  private sealed class _Bundle(_Kind kind, int lengthBits, IList<byte>? bytes, IList<short>? dcs, int count) {
    internal readonly _Kind Kind = kind;
    internal readonly int LengthBits = lengthBits;
    internal readonly IList<byte>? Bytes = bytes;
    internal readonly IList<short>? Dcs = dcs;
    internal readonly int Count = count;
    internal int Loaded;
    internal int Consumed;
    internal bool Ended;
  }

  private static double[,] _BuildBasis() {
    var basis = new double[8, 8];
    for (var f = 0; f < 8; ++f) {
      var alpha = f != 0 ? 1.0 : 1.0 / Math.Sqrt(2.0);
      for (var s = 0; s < 8; ++s)
        basis[f, s] = 0.5 * alpha * Math.Cos(Math.PI * (2 * s + 1) * f / 16.0);
    }
    return basis;
  }

  // ==========================================================================================
  // Bit writer (least significant bit first, as Bink reads)
  // ==========================================================================================

  internal sealed class BitWriter {
    private readonly List<byte> _bytes = [];
    private long _bits;
    private readonly bool _countOnly;

    internal BitWriter(bool countOnly = false) => this._countOnly = countOnly;

    internal long BitCount => this._bits;

    internal void Put(uint value, int count) {
      if (this._countOnly) {
        this._bits += count;
        return;
      }

      if (count < 32)
        value &= (1u << count) - 1;
      while (count > 0) {
        var offset = (int)(this._bits & 7);
        if (offset == 0)
          this._bytes.Add(0);
        var take = Math.Min(8 - offset, count);
        this._bytes[^1] |= (byte)((value & ((1u << take) - 1)) << offset);
        value >>= take;
        count -= take;
        this._bits += take;
      }
    }

    internal void AlignTo32() {
      var remainder = (int)(this._bits & 31);
      if (remainder != 0)
        this.Put(0, 32 - remainder);
    }

    internal byte[] ToArray() => [.. this._bytes];
  }

  private static int _HighestBit(int value) => value != 0 ? 31 - int.LeadingZeroCount(value) : -1;

  private static int _BitsRequired(int value) => value != 0 ? 32 - int.LeadingZeroCount(value) : 0;

  private static int _Log2(int value) => value != 0 ? 31 - int.LeadingZeroCount(value) : 0;

  // ==========================================================================================
  // DCT
  // ==========================================================================================

  private static void _ForwardDct(ReadOnlySpan<int> sample, Span<double> output) {
    Span<double> temp = stackalloc double[64];
    for (var v = 0; v < 8; ++v)
      for (var c = 0; c < 8; ++c) {
        var sum = 0.0;
        for (var r = 0; r < 8; ++r)
          sum += _BASIS[v, r] * sample[r * 8 + c];
        temp[v * 8 + c] = sum;
      }
    for (var v = 0; v < 8; ++v)
      for (var h = 0; h < 8; ++h) {
        var sum = 0.0;
        for (var c = 0; c < 8; ++c)
          sum += temp[v * 8 + c] * _BASIS[h, c];
        output[v * 8 + h] = sum;
      }
  }

  /// <summary>Dequantises and inverse-transforms as the decoder does; false where a product leaves 32
  /// bits, where decoders with wider arithmetic would disagree.</summary>
  private static bool _Reconstruct(in _DctBlock block, bool isInter, Span<int> output) {
    var table = isInter ? BinkTables.InterQuant : BinkTables.IntraQuant;
    var scan = BinkTables.Scan;
    output.Clear();
    for (var i = 0; i < 64; ++i) {
      if (block.Coefficients[i] == 0)
        continue;
      var product = (long)block.Coefficients[i] * table[block.Quantiser * 64 + i];
      if (product is < int.MinValue or > int.MaxValue)
        return false;
      output[scan[i]] = (int)product >> 11;
    }

    BinkDsp.Idct(output);
    return true;
  }

  /// <summary>Quantises one block and checks the decoder reproduces it in range; its reconstruction goes
  /// to <paramref name="reconstruction"/>.</summary>
  private static bool _TryDct(ref _DctBlock block, byte[] source, int sourceAt, int stride, byte[]? reference, int referenceAt,
    int quantiser, double rounding, Span<byte> reconstruction) {
    var table = reference != null ? BinkTables.InterQuant : BinkTables.IntraQuant;
    var scan = BinkTables.Scan;
    Span<int> sample = stackalloc int[64];
    for (var r = 0; r < 8; ++r)
      for (var c = 0; c < 8; ++c)
        sample[r * 8 + c] = source[sourceAt + r * stride + c] - (reference != null ? reference[referenceAt + r * stride + c] : 0);
    Span<double> transformed = stackalloc double[64];
    _ForwardDct(sample, transformed);

    var largest = 0;
    block.Coefficients ??= new short[64];
    for (var i = 0; i < 64; ++i) {
      var scaled = transformed[scan[i]] * BinkTables.IntraQuant[i] / table[quantiser * 64 + i];
      long value = i == 0
        ? (long)Math.Round(scaled, MidpointRounding.AwayFromZero)
        : (long)Math.Floor(Math.Abs(scaled) + rounding) * (scaled < 0 ? -1 : 1);
      if (i == 0) {
        if (reference != null ? value is < -1023 or > 1023 : value is < 0 or > 2047)
          return false;
      } else {
        if (Math.Abs(value) > 32767)
          return false;
        largest = Math.Max(largest, (int)Math.Abs(value));
      }

      block.Coefficients[i] = (short)value;
    }

    if (_BitsRequired(largest) > 15)
      return false;
    block.Quantiser = quantiser;

    Span<int> output = stackalloc int[64];
    if (!_Reconstruct(block, reference != null, output))
      return false;
    for (var r = 0; r < 8; ++r)
      for (var c = 0; c < 8; ++c) {
        var value = output[r * 8 + c] + (reference != null ? reference[referenceAt + r * stride + c] : 0);
        if (value is < 0 or > 255)
          return false;
        reconstruction[r * 8 + c] = (byte)value;
      }

    return true;
  }

  private static void _WriteCoefficient(BitWriter writer, int value, int magnitudeBits) {
    if (magnitudeBits != 0)
      writer.Put((uint)Math.Abs(value), magnitudeBits);
    writer.Put(value < 0 ? 1u : 0, 1);
  }

  private static bool _SubtreeLive(ReadOnlySpan<int> remaining, int coefficient, int mode, int magnitudeBits) {
    var span = mode switch { 0 => 20, 1 => 16, 2 => 4, _ => 1 };
    for (var i = coefficient; i < coefficient + span; ++i)
      if (remaining[i] != 0 && _HighestBit(Math.Abs(remaining[i])) >= magnitudeBits)
        return true;
    return false;
  }

  /// <summary>The mirror of the decoder's coefficient list walk.</summary>
  private static void _WriteDct(in _DctBlock block, BitWriter writer) {
    Span<int> remaining = stackalloc int[64];
    Span<int> coefficientList = stackalloc int[128];
    Span<int> modeList = stackalloc int[128];
    var listStart = 64;
    var listEnd = 64;
    var largest = 0;
    for (var i = 1; i < 64; ++i) {
      remaining[i] = block.Coefficients[i];
      largest = Math.Max(largest, Math.Abs(remaining[i]));
    }

    if (largest == 0) {
      writer.Put(0, 4);
      writer.Put((uint)block.Quantiser, 4);
      return;
    }

    var top = _HighestBit(largest);
    writer.Put((uint)(top + 1), 4);

    coefficientList[listEnd] = 4; modeList[listEnd++] = 0;
    coefficientList[listEnd] = 24; modeList[listEnd++] = 0;
    coefficientList[listEnd] = 44; modeList[listEnd++] = 0;
    coefficientList[listEnd] = 1; modeList[listEnd++] = 3;
    coefficientList[listEnd] = 2; modeList[listEnd++] = 3;
    coefficientList[listEnd] = 3; modeList[listEnd++] = 3;

    for (var bits = top; bits >= 0; --bits) {
      var position = listStart;
      while (position < listEnd) {
        var coefficient = coefficientList[position];
        var mode = modeList[position];
        if ((mode | coefficient) == 0) {
          ++position;
          continue;
        }

        var active = mode == 3
          ? remaining[coefficient] != 0 && _HighestBit(Math.Abs(remaining[coefficient])) == bits
          : _SubtreeLive(remaining, coefficient, mode, bits);
        writer.Put(active ? 1u : 0, 1);
        if (!active) {
          ++position;
          continue;
        }

        if (mode is 0 or 2) {
          if (mode == 0) {
            coefficientList[position] = coefficient + 4;
            modeList[position] = 1;
          } else {
            coefficientList[position] = 0;
            modeList[position++] = 0;
          }

          for (var g = 0; g < 4; ++g, ++coefficient) {
            var value = remaining[coefficient];
            if (value != 0 && _HighestBit(Math.Abs(value)) == bits) {
              writer.Put(0, 1);
              _WriteCoefficient(writer, value, bits);
              remaining[coefficient] = 0;
            } else {
              writer.Put(1, 1);
              coefficientList[--listStart] = coefficient;
              modeList[listStart] = 3;
            }
          }
        } else if (mode == 1) {
          modeList[position] = 2;
          for (var g = 0; g < 3; ++g) {
            coefficient += 4;
            coefficientList[listEnd] = coefficient;
            modeList[listEnd++] = 2;
          }
        } else {
          _WriteCoefficient(writer, remaining[coefficient], bits);
          remaining[coefficient] = 0;
          coefficientList[position] = 0;
          modeList[position++] = 0;
        }
      }
    }

    writer.Put((uint)block.Quantiser, 4);
  }

  private static long _DctCost(in _DctBlock block) {
    var counter = new BitWriter(countOnly: true);
    _WriteDct(block, counter);
    return counter.BitCount;
  }

  private static bool _IsZero(in _DctBlock block) {
    foreach (var coefficient in block.Coefficients)
      if (coefficient != 0)
        return false;
    return true;
  }

  // ==========================================================================================
  // Bundles
  // ==========================================================================================

  private static bool _AllEqual(IList<byte> values, int start, int count) {
    for (var i = 1; i < count; ++i)
      if (values[start + i] != values[start])
        return false;
    return true;
  }

  private static void _WriteDcs(BitWriter writer, IList<short> values, int start, int count, bool isSigned) {
    int value = values[start];
    writer.Put((uint)Math.Abs(value), isSigned ? 10 : 11);
    if (isSigned && value != 0)
      writer.Put(value < 0 ? 1u : 0, 1);
    for (var offset = 1; offset < count; offset += 8) {
      var group = Math.Min(8, count - offset);
      var largest = 0;
      var previous = value;
      for (var i = 0; i < group; ++i) {
        largest = Math.Max(largest, Math.Abs(values[start + offset + i] - previous));
        previous = values[start + offset + i];
      }

      var size = _BitsRequired(largest);
      writer.Put((uint)size, 4);
      for (var i = 0; i < group; ++i) {
        var delta = values[start + offset + i] - value;
        if (size != 0) {
          writer.Put((uint)Math.Abs(delta), size);
          if (delta != 0)
            writer.Put(delta < 0 ? 1u : 0, 1);
        }
        value = values[start + offset + i];
      }
    }
  }

  private static void _WriteIfNeeded(_Bundle bundle, BitWriter writer, int requested) {
    if (bundle.Ended || bundle.Loaded > bundle.Consumed)
      return;

    var count = Math.Min(bundle.Count - bundle.Loaded, requested);
    writer.Put((uint)count, bundle.LengthBits);
    if (count == 0) {
      bundle.Ended = true;
      return;
    }

    var at = bundle.Loaded;
    switch (bundle.Kind) {
      case _Kind.DcUnsigned:
      case _Kind.DcSigned:
        _WriteDcs(writer, bundle.Dcs!, at, count, bundle.Kind == _Kind.DcSigned);
        break;
      case _Kind.Nibble:
        if (_AllEqual(bundle.Bytes!, at, count)) {
          writer.Put(1, 1);
          writer.Put(bundle.Bytes![at], 4);
        } else {
          writer.Put(0, 1);
          for (var i = 0; i < count; ++i)
            writer.Put(bundle.Bytes![at + i], 4);
        }
        break;
      case _Kind.Motion: {
        var constant = _AllEqual(bundle.Bytes!, at, count);
        writer.Put(constant ? 1u : 0, 1);
        for (var i = 0; i < (constant ? 1 : count); ++i) {
          var value = (sbyte)bundle.Bytes![at + i];
          writer.Put((uint)Math.Abs(value), 4);
          if (value != 0)
            writer.Put(value < 0 ? 1u : 0, 1);
        }
        break;
      }
      case _Kind.Color: {
        var constant = _AllEqual(bundle.Bytes!, at, count);
        writer.Put(constant ? 1u : 0, 1);
        for (var i = 0; i < (constant ? 1 : count); ++i) {
          writer.Put((uint)(bundle.Bytes![at + i] >> 4), 4);
          writer.Put((uint)(bundle.Bytes![at + i] & 15), 4);
        }
        break;
      }
      case _Kind.Pattern:
        for (var i = 0; i < count; ++i) {
          writer.Put((uint)(bundle.Bytes![at + i] & 15), 4);
          writer.Put((uint)(bundle.Bytes![at + i] >> 4), 4);
        }
        break;
    }

    bundle.Loaded += count;
  }

  private static int _NextNonZero(int[] consumed, int row, int rows) {
    for (var i = row; i < rows; ++i)
      if (consumed[i] != 0)
        return consumed[i];
    return 0;
  }

  // ==========================================================================================
  // Blocks
  // ==========================================================================================

  private static long _Ssd(byte[] a, int at, int stride, ReadOnlySpan<byte> b) {
    long distortion = 0;
    for (var r = 0; r < 8; ++r)
      for (var c = 0; c < 8; ++c) {
        var e = a[at + r * stride + c] - b[r * 8 + c];
        distortion += e * e;
      }
    return distortion;
  }

  private static int _Sad(byte[] a, int aAt, byte[] b, int bAt, int stride) {
    var distortion = 0;
    for (var r = 0; r < 8; ++r)
      for (var c = 0; c < 8; ++c)
        distortion += Math.Abs(a[aAt + r * stride + c] - b[bAt + r * stride + c]);
    return distortion;
  }

  private static void _Gather(Span<byte> destination, byte[] source, int at, int stride) {
    for (var r = 0; r < 8; ++r)
      source.AsSpan(at + r * stride, 8).CopyTo(destination[(r * 8)..]);
  }

  private static bool _BlocksEqual(byte[] a, byte[] b, int at, int stride) {
    for (var r = 0; r < 8; ++r)
      if (!a.AsSpan(at + r * stride, 8).SequenceEqual(b.AsSpan(at + r * stride, 8)))
        return false;
    return true;
  }

  /// <summary>Codes <paramref name="source"/> into <paramref name="writer"/>, leaving in
  /// <paramref name="output"/> what a decoder will hold.</summary>
  /// <param name="source">The plane to code.</param>
  /// <param name="previous">The previous picture's reconstruction, or null for a key frame.</param>
  /// <param name="output">Receives this picture's reconstruction.</param>
  /// <param name="logicalWidth">The plane's width before padding, which sizes the bundle count fields.</param>
  /// <param name="writer">Receives the plane's bits, padded to a 32-bit boundary.</param>
  internal void Encode(Plane source, Plane? previous, Plane output, int logicalWidth, BitWriter writer) {
    var stride = source.Width;
    var blocksWide = source.Width >> 3;
    var blocksHigh = source.Height >> 3;
    var range = this.MotionRange;

    var types = new List<byte>();
    var colors = new List<byte>();
    var patterns = new List<byte>();
    var xOffsets = new List<byte>();
    var yOffsets = new List<byte>();
    var intraDcs = new List<short>();
    var interDcs = new List<short>();
    var dcts = new _DctBlock?[blocksWide * blocksHigh];
    var consumed = new int[_SOURCES][];
    for (var i = 0; i < _SOURCES; ++i)
      consumed[i] = new int[blocksHigh];

    Span<byte> reconstruction = stackalloc byte[64];
    Span<byte> best = stackalloc byte[64];
    Span<byte> pattern = stackalloc byte[8];
    Span<byte> bestPattern = stackalloc byte[8];
    var pixels = source.Pixels;

    for (var by = 0; by < blocksHigh; ++by) {
      var colors0 = colors.Count;
      var patterns0 = patterns.Count;
      var motion0 = xOffsets.Count;
      var intra0 = intraDcs.Count;
      var inter0 = interDcs.Count;

      for (var bx = 0; bx < blocksWide; ++bx) {
        var at = by * 8 * stride + bx * 8;
        var blockIndex = types.Count;

        if (previous != null && _BlocksEqual(pixels, previous.Pixels, at, stride)) {
          types.Add(BLOCK_SKIP);
          for (var r = 0; r < 8; ++r)
            Buffer.BlockCopy(previous.Pixels, at + r * stride, output.Pixels, at + r * stride, 8);
          continue;
        }

        var bestCost = double.PositiveInfinity;
        var bestDistortion = long.MaxValue;
        var type = BLOCK_RAW;
        var motionX = 0;
        var motionY = 0;
        var bestMotionX = 0;
        var bestMotionY = 0;
        var motionBits = 0;
        var motionReference = -1;
        var bestColor0 = 0;
        var bestColor1 = 0;
        var dct = new _DctBlock { Coefficients = new short[64] };
        _DctBlock bestDct = default;

        bool Candidate(int candidate, long distortion, long bits, Span<byte> rec, Span<byte> bestRec) {
          var cost = distortion + this.Lambda * bits;
          if (!(cost < bestCost))
            return false;
          bestCost = cost;
          bestDistortion = distortion;
          type = candidate;
          rec.CopyTo(bestRec);
          return true;
        }

        var sum = 0;
        for (var r = 0; r < 8; ++r)
          for (var c = 0; c < 8; ++c)
            sum += pixels[at + r * stride + c];
        var fill = (sum + 32) >> 6;
        reconstruction.Fill((byte)fill);
        Candidate(BLOCK_FILL, _Ssd(pixels, at, stride, reconstruction), 12, reconstruction, best);

        if (bestDistortion != 0) {
          if (previous != null) {
            _Gather(reconstruction, previous.Pixels, at, stride);
            Candidate(BLOCK_SKIP, _Ssd(pixels, at, stride, reconstruction), 4, reconstruction, best);

            var bestSad = int.MaxValue;
            for (var dy = -range; dy <= range; ++dy)
              for (var dx = -range; dx <= range; ++dx) {
                var sx = bx * 8 + dx;
                var sy = by * 8 + dy;
                if (sx < 0 || sy < 0 || sx + 8 > previous.Width || sy + 8 > previous.Height)
                  continue;
                var sad = _Sad(pixels, at, previous.Pixels, sy * stride + sx, stride);
                if (sad < bestSad || (sad == bestSad && dx == 0 && dy == 0)) {
                  bestSad = sad;
                  motionX = dx;
                  motionY = dy;
                }
              }

            motionReference = (by * 8 + motionY) * stride + bx * 8 + motionX;
            motionBits = 8 + (motionX != 0 ? 1 : 0) + (motionY != 0 ? 1 : 0);
            if (motionX != 0 || motionY != 0) {
              _Gather(reconstruction, previous.Pixels, motionReference, stride);
              if (Candidate(BLOCK_MOTION, _Ssd(pixels, at, stride, reconstruction), 4 + motionBits, reconstruction, best)) {
                bestMotionX = motionX;
                bestMotionY = motionY;
              }
            }
          }

          int low = 0, high = 0, lowCount = 0, highCount = 0;
          for (var r = 0; r < 8; ++r)
            for (var c = 0; c < 8; ++c) {
              var value = pixels[at + r * stride + c];
              if (value * 64 > sum) {
                high += value;
                ++highCount;
              } else {
                low += value;
                ++lowCount;
              }
            }

          if (lowCount != 0 && highCount != 0) {
            var color0 = (low + lowCount / 2) / lowCount;
            var color1 = (high + highCount / 2) / highCount;
            for (var r = 0; r < 8; ++r) {
              var bits = 0;
              for (var c = 0; c < 8; ++c) {
                var one = pixels[at + r * stride + c] * 64 > sum;
                bits |= (one ? 1 : 0) << c;
                reconstruction[r * 8 + c] = (byte)(one ? color1 : color0);
              }
              pattern[r] = (byte)bits;
            }

            if (Candidate(BLOCK_PATTERN, _Ssd(pixels, at, stride, reconstruction), 84, reconstruction, best)) {
              bestColor0 = color0;
              bestColor1 = color1;
              pattern.CopyTo(bestPattern);
            }
          }

          if (_TryDct(ref dct, pixels, at, stride, null, 0, this.Quantiser, this.IntraRounding, reconstruction)
              && Candidate(BLOCK_INTRA, _Ssd(pixels, at, stride, reconstruction), _DctCost(dct) + 10, reconstruction, best))
            bestDct = new() { Coefficients = (short[])dct.Coefficients.Clone(), Quantiser = dct.Quantiser };

          if (previous != null
              && _TryDct(ref dct, pixels, at, stride, previous.Pixels, motionReference, this.Quantiser, this.InterRounding, reconstruction)
              && !_IsZero(dct)
              && Candidate(BLOCK_INTER, _Ssd(pixels, at, stride, reconstruction), _DctCost(dct) + 8 + motionBits, reconstruction, best)) {
            bestDct = new() { Coefficients = (short[])dct.Coefficients.Clone(), Quantiser = dct.Quantiser };
            bestMotionX = motionX;
            bestMotionY = motionY;
          }

          _Gather(reconstruction, pixels, at, stride);
          Candidate(BLOCK_RAW, 0, 516, reconstruction, best);
        }

        types.Add((byte)type);
        switch (type) {
          case BLOCK_FILL:
            colors.Add((byte)fill);
            break;
          case BLOCK_MOTION:
            xOffsets.Add(unchecked((byte)(sbyte)bestMotionX));
            yOffsets.Add(unchecked((byte)(sbyte)bestMotionY));
            break;
          case BLOCK_PATTERN:
            colors.Add((byte)bestColor0);
            colors.Add((byte)bestColor1);
            foreach (var row in bestPattern)
              patterns.Add(row);
            break;
          case BLOCK_INTRA:
            dcts[blockIndex] = bestDct;
            intraDcs.Add(bestDct.Coefficients![0]);
            break;
          case BLOCK_INTER:
            dcts[blockIndex] = bestDct;
            xOffsets.Add(unchecked((byte)(sbyte)bestMotionX));
            yOffsets.Add(unchecked((byte)(sbyte)bestMotionY));
            interDcs.Add(bestDct.Coefficients![0]);
            break;
          case BLOCK_RAW:
            foreach (var value in best)
              colors.Add(value);
            break;
        }

        for (var r = 0; r < 8; ++r)
          best.Slice(r * 8, 8).CopyTo(output.Pixels.AsSpan(at + r * stride, 8));
      }

      consumed[_SRC_COLORS][by] = colors.Count - colors0;
      consumed[_SRC_PATTERN][by] = patterns.Count - patterns0;
      consumed[_SRC_X_OFF][by] = xOffsets.Count - motion0;
      consumed[_SRC_Y_OFF][by] = xOffsets.Count - motion0;
      consumed[_SRC_INTRA_DC][by] = intraDcs.Count - intra0;
      consumed[_SRC_INTER_DC][by] = interDcs.Count - inter0;
    }

    var aligned = (Math.Max(logicalWidth, 8) + 7) & ~7;
    var lengthBits = new int[_SOURCES];
    lengthBits[_SRC_BLOCK_TYPES] = _Log2((aligned >> 3) + 511) + 1;
    lengthBits[_SRC_SUB_BLOCK_TYPES] = _Log2((aligned >> 4) + 511) + 1;
    lengthBits[_SRC_COLORS] = _Log2(blocksWide * 64 + 511) + 1;
    lengthBits[_SRC_X_OFF] = lengthBits[_SRC_Y_OFF] = lengthBits[_SRC_INTRA_DC] = lengthBits[_SRC_INTER_DC] = _Log2((aligned >> 3) + 511) + 1;
    lengthBits[_SRC_PATTERN] = _Log2((blocksWide << 3) + 511) + 1;
    lengthBits[_SRC_RUN] = _Log2(blocksWide * 48 + 511) + 1;

    // Identity trees everywhere: tree 0 for each bundle, and sixteen more for the colours' high nibbles.
    for (var s = 0; s < _SOURCES; ++s) {
      if (s == _SRC_COLORS)
        for (var t = 0; t < 16; ++t)
          writer.Put(0, 4);
      if (s != _SRC_INTRA_DC && s != _SRC_INTER_DC)
        writer.Put(0, 4);
    }

    var bundles = new _Bundle[_SOURCES];
    bundles[_SRC_BLOCK_TYPES] = new(_Kind.Nibble, lengthBits[_SRC_BLOCK_TYPES], types, null, types.Count);
    bundles[_SRC_SUB_BLOCK_TYPES] = new(_Kind.Nibble, lengthBits[_SRC_SUB_BLOCK_TYPES], null, null, 0);
    bundles[_SRC_COLORS] = new(_Kind.Color, lengthBits[_SRC_COLORS], colors, null, colors.Count);
    bundles[_SRC_PATTERN] = new(_Kind.Pattern, lengthBits[_SRC_PATTERN], patterns, null, patterns.Count);
    bundles[_SRC_X_OFF] = new(_Kind.Motion, lengthBits[_SRC_X_OFF], xOffsets, null, xOffsets.Count);
    bundles[_SRC_Y_OFF] = new(_Kind.Motion, lengthBits[_SRC_Y_OFF], yOffsets, null, yOffsets.Count);
    bundles[_SRC_INTRA_DC] = new(_Kind.DcUnsigned, lengthBits[_SRC_INTRA_DC], null, intraDcs, intraDcs.Count);
    bundles[_SRC_INTER_DC] = new(_Kind.DcSigned, lengthBits[_SRC_INTER_DC], null, interDcs, interDcs.Count);
    bundles[_SRC_RUN] = new(_Kind.Nibble, lengthBits[_SRC_RUN], null, null, 0);

    for (var by = 0; by < blocksHigh; ++by) {
      _WriteIfNeeded(bundles[_SRC_BLOCK_TYPES], writer, blocksWide);
      _WriteIfNeeded(bundles[_SRC_SUB_BLOCK_TYPES], writer, 0);
      for (var s = _SRC_COLORS; s <= _SRC_INTER_DC; ++s)
        _WriteIfNeeded(bundles[s], writer, _NextNonZero(consumed[s], by, blocksHigh));
      _WriteIfNeeded(bundles[_SRC_RUN], writer, 0);

      for (var bx = 0; bx < blocksWide; ++bx)
        if (dcts[by * blocksWide + bx] is { } block)
          _WriteDct(block, writer);

      bundles[_SRC_BLOCK_TYPES].Consumed += blocksWide;
      for (var s = _SRC_COLORS; s <= _SRC_INTER_DC; ++s)
        bundles[s].Consumed += consumed[s][by];
    }

    foreach (var bundle in bundles)
      if (bundle.Consumed != bundle.Count || bundle.Loaded != bundle.Count)
        throw new InvalidOperationException("Bink bundle accounting went wrong; this is a fault in the encoder.");

    writer.AlignTo32();
  }
}
