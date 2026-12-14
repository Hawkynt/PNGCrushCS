using System;
using System.Buffers;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;
using System.Threading.Tasks;

namespace FileFormat.Jpeg;

/// <summary>
/// The encoder's front end: colour conversion, chroma downsampling, forward DCT and quantisation,
/// one row of MCUs at a time and the rows side by side.
/// </summary>
/// <remarks>
/// Each row of MCUs needs nothing but its own pixel rows, so the rows run in parallel and every one
/// writes only its own blocks; the result does not depend on how the work was split. The planes are
/// never built whole: a row converts the pixel rows it covers into small buffers, pads them to the
/// MCU edge, and transforms them straight into the coefficient store.
/// <para/>
/// Every step computes exactly what <see cref="JpegColorConverter.RgbToYCbCr"/>,
/// <see cref="JpegColorConverter.Downsample"/>, <see cref="JpegDct.ForwardDct"/> and
/// <see cref="JpegQuantizer.QuantizeDctOutput"/> compute, which stay as the reference the tests hold
/// this against. The vector forward DCT is libjpeg's integer one (jfdctint.c) eight rows or columns
/// at a time, so it is bit for bit the scalar one; the quantiser divides in single precision, which
/// is exact for every dividend and divisor the transform and an 8-bit table can produce.
/// </remarks>
internal static class JpegForwardTransform {

  private const int _CONST_BITS = 13;
  private const int _PASS1_BITS = 2;

  /// <summary>Whether the eight-lane integer path can run on this machine.</summary>
  public static bool IsVectorized => Avx2.IsSupported;

  /// <summary>Builds every component's quantised coefficients from interleaved pixels.</summary>
  /// <param name="pixels">RGB24, or Gray8 when <paramref name="isGrayscale"/> and the length is one byte a pixel.</param>
  /// <param name="chromaH">Horizontal chroma subsampling factor; luma's sampling factor too.</param>
  /// <param name="chromaV">Vertical chroma subsampling factor; luma's sampling factor too.</param>
  public static JpegComponentData[] BuildComponents(
    byte[] pixels, int width, int height, bool isGrayscale,
    int chromaH, int chromaV, int[] lumaQuantNatural, int[]? chromaQuantNatural
  ) {
    var mcuCols = (width + chromaH * 8 - 1) / (chromaH * 8);
    var mcuRows = (height + chromaV * 8 - 1) / (chromaV * 8);
    var isGray8 = isGrayscale && pixels.Length == width * height;

    var components = new JpegComponentData[isGrayscale ? 1 : 3];
    components[0] = JpegComponentData.Allocate(mcuCols * chromaH, mcuRows * chromaV);
    if (!isGrayscale) {
      components[1] = JpegComponentData.Allocate(mcuCols, mcuRows);
      components[2] = JpegComponentData.Allocate(mcuCols, mcuRows);
    }

    var lumaQuant = new Divisors(lumaQuantNatural);
    var chromaQuant = chromaQuantNatural == null ? null : new Divisors(chromaQuantNatural);

    var job = new Job {
      Pixels = pixels, Width = width, Height = height,
      IsGrayscale = isGrayscale, IsGray8 = isGray8,
      ChromaH = chromaH, ChromaV = chromaV, McuCols = mcuCols,
      Components = components, LumaQuant = lumaQuant, ChromaQuant = chromaQuant,
    };

    // Small pictures are not worth the threads' start-up.
    if ((long)width * height < 1 << 16)
      for (var row = 0; row < mcuRows; ++row)
        job.McuRow(row);
    else
      Parallel.For(0, mcuRows, job.McuRow);

    return components;
  }

  /// <summary>The state one encode shares among its rows of MCUs; read-only once built.</summary>
  private sealed class Job {
    public required byte[] Pixels;
    public required int Width;
    public required int Height;
    public required bool IsGrayscale;
    public required bool IsGray8;
    public required int ChromaH;
    public required int ChromaV;
    public required int McuCols;
    public required JpegComponentData[] Components;
    public required Divisors LumaQuant;
    public required Divisors? ChromaQuant;

