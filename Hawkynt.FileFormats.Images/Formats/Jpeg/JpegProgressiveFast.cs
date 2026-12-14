using System;
using System.Runtime.CompilerServices;

namespace FileFormat.Jpeg;

/// <summary>The scans of a progressive file without restart markers, decoded in tight loops over the unstuffed stream.</summary>
/// <remarks>
/// <para>
/// <see cref="JpegProgressiveDecoder"/> reads its scans a bit at a time through the general reader,
/// with a delegate call and a block lookup per block. Most of a progressive file is refinement scans
/// that take one bit per coefficient, so that overhead was most of the time a large progressive
/// photograph took to decode — the DC refinement of a 24-megapixel picture, one bit a block, took a
/// fifth of a second.
/// </para>
/// <para>
/// These are the same four decoders step for step: the same symbols, the same order of the bits
/// after them, the same treatment of a stream that runs out (a symbol read there is 0 and takes no
/// bits; a bit read there is 0). They only take scans without restart markers, where nothing depends
/// on how far the reader has read ahead; a scan with restarts, or with anything else they do not
/// handle, is left to <see cref="JpegProgressiveDecoder"/>, which <see cref="TryDecodeScan"/> says by
/// returning false before it has written anything.
/// </para>
/// </remarks>
internal static class JpegProgressiveFast {

  public static bool TryDecodeScan(
    byte[] data,
    int entropyStart,
    JpegFrameHeader frame,
    JpegScanHeader scan,
    JpegHuffmanTable[] dcTables,
    JpegHuffmanTable[] acTables,
    JpegComponentData[] componentData,
    int restartInterval
  ) {
    if (restartInterval != 0 || entropyStart >= data.Length || scan.Components.Length == 0)
      return false;

    var isDc = scan.SpectralStart == 0;
    var isFirst = scan.SuccessiveApproxHigh == 0;
    if (!isDc && scan.Components.Length != 1)
      return false;

    var maxH = 1;
    var maxV = 1;
    foreach (var comp in frame.Components) {
      maxH = Math.Max(maxH, comp.HSamplingFactor);
      maxV = Math.Max(maxV, comp.VSamplingFactor);
    }

    if (isDc)
      return _Dc(data, entropyStart, frame, scan, dcTables, componentData, isFirst, maxH, maxV);

    var index = _Find(frame, scan.Components[0].ComponentId);
    if (index < 0)
      return false;

    var store = componentData[index];
    var acId = scan.Components[0].AcTableId;
    if (store.CoefficientsPerBlock != 64 || acId >= acTables.Length || acTables[acId]?.LookupTable == null)
      return false;

    var comp0 = frame.Components[index];
    var cols = Math.Min((frame.Width * comp0.HSamplingFactor + maxH * 8 - 1) / (maxH * 8), store.WidthInBlocks);
    var rows = Math.Min((frame.Height * comp0.VSamplingFactor + maxV * 8 - 1) / (maxV * 8), store.HeightInBlocks);
    var (clean, realBits) = JpegEntropyStream.Unstuff(data, entropyStart);
    var stream = new JpegEntropyStream(clean, realBits);
    var table = JpegSymbolTable.For(acTables[acId]);
    if (isFirst)
      _AcFirst(stream, table, store, cols, rows, scan.SpectralStart, scan.SpectralEnd, scan.SuccessiveApproxLow);
    else
      _AcRefine(stream, table, store, cols, rows, scan.SpectralStart, scan.SpectralEnd, scan.SuccessiveApproxLow);

    return true;
  }

  // ============================================================================================
  // DC
  // ============================================================================================

