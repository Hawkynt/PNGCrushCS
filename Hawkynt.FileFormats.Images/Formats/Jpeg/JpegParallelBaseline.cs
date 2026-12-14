using System;
using System.Buffers;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;

namespace FileFormat.Jpeg;

/// <summary>Entropy-decodes a sequential scan on several threads, though nothing in the stream says where a block starts.</summary>
/// <remarks>
/// <para>
/// A sequential JPEG without restart markers is one Huffman-coded stream from the first block to the
/// last, and reading it is most of the time a decode takes. The stream is cut into chunks anyway and
/// each chunk decoded from its first bit as though a block started there. That guess is almost always
/// wrong, but Huffman codes resynchronise: a decoder started at the wrong bit falls into step with the
/// true one within a few hundred bits, after which the two read the same blocks from the same bits
/// (Klein and Wiseman, "Parallel Huffman decoding with applications to JPEG files", 2003; Weißenberger
/// and Schmidt, "Massively parallel Huffman decoding on GPUs", 2018).
/// </para>
/// <para>
/// So the work runs in three steps. Each chunk is decoded speculatively, noting where every block
/// ended — the bit position and which block of the MCU comes next. Then each chunk's decoder carries
/// on into the next chunk until it reaches one of the places noted there: from that place on the
/// next chunk's speculative decode is the true one. The first chunk starts where the stream does, so
/// by induction every chunk's true start, and the number of the block there, is known. Finally the
/// chunks are decoded again from those starts, in parallel, into the coefficient store, the DC
/// coefficients as differences; one pass in stream order adds those up.
/// </para>
/// <para>
/// The result is the sequential decoder's, bit for bit: the stream is first copied out of its byte
/// stuffing exactly as <see cref="JpegBitReader"/> reads it, the symbol tables are built by replaying
/// that reader's own lookup and code-limit search, and data running out is treated as it does it —
/// zero bits from there on, every symbol read past the end being 0. Whatever this does not handle —
/// restart intervals, a DC category beyond 15, blocks a scan leaves out, a chunk that never falls into
/// step — is left to the sequential decoder, which <see cref="TryDecode"/> says by returning false
/// before it has written anything.
/// </para>
/// </remarks>
internal static class JpegParallelBaseline {

  /// <summary>The smallest chunk worth a thread of its own.</summary>
  private const int _MIN_CHUNK_BYTES = 128 * 1024;