    public void McuRow(int mcuRow) {
      var lumaRows = 8 * this.ChromaV;
      var paddedWidth = this.McuCols * 8 * this.ChromaH;
      var width = this.Width;
      var subsampled = this.ChromaH > 1 || this.ChromaV > 1;

      var pool = ArrayPool<byte>.Shared;
      var luma = pool.Rent(lumaRows * paddedWidth);
      byte[]? cbFull = null, crFull = null, cb = null, cr = null;
      var chromaWidth = this.McuCols * 8;
      if (!this.IsGrayscale) {
        cbFull = pool.Rent(lumaRows * paddedWidth);
        crFull = pool.Rent(lumaRows * paddedWidth);
        if (subsampled) {
          cb = pool.Rent(8 * chromaWidth);
          cr = pool.Rent(8 * chromaWidth);
        }
      }

      try {
        // Pixel rows past the bottom repeat the last one, as the block padding always did.
        for (var j = 0; j < lumaRows; ++j) {
          var sourceRow = Math.Min(mcuRow * lumaRows + j, this.Height - 1);
          var yRow = luma.AsSpan(j * paddedWidth, paddedWidth);
          if (this.IsGrayscale) {
            if (this.IsGray8)
              this.Pixels.AsSpan(sourceRow * width, width).CopyTo(yRow);
            else
              _TakeFirstChannel(this.Pixels.AsSpan(sourceRow * width * 3, width * 3), yRow[..width]);
          } else
            ConvertRow(
              this.Pixels.AsSpan(sourceRow * width * 3, width * 3),
              yRow[..width],
              cbFull.AsSpan(j * paddedWidth, width),
              crFull.AsSpan(j * paddedWidth, width));

          _PadRow(yRow, width);
          if (!this.IsGrayscale && !subsampled) {
            _PadRow(cbFull.AsSpan(j * paddedWidth, paddedWidth), width);
            _PadRow(crFull.AsSpan(j * paddedWidth, paddedWidth), width);
          }
        }

        if (subsampled) {
          _DownsampleStripe(cbFull!, cb!, mcuRow, paddedWidth, chromaWidth);
          _DownsampleStripe(crFull!, cr!, mcuRow, paddedWidth, chromaWidth);
        }

        Span<int> scratch = stackalloc int[64];
        var lumaData = this.Components[0];
        for (var v = 0; v < this.ChromaV; ++v) {
          var by = mcuRow * this.ChromaV + v;
          for (var bx = 0; bx < lumaData.WidthInBlocks; ++bx)
            ForwardDctQuantize(
              luma.AsSpan(v * 8 * paddedWidth + bx * 8), paddedWidth, this.LumaQuant,
              lumaData.Coefficients.AsSpan((by * lumaData.WidthInBlocks + bx) * 64, 64), scratch);
        }

        if (this.IsGrayscale)
          return;

        var (cbSource, crSource, stride) = subsampled ? (cb!, cr!, chromaWidth) : (cbFull!, crFull!, paddedWidth);
        for (var c = 1; c <= 2; ++c) {
          var data = this.Components[c];
          var source = c == 1 ? cbSource : crSource;
          for (var bx = 0; bx < data.WidthInBlocks; ++bx)
            ForwardDctQuantize(
              source.AsSpan(bx * 8), stride, this.ChromaQuant!,
              data.Coefficients.AsSpan((mcuRow * data.WidthInBlocks + bx) * 64, 64), scratch);
        }
      } finally {
        pool.Return(luma);
        if (cbFull != null) pool.Return(cbFull);
        if (crFull != null) pool.Return(crFull);
        if (cb != null) pool.Return(cb);
        if (cr != null) pool.Return(cr);
      }
    }