  private static bool _Dc(byte[] data, int entropyStart, JpegFrameHeader frame, JpegScanHeader scan, JpegHuffmanTable[] dcTables, JpegComponentData[] componentData, bool isFirst, int maxH, int maxV) {
    // The blocks in the order the scan carries them: per MCU, each component's H by V blocks.
    var parts = new System.Collections.Generic.List<(int Component, int H, int V, int X, int Y, JpegSymbolTable? Table)>();
    int columns, rows;
    var interleaved = scan.Components.Length > 1;
    if (interleaved) {
      columns = (frame.Width + maxH * 8 - 1) / (maxH * 8);
      rows = (frame.Height + maxV * 8 - 1) / (maxV * 8);
    } else {
      var only = _Find(frame, scan.Components[0].ComponentId);
      if (only < 0)
        return false;

      columns = (frame.Width * frame.Components[only].HSamplingFactor + maxH * 8 - 1) / (maxH * 8);
      rows = (frame.Height * frame.Components[only].VSamplingFactor + maxV * 8 - 1) / (maxV * 8);
    }

    foreach (var (id, dcId, _) in scan.Components) {
      var index = _Find(frame, id);
      if (index < 0)
        continue;

      JpegSymbolTable? table = null;
      if (isFirst) {
        if (dcId >= dcTables.Length || dcTables[dcId]?.LookupTable == null)
          return false;

        // A category past 15 is read the general reader's way.
        foreach (var value in dcTables[dcId].Values)
          if (value > 15)
            return false;

        table = JpegSymbolTable.For(dcTables[dcId]);
      }

      var comp = frame.Components[index];
      var (h, v) = interleaved ? (comp.HSamplingFactor, comp.VSamplingFactor) : (1, 1);

      // A block outside the store makes the general decoder throw; that is left to it.
      if (columns * h > componentData[index].WidthInBlocks || rows * v > componentData[index].HeightInBlocks)
        return false;

      for (var y = 0; y < v; ++y)
        for (var x = 0; x < h; ++x)
          parts.Add((index, h, v, x, y, table));
    }

    var (clean, realBits) = JpegEntropyStream.Unstuff(data, entropyStart);
    var end = realBits;
    var cursor = new JpegCursor(0);
    var al = scan.SuccessiveApproxLow;
    var predictions = new int[componentData.Length];
    for (var row = 0; row < rows; ++row)
      for (var column = 0; column < columns; ++column)
        foreach (var (index, h, v, x, y, table) in parts) {
          var store = componentData[index];
          var offset = ((row * v + y) * store.WidthInBlocks + column * h + x) * store.CoefficientsPerBlock;
          cursor.Fill(clean);
          if (isFirst) {
            var difference = 0;
            if (cursor.Position < end) {
              var entry = JpegSymbolTable.Decode(cursor, table!);
              var category = (entry >> 5) & 0xFF;
              cursor.Skip(entry & 31);
              if (category != 0) {
                var value = cursor.Peek(category);
                cursor.Skip(category);
                difference = value < 1 << (category - 1) ? value + (-1 << category) + 1 : value;
              }
            }

            predictions[index] += difference;
            store.Coefficients[offset] = (short)(predictions[index] << al);
          } else {
            var bit = cursor.Peek(1);
            cursor.Skip(1);
            store.Coefficients[offset] |= (short)(bit << al);
          }
        }

    return true;
  }

  // ============================================================================================
  // AC
  // ============================================================================================

  /// <summary>A symbol: the reader's 0 at the end of the data, otherwise through the table.</summary>
  [MethodImpl(MethodImplOptions.AggressiveInlining)]
  private static int _Symbol(ref JpegCursor cursor, JpegEntropyStream stream, JpegSymbolTable table) {
    cursor.Fill(stream.Clean);
    if (cursor.Position >= stream.RealBits)
      return 0;

    var entry = JpegSymbolTable.Decode(cursor, table);
    cursor.Skip(entry & 31);
    return (entry >> 5) & 0xFF;
  }

  [MethodImpl(MethodImplOptions.AggressiveInlining)]
  private static int _Bits(ref JpegCursor cursor, byte[] clean, int count) {
    if (count == 0)
      return 0;

    cursor.Fill(clean);
    var value = cursor.Peek(count);
    cursor.Skip(count);
    return value;
  }

  private static void _AcFirst(JpegEntropyStream stream, JpegSymbolTable table, JpegComponentData store, int cols, int rows, int ss, int se, int al) {
    var clean = stream.Clean;
    var coefficients = store.Coefficients;
    var cursor = new JpegCursor(0);
    var eobRun = 0;
    for (var by = 0; by < rows; ++by)
      for (var bx = 0; bx < cols; ++bx) {
        if (eobRun > 0) {
          --eobRun;
          continue;
        }

        var coef = coefficients.AsSpan((by * store.WidthInBlocks + bx) * 64, 64);
        for (var k = ss; k <= se;) {
          var rs = _Symbol(ref cursor, stream, table);
          var r = rs >> 4;
          var s = rs & 0x0F;
          if (s == 0) {
            if (r < 15) {
              eobRun = (1 << r) - 1;
              if (r > 0)
                eobRun += _Bits(ref cursor, clean, r);
              break;
            }

            k += 16;
            continue;
          }

          k += r;
          if (k > se)
            break;

          var value = _Bits(ref cursor, clean, s);
          if (value < 1 << (s - 1))
            value += (-1 << s) + 1;

          coef[k] = (short)(value << al);
          ++k;
        }
      }
  }

  [MethodImpl(MethodImplOptions.AggressiveInlining)]
  private static void _Correct(ref JpegCursor cursor, byte[] clean, ref short coefficient, int p1, int m1) {
    if (_Bits(ref cursor, clean, 1) != 0 && (coefficient & p1) == 0)
      coefficient += (short)(coefficient > 0 ? p1 : m1);
  }