  /// <summary>Entropy-decodes a sequential scan in parallel; false, having written nothing, where it leaves the scan to the sequential decoder.</summary>
  public static bool TryDecode(
    byte[] data,
    int entropyStart,
    JpegFrameHeader frame,
    JpegScanHeader scan,
    JpegHuffmanTable[] dcTables,
    JpegHuffmanTable[] acTables,
    JpegComponentData[] componentData,
    int restartInterval
  ) {
    if (restartInterval != 0 || entropyStart >= data.Length)
      return false;

    var layout = _Layout.Of(frame, scan, dcTables, acTables, componentData);
    if (layout == null || !JpegParallel.Spread(layout.Blocks * 64))
      return false;

    var (clean, realBits) = JpegEntropyStream.Unstuff(data, entropyStart);
    var chunks = (int)Math.Min(Environment.ProcessorCount * 2L, realBits / 8 / _MIN_CHUNK_BYTES);
    if (chunks < 2)
      return false;

    var stream = new JpegEntropyStream(clean, realBits);
    var starts = new long[chunks + 1];
    for (var c = 0; c <= chunks; ++c)
      starts[c] = realBits * c / chunks;

    // 1. Every chunk decoded from its first bit, noting each block boundary and recording each block.
    var noted = new List<long>[chunks];
    var recordAt = new List<int>[chunks];
    var records = new _Record[chunks];
    var ends = new (long Key, long Blocks)[chunks];
    Parallel.For(0, chunks, c => {
      var states = new List<long>(1024);
      var at = new List<int>(1024);
      var record = new _Record((int)((starts[c + 1] - starts[c]) / 4) + 1024);
      var cursor = new JpegCursor(starts[c]);
      var block = 0;
      long count = 0;
      states.Add(_Key(cursor.Position, block));
      while (cursor.Position < starts[c + 1] && count <= layout.Blocks) {
        at.Add(record.Length);
        _Block(ref cursor, stream, layout, block, record);
        block = block + 1 == layout.PerMcu ? 0 : block + 1;
        ++count;
        states.Add(_Key(cursor.Position, block));
      }

      at.Add(record.Length);
      noted[c] = states;
      recordAt[c] = at;
      records[c] = record;
      ends[c] = (_Key(cursor.Position, block), count);
    });

    // 2. Each chunk's decoder carried on into the next until it falls into step with it there.
    var joins = new (int Noted, long Extra)[chunks - 1];
    var overflows = new _Record[chunks];
    var lost = false;
    Parallel.For(0, chunks - 1, c => {
      var overflow = overflows[c] = new _Record(4096);
      var states = noted[c + 1];
      var limit = starts[c + 2];
      var key = ends[c].Key;
      var cursor = new JpegCursor(key >> 4);
      var block = (int)(key & 15);
      var at = 0;
      long extra = 0;
      while (true) {
        while (at < states.Count && states[at] < key)
          ++at;

        if (at < states.Count && states[at] == key) {
          joins[c] = (at, extra);
          return;
        }

        if (at >= states.Count || cursor.Position >= limit || cursor.Position >= realBits || extra > layout.Blocks) {
          lost = true;
          return;
        }

        _Block(ref cursor, stream, layout, block, overflow);
        block = block + 1 == layout.PerMcu ? 0 : block + 1;
        ++extra;
        key = _Key(cursor.Position, block);
      }
    });

    if (lost) {
      _ReturnAll(records, overflows);
      return false;
    }

    // Where each chunk's share of the true decode starts: the block noted there and the number of that block in the scan.
    var firstNoted = new int[chunks];
    var firstBlock = new long[chunks + 1];
    var trueEnd = ends[0].Blocks;
    for (var c = 1; c < chunks; ++c) {
      var (index, extra) = joins[c - 1];
      firstNoted[c] = index;
      firstBlock[c] = trueEnd + extra;
      trueEnd = firstBlock[c] + (ends[c].Blocks - index);
    }

    firstBlock[chunks] = layout.Blocks;
    for (var c = 1; c <= chunks; ++c)
      firstBlock[c] = Math.Clamp(firstBlock[c], firstBlock[c - 1], layout.Blocks);

    // 3. Each chunk's share put in the store: its own blocks from where the true decode joined it, then
    //    the ones its decoder read on the way into the next chunk. Past the end of the last chunk the
    //    data has run out, and every block left is empty.
    Parallel.For(0, chunks, c => {
      var n = firstBlock[c];
      var to = firstBlock[c + 1];
      if (n >= to)
        return;

      var block = (int)(n % layout.PerMcu);
      var place = layout.Locate(n);
      void Put(_Record record, int at, int count) {
        var data = record.Data;
        for (var i = 0; i < count && n < to; ++i, ++n) {
          var store = layout.Store[block];
          var offset = place.Offset(layout, block);
          store[offset] = data[at];
          var values = data[at + 1];
          at += 2;
          for (var v = 0; v < values; ++v, at += 2)
            store[offset + data[at]] = data[at + 1];

          block = block + 1 == layout.PerMcu ? 0 : block + 1;
          place = layout.Next(place, block);
        }
      }

      var own = recordAt[c];
      var first = firstNoted[c];
      Put(records[c], own[first], (int)(ends[c].Blocks - first));
      if (c < chunks - 1)
        Put(overflows[c], 0, (int)joins[c].Extra);

      for (; n < to; ++n) {
        layout.Store[block][place.Offset(layout, block)] = 0;
        block = block + 1 == layout.PerMcu ? 0 : block + 1;
        place = layout.Next(place, block);
      }
    });

    _ReturnAll(records, overflows);

    // The DC differences added up in stream order, per component, the way the sequential decoder does.
    var predictions = new int[componentData.Length];
    var where = layout.Locate(0);
    for (long n = 0, b = 0; n < layout.Blocks; ++n) {
      var component = layout.Component[b];
      var store = layout.Store[b];
      var offset = where.Offset(layout, (int)b);
      predictions[component] += store[offset];
      store[offset] = (short)predictions[component];
      b = b + 1 == layout.PerMcu ? 0 : b + 1;
      where = layout.Next(where, (int)b);
    }

    return true;
  }

  private static void _ReturnAll(_Record?[] records, _Record?[] overflows) {
    foreach (var record in records)
      record?.Return();
    foreach (var record in overflows)
      record?.Return();
  }

  [MethodImpl(MethodImplOptions.AggressiveInlining)]
  private static long _Key(long position, int block) => position << 4 | (uint)block;

  // ============================================================================================
  // Blocks
  // ============================================================================================