    /// <summary>Box-filters one row of MCUs' full-resolution chroma down to its 8 subsampled rows.</summary>
    /// <remarks>
    /// Exactly <see cref="JpegColorConverter.Downsample"/> on the whole plane, then padded as the
    /// blocks pad it: a cell at the picture's edge averages only the samples that exist, and the
    /// columns and rows past the subsampled plane's own edge repeat its last ones.
    /// </remarks>
    private void _DownsampleStripe(byte[] full, byte[] target, int mcuRow, int fullStride, int stride) {
      var h = this.ChromaH;
      var v = this.ChromaV;
      var chromaWidth = (this.Width + h - 1) / h;
      var chromaHeight = (this.Height + v - 1) / v;
      var firstLumaRow = mcuRow * 8 * v;

      for (var c = 0; c < 8; ++c) {
        var cy = Math.Min(mcuRow * 8 + c, chromaHeight - 1);
        var rowsHere = Math.Min(v, this.Height - cy * v);
        var top = full.AsSpan((cy * v - firstLumaRow) * fullStride, fullStride);
        var bottom = rowsHere > 1 ? full.AsSpan((cy * v + 1 - firstLumaRow) * fullStride, fullStride) : top;
        var output = target.AsSpan(c * stride, stride);

        // Whole cells, which is all of them but perhaps the last column.
        var whole = this.Width / h;
        if (h == 2 && rowsHere == 2)
          _Average2x2(top, bottom, output[..whole]);
        else if (h == 2)
          _Average2x1(top, output[..whole]);
        else
          for (var x = 0; x < whole; ++x)
            output[x] = (byte)(rowsHere == 2 ? (top[x] + bottom[x] + 1) >> 1 : top[x]);

        for (var cx = whole; cx < chromaWidth; ++cx) {
          var sum = 0;
          var count = 0;
          for (var dx = 0; dx < h; ++dx) {
            var sx = cx * h + dx;
            if (sx >= this.Width)
              continue;
            sum += top[sx];
            ++count;
            if (rowsHere > 1) {
              sum += bottom[sx];
              ++count;
            }
          }

          output[cx] = (byte)((sum + count / 2) / count);
        }

        _PadRow(output, chromaWidth);
      }
    }
  }

  /// <summary>Repeats a row's last sample out to the end of its padded length.</summary>
  private static void _PadRow(Span<byte> row, int width) {
    if (width < row.Length)
      row[width..].Fill(row[width - 1]);
  }

  private static void _TakeFirstChannel(ReadOnlySpan<byte> rgb, Span<byte> target) {
    for (var i = 0; i < target.Length; ++i)
      target[i] = rgb[i * 3];
  }

  /// <summary>Averages 2x2 cells with rounding: (a + b + c + d + 2) / 4.</summary>
  private static void _Average2x2(ReadOnlySpan<byte> top, ReadOnlySpan<byte> bottom, Span<byte> output) {
    var x = 0;
    if (Avx2.IsSupported) {
      // Horizontal pair sums by multiply-add against ones, then the two rows, then the rounding.
      var ones = Vector256.Create((byte)1).AsSByte();
      var two = Vector256.Create((short)2);
      for (; x + 16 <= output.Length; x += 16) {
        var a = Avx2.MultiplyAddAdjacent(Vector256.LoadUnsafe(ref MemoryMarshal.GetReference(top), (nuint)(2 * x)), ones);
        var b = Avx2.MultiplyAddAdjacent(Vector256.LoadUnsafe(ref MemoryMarshal.GetReference(bottom), (nuint)(2 * x)), ones);
        var sum = Avx2.ShiftRightLogical(Avx2.Add(Avx2.Add(a, b), two), 2);
        var packed = Avx2.PackUnsignedSaturate(sum, sum); // per lane: s0..s7 s0..s7 | s8..s15 s8..s15
        var ordered = Avx2.Permute4x64(packed.AsInt64(), 0b_00_00_10_00).AsByte();
        ordered.GetLower().StoreUnsafe(ref MemoryMarshal.GetReference(output), (nuint)x);
      }
    }

    for (; x < output.Length; ++x)
      output[x] = (byte)((top[2 * x] + top[2 * x + 1] + bottom[2 * x] + bottom[2 * x + 1] + 2) >> 2);
  }

