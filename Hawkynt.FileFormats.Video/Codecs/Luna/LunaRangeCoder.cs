using System;
using System.Buffers.Binary;
using System.IO;

namespace FileFormat.Codecs;

/// <summary>
/// The static-model range coder of the Luna Lossless Video Codec: a table of the frame's own symbol
/// counts, then one range-coded body over sixteen-bit symbols.
/// </summary>
/// <remarks>
/// Layout and arithmetic are those written down in <c>luna-codec-spec.md</c>; the comments here say
/// only what the code cannot. Both directions keep the reference's one irregularity: a run of
/// <c>0xFF</c> bytes still pending when the body ends is never written, and the reader supplies zeros
/// for every byte past the end of the packet.
/// </remarks>
internal static class LunaRangeCoder {

  private const uint _INITIAL_RANGE = 0x80000000u;
  private const uint _NORMALISE_BELOW = 1u << 24;
  private const int _ENTRY_SIZE = 12;
  private const int _MAX_SYMBOLS = 65536;

  /// <summary>Codes <paramref name="symbols"/> into one packet: count table, then body.</summary>
  public static byte[] Encode(ReadOnlySpan<ushort> symbols) {
    if (symbols.IsEmpty)
      throw new ArgumentException("A Luna frame codes at least one sample.", nameof(symbols));

    var counts = new uint[_MAX_SYMBOLS];
    foreach (var symbol in symbols)
      ++counts[symbol];

    var starts = new uint[_MAX_SYMBOLS];
    var distinct = 0;
    var running = 0u;
    for (var symbol = 0; symbol < _MAX_SYMBOLS; ++symbol) {
      if (counts[symbol] == 0)
        continue;

      starts[symbol] = running;
      running += counts[symbol];
      ++distinct;
    }

    // The table is plain bytes. The reference routes it through the same carry-aware byte writer
    // as the body, which only reorders nothing: its last byte, the top byte of a count, is never
    // 0xFF for any frame the sample limit admits.
    using var output = new MemoryStream(4 + distinct * _ENTRY_SIZE + symbols.Length / 2);
    Span<byte> word = stackalloc byte[4];
    BinaryPrimitives.WriteInt32LittleEndian(word, distinct);
    output.Write(word);
    for (var symbol = 0; symbol < _MAX_SYMBOLS; ++symbol) {
      if (counts[symbol] == 0)
        continue;

      BinaryPrimitives.WriteUInt32LittleEndian(word, (uint)symbol);
      output.Write(word);
      BinaryPrimitives.WriteUInt32LittleEndian(word, starts[symbol]);
      output.Write(word);
      BinaryPrimitives.WriteUInt32LittleEndian(word, counts[symbol]);
      output.Write(word);
    }

    var total = (uint)symbols.Length;
    var writer = new _ByteWriter(output);
    var low = 0u;
    var range = _INITIAL_RANGE;
    foreach (var symbol in symbols) {
      var step = range / total;
      var before = low;
      low += starts[symbol] * step;
      range = counts[symbol] * step;
      if (low < before)
        writer.Carry();

      while (range < _NORMALISE_BELOW) {
        writer.Put((byte)(low >> 24));
        low <<= 8;
        range <<= 8;
      }
    }

    for (var i = 0; i < 4; ++i) {
      writer.Put((byte)(low >> 24));
      low <<= 8;
    }

    writer.Finish();
    return output.ToArray();
  }

