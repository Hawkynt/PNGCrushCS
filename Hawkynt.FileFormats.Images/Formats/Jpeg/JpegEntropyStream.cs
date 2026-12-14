using System;
using System.Buffers.Binary;
using System.Runtime.CompilerServices;

namespace FileFormat.Jpeg;

/// <summary>A scan's entropy data out of its byte stuffing, with zero bits after it, and where the real data ends.</summary>
internal sealed class JpegEntropyStream(byte[] clean, long realBits) {
  public readonly byte[] Clean = clean;
  public readonly long RealBits = realBits;

  /// <summary>The scan's entropy data without its byte stuffing, as <see cref="JpegBitReader"/> reads it, and how many bits of it are real.</summary>
  /// <remarks>
  /// An 0xFF followed by 0x00 is a data byte, an 0xFF followed by another 0xFF is one too (fill bytes
  /// read as data, as the reader does), and anything else after an 0xFF is a marker, which ends the
  /// data, as does the end of the file. Thirty-two zero bytes follow, the reader's padding.
  /// </remarks>
  public static (byte[] Clean, long RealBits) Unstuff(byte[] data, int entropyStart) {
    var source = data.AsSpan(entropyStart);
    var clean = new byte[source.Length + 32];
    var length = 0;
    var at = 0;
    while (true) {
      var rest = source[at..];
      var mark = rest.IndexOf((byte)0xFF);
      if (mark < 0) {
        rest.CopyTo(clean.AsSpan(length));
        length += rest.Length;
        break;
      }

      rest[..mark].CopyTo(clean.AsSpan(length));
      length += mark;
      at += mark;
      if (at + 1 >= source.Length)
        break;

      var next = source[at + 1];
      if (next == 0x00) {
        clean[length++] = 0xFF;
        at += 2;
      } else if (next == 0xFF) {
        clean[length++] = 0xFF;
        at += 1;
      } else
        break;
    }

    return (clean, length * 8L);
  }
}

/// <summary>A read position, with the next bits from it in hand.</summary>
internal struct JpegCursor {
  public long Position;
  public ulong Bits;
  public int Available;

  public JpegCursor(long position) {
    this.Position = position;
    this.Bits = 0;
    this.Available = 0;
  }

  /// <summary>Makes sure at least 32 bits are in hand, most significant first.</summary>
  [MethodImpl(MethodImplOptions.AggressiveInlining)]
  public void Fill(byte[] clean) {
    if (this.Available >= 32)
      return;

    var at = (int)(this.Position >> 3);
    var shift = (int)(this.Position & 7);
    var word = at + 8 <= clean.Length ? BinaryPrimitives.ReadUInt64BigEndian(clean.AsSpan(at, 8)) : _Tail(clean, at);
    this.Bits = word << shift;
    this.Available = 64 - shift;
  }

  private static ulong _Tail(byte[] clean, int at) {
    ulong word = 0;
    for (var i = 0; i < 8; ++i)
      word = word << 8 | (at + i < clean.Length ? clean[at + i] : 0u);

    return word;
  }

  [MethodImpl(MethodImplOptions.AggressiveInlining)]
  public void Skip(int count) {
    this.Bits <<= count;
    this.Available -= count;
    this.Position += count;
  }

  [MethodImpl(MethodImplOptions.AggressiveInlining)]
  public readonly int Peek(int count) => (int)(this.Bits >> (64 - count));
}

/// <summary>
/// A Huffman table read <see cref="Lookahead"/> bits at a time: per pattern, the code's length,
/// its symbol and, where the bits after the code are in the pattern too, the value they extend to.
/// </summary>
/// <remarks>
/// Built by replaying <see cref="JpegBitReader.DecodeHuffman"/> on every pattern — its nine-bit
/// lookup first, then its search by code length — so a malformed table decodes here exactly as it
/// does there. A pattern that search does not settle within the lookahead is left at 0 and decoded
/// the reader's way when it comes up.
/// </remarks>
internal sealed class JpegSymbolTable {

  /// <summary>Bits a symbol table looks at in one go.</summary>
  public const int Lookahead = 10;

  public readonly JpegHuffmanTable Table;

  /// <summary>Per pattern: code length in bits 0–4, symbol in 5–12, bit 13 set when bits 16–31 hold the value.</summary>
  public readonly int[] Entries = new int[1 << Lookahead];

  private static readonly ConditionalWeakTable<JpegHuffmanTable, JpegSymbolTable> _built = new();

  private JpegSymbolTable(JpegHuffmanTable table) {
    this.Table = table;
    for (var pattern = 0; pattern < this.Entries.Length; ++pattern) {
      var (length, symbol) = Replay(table, (ulong)pattern << (64 - Lookahead), Lookahead);
      if (length == 0)
        continue;

      var entry = length | symbol << 5;
      var size = symbol & 15;
      if (length + size <= Lookahead) {
        var value = size == 0 ? 0 : (pattern >> (Lookahead - length - size)) & ((1 << size) - 1);
        if (size > 0 && value < 1 << (size - 1))
          value += (-1 << size) + 1;

        entry |= 1 << 13 | value << 16;
      }

      this.Entries[pattern] = entry;
    }
  }

  public static JpegSymbolTable For(JpegHuffmanTable table) => _built.GetValue(table, t => new(t));

  /// <summary>The reader's decode of the symbol at the top of <paramref name="bits"/>, looking at no more than <paramref name="within"/> of them: its length (0 when unsettled within them, 16 for an invalid code) and its symbol.</summary>
  public static (int Length, int Symbol) Replay(JpegHuffmanTable table, ulong bits, int within) {
    var lookup = table.LookupTable!;
    var entry = lookup[(int)(bits >> (64 - JpegHuffmanTable.LookupBits))];
    if (entry != 0)
      return (entry >> 8, entry & 0xFF);

    var maxCode = table.MaxCode;
    for (var length = 1; length <= 16; ++length) {
      if (length > within)
        return (0, 0);

      var code = (int)(bits >> (64 - length));
      if (code > maxCode[length])
        continue;

      var index = code + table.ValOffset[length];
      return (length, index >= 0 && index < table.Values.Length ? table.Values[index] : 0);
    }

    // No code of any length: the reader steps over sixteen bits and reads 0.
    return within >= 16 ? (16, 0) : (0, 0);
  }

  /// <summary>Decodes the symbol at the cursor through the table: its packed entry, as <see cref="Entries"/> holds them.</summary>
  [MethodImpl(MethodImplOptions.AggressiveInlining)]
  public static int Decode(in JpegCursor cursor, JpegSymbolTable symbols) {
    var entry = symbols.Entries[cursor.Peek(Lookahead)];
    if (entry != 0)
      return entry;

    var (length, symbol) = Replay(symbols.Table, cursor.Bits, 16);
    return length | symbol << 5;
  }
}