  /// <summary>Averages horizontal pairs with rounding: (a + b + 1) / 2.</summary>
  private static void _Average2x1(ReadOnlySpan<byte> row, Span<byte> output) {
    var x = 0;
    if (Avx2.IsSupported) {
      var ones = Vector256.Create((byte)1).AsSByte();
      var one = Vector256.Create((short)1);
      for (; x + 16 <= output.Length; x += 16) {
        var a = Avx2.MultiplyAddAdjacent(Vector256.LoadUnsafe(ref MemoryMarshal.GetReference(row), (nuint)(2 * x)), ones);
        var sum = Avx2.ShiftRightLogical(Avx2.Add(a, one), 1);
        var packed = Avx2.PackUnsignedSaturate(sum, sum);
        var ordered = Avx2.Permute4x64(packed.AsInt64(), 0b_00_00_10_00).AsByte();
        ordered.GetLower().StoreUnsafe(ref MemoryMarshal.GetReference(output), (nuint)x);
      }
    }

    for (; x < output.Length; ++x)
      output[x] = (byte)((row[2 * x] + row[2 * x + 1] + 1) >> 1);
  }

  /// <summary>Converts one row of RGB24 to Y, Cb and Cr, as <see cref="JpegColorConverter.RgbToYCbCr"/> does.</summary>
  public static void ConvertRow(ReadOnlySpan<byte> rgb, Span<byte> y, Span<byte> cb, Span<byte> cr) {
    var count = y.Length;
    var i = 0;
    if (Avx2.IsSupported && count >= 16) {
      ref var source = ref MemoryMarshal.GetReference(rgb);
      ref var yOut = ref MemoryMarshal.GetReference(y);
      ref var cbOut = ref MemoryMarshal.GetReference(cb);
      ref var crOut = ref MemoryMarshal.GetReference(cr);

      // Eight pixels are 24 bytes: the first sixteen hold pixels 0 to 4 and the red of 5, the
      // sixteen from byte 8 the rest. Each channel is gathered from both into its low eight bytes.
      var redLow = Vector128.Create((byte)0, 3, 6, 9, 12, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80);
      var redHigh = Vector128.Create((byte)0x80, 0x80, 0x80, 0x80, 0x80, 7, 10, 13, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80);
      var greenLow = Vector128.Create((byte)1, 4, 7, 10, 13, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80);
      var greenHigh = Vector128.Create((byte)0x80, 0x80, 0x80, 0x80, 0x80, 8, 11, 14, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80);
      var blueLow = Vector128.Create((byte)2, 5, 8, 11, 14, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80);
      var blueHigh = Vector128.Create((byte)0x80, 0x80, 0x80, 0x80, 0x80, 9, 12, 15, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80);

      // The last group must not read past the row: 8 pixels need bytes up to 3i + 24.
      for (; i + 16 <= count; i += 16) {
        _Convert8(ref source, 3 * i, redLow, redHigh, greenLow, greenHigh, blueLow, blueHigh, out var y0, out var cb0, out var cr0);
        _Convert8(ref source, 3 * i + 24, redLow, redHigh, greenLow, greenHigh, blueLow, blueHigh, out var y1, out var cb1, out var cr1);
        _Store16(y0, y1, ref yOut, i);
        _Store16(cb0, cb1, ref cbOut, i);
        _Store16(cr0, cr1, ref crOut, i);
      }
    }

    for (; i < count; ++i) {
      int r = rgb[i * 3];
      int g = rgb[i * 3 + 1];
      int b = rgb[i * 3 + 2];
      y[i] = (byte)Math.Clamp((19595 * r + 38470 * g + 7471 * b + 32768) >> 16, 0, 255);
      cb[i] = (byte)Math.Clamp(128 + ((-11056 * r - 21712 * g + 32768 * b + 32768) >> 16), 0, 255);
      cr[i] = (byte)Math.Clamp(128 + ((32768 * r - 27440 * g - 5328 * b + 32768) >> 16), 0, 255);
    }
  }