  /// <summary>
  /// Reads a correction bit for every non-zero coefficient from <paramref name="from"/> to
  /// <paramref name="to"/>, in order, as walking them one by one does.
  /// </summary>
  /// <remarks>
  /// Most blocks of a refinement scan lie in an end-of-band run, where nothing but these bits is
  /// read. Finding the non-zero coefficients with one comparison of the whole block, and taking their
  /// bits up to twenty-four at a time, spares the walk over all 63.
  /// </remarks>
  private static void _CorrectAll(ref JpegCursor cursor, byte[] clean, Span<short> coef, int from, int to, int p1, int m1) {
    if (from > to)
      return;

    ref var first = ref System.Runtime.InteropServices.MemoryMarshal.GetReference(coef);
    var zero = System.Runtime.Intrinsics.Vector256<short>.Zero;
    ulong isZero =
      System.Runtime.Intrinsics.Vector256.ExtractMostSignificantBits(System.Runtime.Intrinsics.Vector256.Equals(System.Runtime.Intrinsics.Vector256.LoadUnsafe(ref first, 0), zero))
      | (ulong)System.Runtime.Intrinsics.Vector256.ExtractMostSignificantBits(System.Runtime.Intrinsics.Vector256.Equals(System.Runtime.Intrinsics.Vector256.LoadUnsafe(ref first, 16), zero)) << 16
      | (ulong)System.Runtime.Intrinsics.Vector256.ExtractMostSignificantBits(System.Runtime.Intrinsics.Vector256.Equals(System.Runtime.Intrinsics.Vector256.LoadUnsafe(ref first, 32), zero)) << 32
      | (ulong)System.Runtime.Intrinsics.Vector256.ExtractMostSignificantBits(System.Runtime.Intrinsics.Vector256.Equals(System.Runtime.Intrinsics.Vector256.LoadUnsafe(ref first, 48), zero)) << 48;
    var band = (to == 63 ? ulong.MaxValue : (1UL << (to + 1)) - 1) & ~((1UL << from) - 1);
    var nonZero = ~isZero & band;
    while (nonZero != 0) {
      var count = Math.Min(System.Numerics.BitOperations.PopCount(nonZero), 24);
      var bits = _Bits(ref cursor, clean, count);
      for (var i = count - 1; i >= 0; --i) {
        var k = System.Numerics.BitOperations.TrailingZeroCount(nonZero);
        nonZero &= nonZero - 1;
        ref var coefficient = ref coef[k];
        if ((bits >> i & 1) != 0 && (coefficient & p1) == 0)
          coefficient += (short)(coefficient > 0 ? p1 : m1);
      }
    }
  }

  private static void _AcRefine(JpegEntropyStream stream, JpegSymbolTable table, JpegComponentData store, int cols, int rows, int ss, int se, int al) {
    var clean = stream.Clean;
    var coefficients = store.Coefficients;
    var cursor = new JpegCursor(0);
    var p1 = 1 << al;
    var m1 = -1 << al;
    var eobRun = 0;
    for (var by = 0; by < rows; ++by)
      for (var bx = 0; bx < cols; ++bx) {
        var coef = coefficients.AsSpan((by * store.WidthInBlocks + bx) * 64, 64);
        if (eobRun > 0) {
          _CorrectAll(ref cursor, clean, coef, ss, se, p1, m1);
          --eobRun;
          continue;
        }

        var k2 = ss;
        while (k2 <= se) {
          var rs = _Symbol(ref cursor, stream, table);
          var r = rs >> 4;
          var s = rs & 0x0F;
          if (s == 0) {
            if (r < 15) {
              eobRun = (1 << r) - 1;
              if (r > 0)
                eobRun += _Bits(ref cursor, clean, r);

              _CorrectAll(ref cursor, clean, coef, k2, se, p1, m1);
              break;
            }

            for (var i = 0; i < 16 && k2 <= se;) {
              if (coef[k2] != 0)
                _Correct(ref cursor, clean, ref coef[k2], p1, m1);
              else
                ++i;

              ++k2;
            }

            continue;
          }

          var sign = _Bits(ref cursor, clean, 1);
          var target = r;
          var placed = false;
          while (k2 <= se) {
            if (coef[k2] != 0)
              _Correct(ref cursor, clean, ref coef[k2], p1, m1);
            else {
              if (target == 0) {
                placed = true;
                break;
              }

              --target;
            }

            ++k2;
          }

          if (!placed)
            break;

          coef[k2] = (short)(sign != 0 ? p1 : m1);
          ++k2;
        }
      }
  }

  private static int _Find(JpegFrameHeader frame, byte id) {
    for (var i = 0; i < frame.Components.Length; ++i)
      if (frame.Components[i].Id == id)
        return i;

    return -1;
  }
}