  /// <summary>Decodes one block at the cursor, writing it at <paramref name="place"/> when <paramref name="write"/> is set: the DC coefficient as its difference.</summary>
  /// <summary>Decodes one block at the cursor and records it: its DC difference, how many AC values follow, and each as its position and value.</summary>
  private static void _Block(ref JpegCursor cursor, JpegEntropyStream stream, _Layout layout, int block, _Record record) {
    var clean = stream.Clean;
    var end = stream.RealBits;
    var dcDifference = 0;

    // DC: a category, then that many bits.
    cursor.Fill(clean);
    if (cursor.Position < end) {
      var entry = JpegSymbolTable.Decode(cursor, layout.Dc[block]);
      var length = entry & 31;
      var category = (entry >> 5) & 0xFF;
      if ((entry & 1 << 13) != 0) {
        cursor.Skip(length + category);
        dcDifference = entry >> 16;
      } else {
        cursor.Skip(length);
        if (category != 0) {
          var value = cursor.Peek(category);
          cursor.Skip(category);
          dcDifference = value < 1 << (category - 1) ? value + (-1 << category) + 1 : value;
        }
      }
    }

    // Room for the DC difference, the count and 63 values at most.
    var data = record.Reserve(2 + 2 * 63);
    var start = record.Length;
    var at = start + 2;
    data[start] = (short)dcDifference;

    // AC: run and size symbols, each followed by the size's bits, until the end of block. A component
    // kept as DC only reads past its AC values without recording them.
    var ac = layout.Ac[block];
    var keep = layout.PerBlock[block] == 64;
    for (var k = 1; k <= 63;) {
      cursor.Fill(clean);
      if (cursor.Position >= end)
        break;

      var entry = JpegSymbolTable.Decode(cursor, ac);
      var length = entry & 31;
      var rs = (entry >> 5) & 0xFF;
      var run = rs >> 4;
      var size = rs & 15;
      if (size == 0) {
        cursor.Skip(length);
        if (run != 15)
          break;

        k += 16;
        continue;
      }

      k += run;
      if (k > 63) {
        cursor.Skip(length);
        break;
      }

      int value;
      if ((entry & 1 << 13) != 0) {
        cursor.Skip(length + size);
        value = entry >> 16;
      } else {
        cursor.Skip(length);
        value = cursor.Peek(size);
        cursor.Skip(size);
        if (value < 1 << (size - 1))
          value += (-1 << size) + 1;
      }

      if (keep) {
        data[at] = (short)k;
        data[at + 1] = (short)value;
        at += 2;
      }

      ++k;
    }

    data[start + 1] = (short)((at - start - 2) / 2);
    record.Length = at;
  }

  /// <summary>Decoded blocks, one after another, as <see cref="_Block"/> records them.</summary>
  /// <remarks>
  /// Tens of megabytes for a camera picture, needed only until the blocks are in the store; rented
  /// from the shared pool rather than allocated, so a viewer decoding one picture after another does
  /// not hand the collector that much on every one.
  /// </remarks>
  private sealed class _Record(int capacity) {
    public short[] Data = ArrayPool<short>.Shared.Rent(capacity);
    public int Length;

    public void Return() {
      ArrayPool<short>.Shared.Return(this.Data);
      this.Data = [];
    }

    /// <summary>The buffer, with room for <paramref name="count"/> more values after <see cref="Length"/>.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public short[] Reserve(int count) {
      if (this.Length + count > this.Data.Length) {
        var grown = ArrayPool<short>.Shared.Rent(Math.Max(this.Data.Length * 3 / 2, this.Length + count));
        Array.Copy(this.Data, grown, this.Length);
        ArrayPool<short>.Shared.Return(this.Data);
        this.Data = grown;
      }