  [MethodImpl(MethodImplOptions.AggressiveInlining)]
  private static void _Convert8(
    ref byte source, int offset,
    Vector128<byte> redLow, Vector128<byte> redHigh, Vector128<byte> greenLow, Vector128<byte> greenHigh,
    Vector128<byte> blueLow, Vector128<byte> blueHigh,
    out Vector256<int> y, out Vector256<int> cb, out Vector256<int> cr
  ) {
    var low = Vector128.LoadUnsafe(ref source, (nuint)offset);
    var high = Vector128.LoadUnsafe(ref source, (nuint)(offset + 8));
    var r = Avx2.ConvertToVector256Int32(Ssse3.Shuffle(low, redLow) | Ssse3.Shuffle(high, redHigh));
    var g = Avx2.ConvertToVector256Int32(Ssse3.Shuffle(low, greenLow) | Ssse3.Shuffle(high, greenHigh));
    var b = Avx2.ConvertToVector256Int32(Ssse3.Shuffle(low, blueLow) | Ssse3.Shuffle(high, blueHigh));

    var half = Vector256.Create(32768);
    var neutral = Vector256.Create(128);
    y = Vector256.ShiftRightArithmetic(r * 19595 + g * 38470 + b * 7471 + half, 16);
    cb = neutral + Vector256.ShiftRightArithmetic(b * 32768 - r * 11056 - g * 21712 + half, 16);
    cr = neutral + Vector256.ShiftRightArithmetic(r * 32768 - g * 27440 - b * 5328 + half, 16);
  }

  /// <summary>Saturates sixteen results to bytes (the clamp) and stores them in order.</summary>
  [MethodImpl(MethodImplOptions.AggressiveInlining)]
  private static void _Store16(Vector256<int> first, Vector256<int> second, ref byte target, int offset) {
    var words = Avx2.PackSignedSaturate(first, second);       // lanes: f0-3 s0-3 | f4-7 s4-7
    var bytes = Avx2.PackUnsignedSaturate(words, words);       // lanes: f0-3 s0-3 (x2) | f4-7 s4-7 (x2)
    var ordered = Avx2.PermuteVar8x32(bytes.AsInt32(), Vector256.Create(0, 4, 1, 5, 0, 0, 0, 0)).AsByte();
    ordered.GetLower().StoreUnsafe(ref target, (nuint)offset);
  }

  /// <summary>A quantisation table prepared for the vector quantiser.</summary>
  internal sealed class Divisors {
    public readonly int[] Natural;
    public readonly float[] Scaled = new float[64];
    public readonly int[] Half = new int[64];

    /// <summary>Single-precision division is exact only for the divisors an 8-bit table gives.</summary>
    public readonly bool IsVectorSafe;

    public Divisors(int[] natural) {
      this.Natural = natural;
      var safe = true;
      for (var i = 0; i < 64; ++i) {
        var divisor = natural[i] * JpegQuantizer.ForwardDctScale;
        this.Scaled[i] = divisor;
        this.Half[i] = divisor >> 1;
        safe &= natural[i] is >= 1 and <= 255;
      }

      this.IsVectorSafe = safe;
    }
  }

  /// <summary>Transforms and quantises one 8x8 block of samples into zigzag-ordered coefficients.</summary>
  public static void ForwardDctQuantize(ReadOnlySpan<byte> samples, int stride, Divisors quant, Span<short> zigzag, Span<int> scratch) {
    if (Avx2.IsSupported && quant.IsVectorSafe) {
      _ForwardDctQuantizeAvx2(samples, stride, quant, scratch);
    } else {
      for (var row = 0; row < 8; ++row)
        for (var col = 0; col < 8; ++col)
          scratch[row * 8 + col] = samples[row * stride + col] - 128;

      var block = scratch.ToArray();
      JpegDct.ForwardDct(block);
      for (var i = 0; i < 64; ++i)
        scratch[i] = JpegQuantizer.QuantizeDctOutput(block[i], quant.Natural[i]);
    }

    var order = JpegZigZag.Order;
    for (var k = 0; k < 64; ++k)
      zigzag[k] = (short)scratch[order[k]];
  }