  /// <summary>
  /// Decodes exactly <c>symbols.Length</c> symbols from <paramref name="packet"/>, refusing a table
  /// that does not describe that many.
  /// </summary>
  public static void Decode(ReadOnlySpan<byte> packet, Span<ushort> symbols) {
    if (packet.Length < 4)
      throw new InvalidDataException($"A Luna packet of {packet.Length} byte(s) is shorter than its symbol count.");

    var distinct = BinaryPrimitives.ReadUInt32LittleEndian(packet);
    if (distinct is 0 or > _MAX_SYMBOLS)
      throw new InvalidDataException($"A Luna packet states {distinct} distinct symbols; 1 to {_MAX_SYMBOLS} are possible.");

    var tableEnd = 4L + distinct * _ENTRY_SIZE;
    if (tableEnd > packet.Length)
      throw new InvalidDataException(
        $"A Luna packet of {packet.Length} byte(s) cannot hold the {distinct}-entry symbol table it states ({tableEnd} bytes).");

    var count = (int)distinct;
    var values = new ushort[count];
    var starts = new uint[count];
    var counts = new uint[count];
    var running = 0ul;
    var previous = -1L;
    for (var i = 0; i < count; ++i) {
      var entry = packet.Slice(4 + i * _ENTRY_SIZE, _ENTRY_SIZE);
      var symbol = BinaryPrimitives.ReadUInt32LittleEndian(entry);
      var start = BinaryPrimitives.ReadUInt32LittleEndian(entry[4..]);
      var occurrences = BinaryPrimitives.ReadUInt32LittleEndian(entry[8..]);
      if (symbol >= _MAX_SYMBOLS || symbol <= previous)
        throw new InvalidDataException($"Luna symbol table entry {i} names symbol {symbol} out of ascending order.");
      if (occurrences == 0 || start != running)
        throw new InvalidDataException(
          $"Luna symbol table entry {i} starts at {start} with {occurrences} occurrence(s); the running total there is {running}.");

      values[i] = (ushort)symbol;
      starts[i] = start;
      counts[i] = occurrences;
      running += occurrences;
      previous = symbol;
    }

    if (running != (ulong)symbols.Length)
      throw new InvalidDataException(
        $"A Luna symbol table counts {running} sample(s), where this frame codes {symbols.Length}.");

    var total = (uint)running;
    var body = packet[(int)tableEnd..];
    var at = 0;
    var code = 0u;
    for (var i = 0; i < 4; ++i)
      code = (code << 8) | (at < body.Length ? body[at++] : 0u);

    var range = _INITIAL_RANGE;
    for (var n = 0; n < symbols.Length; ++n) {
      var step = range / total;
      if (step == 0)
        throw new InvalidDataException($"The Luna range collapsed at sample {n}.");

      var target = code / step;
      var index = _Find(starts, counts, target);
      if (index < 0)
        throw new InvalidDataException($"Luna sample {n} decodes to {target}, outside the {total}-sample table.");

      symbols[n] = values[index];
      code -= starts[index] * step;
      range = counts[index] * step;
      while (range < _NORMALISE_BELOW) {
        code = (code << 8) | (at < body.Length ? body[at++] : 0u);
        range <<= 8;
      }
    }
  }

  private static int _Find(uint[] starts, uint[] counts, uint target) {
    var lo = 0;
    var hi = starts.Length - 1;
    while (lo <= hi) {
      var mid = (lo + hi) >>> 1;
      if (target < starts[mid])
        hi = mid - 1;
      else if (target - starts[mid] >= counts[mid])
        lo = mid + 1;
      else
        return mid;
    }

    return -1;
  }

  /// <summary>One cached byte and a run of pending 0xFF bytes, so a later carry can still reach them.</summary>
  private sealed class _ByteWriter(Stream output) {
    private bool _started;
    private byte _cached;
    private long _pending;

    public void Put(byte value) {
      if (value == 0xFF) {
        if (this._started)
          ++this._pending;
        else
          output.WriteByte(0xFF);
        return;
      }

      if (this._started) {
        output.WriteByte(this._cached);
        for (; this._pending > 0; --this._pending)
          output.WriteByte(0xFF);
      } else
        this._started = true;

      this._cached = value;
    }

    public void Carry() {
      if (!this._started)
        return;

      ++this._cached;
      if (this._pending == 0)
        return;

      output.WriteByte(this._cached);
      for (; this._pending > 1; --this._pending)
        output.WriteByte(0);
      this._pending = 0;
      this._cached = 0;
    }

    /// <summary>Writes the cached byte and, as the reference does, drops any 0xFF run still pending.</summary>
    public void Finish() {
      if (this._started)
        output.WriteByte(this._cached);
      this._started = false;
      this._pending = 0;
    }
  }
}