      return this.Data;
    }
  }

  // ============================================================================================
  // Where blocks go
  // ============================================================================================

  /// <summary>Which block of the store the decode is at: the MCU's column and row, or the block's for a scan of one component.</summary>
  private readonly record struct _Place(int Column, int Row) {
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public int Offset(_Layout layout, int block)
      => ((this.Row * layout.V[block] + layout.Y[block]) * layout.Width[block] + this.Column * layout.H[block] + layout.X[block]) * layout.PerBlock[block];
  }

  /// <summary>The blocks of an MCU, what decodes them and where they go.</summary>
  private sealed class _Layout {
    public int PerMcu;
    public long Blocks;
    public int Columns;
    public int[] Component = [];
    public int[] H = [], V = [], X = [], Y = [], Width = [], PerBlock = [];
    public short[][] Store = [];
    public JpegSymbolTable[] Dc = [], Ac = [];

    /// <summary>The layout of a scan this decoder takes, or <c>null</c> for one it leaves to the sequential decoder.</summary>
    public static _Layout? Of(JpegFrameHeader frame, JpegScanHeader scan, JpegHuffmanTable[] dcTables, JpegHuffmanTable[] acTables, JpegComponentData[] componentData) {
      var maxH = 1;
      var maxV = 1;
      foreach (var comp in frame.Components) {
        maxH = Math.Max(maxH, comp.HSamplingFactor);
        maxV = Math.Max(maxV, comp.VSamplingFactor);
      }

      var parts = new List<(int Component, int H, int V, int X, int Y)>();
      int columns, rows;
      if (scan.Components.Length == 1) {
        var index = _Find(frame, scan.Components[0].ComponentId);
        if (index < 0)
          return null;

        var comp = frame.Components[index];
        var data = componentData[index];
        var compWidth = (frame.Width * comp.HSamplingFactor + maxH - 1) / maxH;
        var compHeight = (frame.Height * comp.VSamplingFactor + maxV - 1) / maxV;
        columns = Math.Min((compWidth + 7) / 8, data.WidthInBlocks);
        rows = Math.Min((compHeight + 7) / 8, data.HeightInBlocks);
        parts.Add((index, 1, 1, 0, 0));
      } else {
        columns = (frame.Width + maxH * 8 - 1) / (maxH * 8);
        rows = (frame.Height + maxV * 8 - 1) / (maxV * 8);
        foreach (var scanComp in scan.Components) {
          var index = _Find(frame, scanComp.ComponentId);
          if (index < 0)
            return null;

          var comp = frame.Components[index];

          // The sequential decoder leaves out blocks past the store; every store here holds the whole grid.
          if (columns * comp.HSamplingFactor > componentData[index].WidthInBlocks || rows * comp.VSamplingFactor > componentData[index].HeightInBlocks)
            return null;

          for (var v = 0; v < comp.VSamplingFactor; ++v)
            for (var h = 0; h < comp.HSamplingFactor; ++h)
              parts.Add((index, comp.HSamplingFactor, comp.VSamplingFactor, h, v));
        }
      }

      if (parts.Count is 0 or > 15 || columns <= 0 || rows <= 0)
        return null;

      var layout = new _Layout {
        PerMcu = parts.Count,
        Blocks = (long)columns * rows * parts.Count,
        Columns = columns,
        Component = new int[parts.Count],
        H = new int[parts.Count], V = new int[parts.Count], X = new int[parts.Count], Y = new int[parts.Count],
        Width = new int[parts.Count], PerBlock = new int[parts.Count],
        Store = new short[parts.Count][],
        Dc = new JpegSymbolTable[parts.Count], Ac = new JpegSymbolTable[parts.Count],
      };

      for (var b = 0; b < parts.Count; ++b) {
        var (index, h, v, x, y) = parts[b];
        var scanComp = Array.Find(scan.Components, s => s.ComponentId == frame.Components[index].Id);
        var dc = scanComp.DcTableId < dcTables.Length ? dcTables[scanComp.DcTableId] : null;
        var ac = scanComp.AcTableId < acTables.Length ? acTables[scanComp.AcTableId] : null;
        if (dc?.LookupTable == null || ac?.LookupTable == null)
          return null;

        // A DC category past 15 would not fit a difference in the store; the sequential decoder reads those its own way.
        foreach (var value in dc.Values)
          if (value > 15)
            return null;

        var data = componentData[index];
        layout.Component[b] = index;
        layout.H[b] = h;
        layout.V[b] = v;
        layout.X[b] = x;
        layout.Y[b] = y;
        layout.Width[b] = data.WidthInBlocks;
        layout.PerBlock[b] = data.CoefficientsPerBlock;
        layout.Store[b] = data.Coefficients;
        layout.Dc[b] = JpegSymbolTable.For(dc);
        layout.Ac[b] = JpegSymbolTable.For(ac);
      }

      return layout;
    }

    /// <summary>The place of block <paramref name="n"/> of the scan.</summary>
    public _Place Locate(long n) {
      var unit = n / this.PerMcu;
      return new((int)(unit % this.Columns), (int)(unit / this.Columns));
    }

    /// <summary>The place after the one given, now that the next block is <paramref name="nextBlock"/>.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public _Place Next(_Place place, int nextBlock) {
      if (nextBlock != 0)
        return place;

      return place.Column + 1 == this.Columns ? new(0, place.Row + 1) : place with { Column = place.Column + 1 };
    }

    private static int _Find(JpegFrameHeader frame, byte id) {
      for (var i = 0; i < frame.Components.Length; ++i)
        if (frame.Components[i].Id == id)
          return i;

      return -1;
    }
  }
}