  private static void _ForwardDctQuantizeAvx2(ReadOnlySpan<byte> samples, int stride, Divisors quant, Span<int> output) {
    ref var source = ref MemoryMarshal.GetReference(samples);

    // Pass 1 works along rows, so it wants the columns as vectors: transpose first.
    var (c0, c1, c2, c3, c4, c5, c6, c7) = _Transpose(
      _LoadRow(ref source, 0), _LoadRow(ref source, stride), _LoadRow(ref source, 2 * stride), _LoadRow(ref source, 3 * stride),
      _LoadRow(ref source, 4 * stride), _LoadRow(ref source, 5 * stride), _LoadRow(ref source, 6 * stride), _LoadRow(ref source, 7 * stride));
    _Pass(ref c0, ref c1, ref c2, ref c3, ref c4, ref c5, ref c6, ref c7, isFirst: true);

    // Pass 2 works along columns, so it wants the rows as vectors.
    var (r0, r1, r2, r3, r4, r5, r6, r7) = _Transpose(c0, c1, c2, c3, c4, c5, c6, c7);
    _Pass(ref r0, ref r1, ref r2, ref r3, ref r4, ref r5, ref r6, ref r7, isFirst: false);

    ref var target = ref MemoryMarshal.GetReference(output);
    _Quantize(r0, quant, 0, ref target);
    _Quantize(r1, quant, 1, ref target);
    _Quantize(r2, quant, 2, ref target);
    _Quantize(r3, quant, 3, ref target);
    _Quantize(r4, quant, 4, ref target);
    _Quantize(r5, quant, 5, ref target);
    _Quantize(r6, quant, 6, ref target);
    _Quantize(r7, quant, 7, ref target);
  }

  /// <summary>Eight samples, level-shifted to be centred on zero.</summary>
  [MethodImpl(MethodImplOptions.AggressiveInlining)]
  private static Vector256<int> _LoadRow(ref byte source, int offset)
    => Avx2.ConvertToVector256Int32(
      Vector128.CreateScalarUnsafe(Unsafe.ReadUnaligned<ulong>(ref Unsafe.Add(ref source, offset))).AsByte()) - Vector256.Create(128);

  [MethodImpl(MethodImplOptions.AggressiveInlining)]
  private static void _Quantize(Vector256<int> value, Divisors quant, int row, ref int target) {
    // (|v| + d / 2) / d with the sign put back, as JpegQuantizer.Quantize does it.
    var divisor = Vector256.LoadUnsafe(ref quant.Scaled[0], (nuint)(row * 8));
    var half = Vector256.LoadUnsafe(ref quant.Half[0], (nuint)(row * 8));
    var magnitude = Avx2.Abs(value).AsInt32() + half;
    var quotient = Avx.ConvertToVector256Int32WithTruncation(Avx.Divide(Avx.ConvertToVector256Single(magnitude), divisor));
    Avx2.Sign(quotient, value).StoreUnsafe(ref target, (nuint)(row * 8));
  }

  /// <summary>One pass of libjpeg's jfdctint.c over eight lines at once.</summary>
  [MethodImpl(MethodImplOptions.AggressiveInlining)]
  private static void _Pass(
    ref Vector256<int> d0, ref Vector256<int> d1, ref Vector256<int> d2, ref Vector256<int> d3,
    ref Vector256<int> d4, ref Vector256<int> d5, ref Vector256<int> d6, ref Vector256<int> d7,
    bool isFirst
  ) {
    var tmp0 = d0 + d7;
    var tmp7 = d0 - d7;
    var tmp1 = d1 + d6;
    var tmp6 = d1 - d6;
    var tmp2 = d2 + d5;
    var tmp5 = d2 - d5;
    var tmp3 = d3 + d4;
    var tmp4 = d3 - d4;

    var tmp10 = tmp0 + tmp3;
    var tmp13 = tmp0 - tmp3;
    var tmp11 = tmp1 + tmp2;
    var tmp12 = tmp1 - tmp2;

    var shift = isFirst ? _CONST_BITS - _PASS1_BITS : _CONST_BITS + _PASS1_BITS;
    var round = Vector256.Create(1 << (shift - 1));

    if (isFirst) {
      d0 = Vector256.ShiftLeft(tmp10 + tmp11, _PASS1_BITS);
      d4 = Vector256.ShiftLeft(tmp10 - tmp11, _PASS1_BITS);
    } else {
      var passRound = Vector256.Create(1 << (_PASS1_BITS - 1));
      d0 = Vector256.ShiftRightArithmetic(tmp10 + tmp11 + passRound, _PASS1_BITS);
      d4 = Vector256.ShiftRightArithmetic(tmp10 - tmp11 + passRound, _PASS1_BITS);
    }

    var z1 = (tmp12 + tmp13) * 4433;
    d2 = Vector256.ShiftRightArithmetic(z1 + tmp13 * 6270 + round, shift);
    d6 = Vector256.ShiftRightArithmetic(z1 - tmp12 * 15137 + round, shift);

    var z1o = (tmp4 + tmp7) * -7373;
    var z2o = (tmp5 + tmp6) * -20995;
    var z3 = tmp4 + tmp6;
    var z4 = tmp5 + tmp7;
    var z5 = (z3 + z4) * 9633;
    var z3o = z5 - z3 * 16069;
    var z4o = z5 - z4 * 3196;

    d7 = Vector256.ShiftRightArithmetic(tmp4 * 2446 + z1o + z3o + round, shift);
    d5 = Vector256.ShiftRightArithmetic(tmp5 * 16819 + z2o + z4o + round, shift);
    d3 = Vector256.ShiftRightArithmetic(tmp6 * 25172 + z2o + z3o + round, shift);
    d1 = Vector256.ShiftRightArithmetic(tmp7 * 12299 + z1o + z4o + round, shift);
  }

  [MethodImpl(MethodImplOptions.AggressiveInlining)]
  private static (Vector256<int>, Vector256<int>, Vector256<int>, Vector256<int>, Vector256<int>, Vector256<int>, Vector256<int>, Vector256<int>) _Transpose(
    Vector256<int> r0, Vector256<int> r1, Vector256<int> r2, Vector256<int> r3,
    Vector256<int> r4, Vector256<int> r5, Vector256<int> r6, Vector256<int> r7
  ) {
    var t0 = Avx2.UnpackLow(r0, r1).AsInt64();
    var t1 = Avx2.UnpackHigh(r0, r1).AsInt64();
    var t2 = Avx2.UnpackLow(r2, r3).AsInt64();
    var t3 = Avx2.UnpackHigh(r2, r3).AsInt64();
    var t4 = Avx2.UnpackLow(r4, r5).AsInt64();
    var t5 = Avx2.UnpackHigh(r4, r5).AsInt64();
    var t6 = Avx2.UnpackLow(r6, r7).AsInt64();
    var t7 = Avx2.UnpackHigh(r6, r7).AsInt64();

    var u0 = Avx2.UnpackLow(t0, t2).AsInt32();
    var u1 = Avx2.UnpackHigh(t0, t2).AsInt32();
    var u2 = Avx2.UnpackLow(t1, t3).AsInt32();
    var u3 = Avx2.UnpackHigh(t1, t3).AsInt32();
    var u4 = Avx2.UnpackLow(t4, t6).AsInt32();
    var u5 = Avx2.UnpackHigh(t4, t6).AsInt32();
    var u6 = Avx2.UnpackLow(t5, t7).AsInt32();
    var u7 = Avx2.UnpackHigh(t5, t7).AsInt32();

    return (
      Avx2.Permute2x128(u0, u4, 0x20), Avx2.Permute2x128(u1, u5, 0x20),
      Avx2.Permute2x128(u2, u6, 0x20), Avx2.Permute2x128(u3, u7, 0x20),
      Avx2.Permute2x128(u0, u4, 0x31), Avx2.Permute2x128(u1, u5, 0x31),
      Avx2.Permute2x128(u2, u6, 0x31), Avx2.Permute2x128(u3, u7, 0x31));
  }
}
