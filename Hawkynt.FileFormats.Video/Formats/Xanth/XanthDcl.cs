using System;
using System.IO;

namespace FileFormat.Xanth;

/// <summary>PKWARE DCL picture expansion and allocation-free token validation.</summary>
/// <remarks>Adapted from CompressionWorkbench's MIT-StormLib-derived PkwareDclDecoder; see THIRD-PARTY-NOTICE.StormLib.txt.</remarks>
internal static class XanthDcl {

  private const int LiteralTableBits = 13;

  private static readonly byte[] LengthCodeLookup = BuildLookup(PkwareDclTables.LenCode, PkwareDclTables.LenBits);
  private static readonly byte[] DistanceCodeLookup = BuildLookup(PkwareDclTables.DistCode, PkwareDclTables.DistBits);
  private static readonly ushort[] AsciiLookup = BuildAsciiLookup();

  /// <summary>Validates a terminated stream without allocating expanded picture data.</summary>
  internal static long Validate(ReadOnlySpan<byte> payload) => _Walk(payload, default, false);

  /// <summary>Expands one complete DCL stream into a destination of exactly the expected size.</summary>
  internal static void Decode(ReadOnlySpan<byte> payload, Span<byte> destination) {
    if (_Walk(payload, destination, true) != destination.Length)
      throw new InvalidDataException("Xanth DCL picture has an incorrect expanded size.");
  }

  private static long _Walk(ReadOnlySpan<byte> input, Span<byte> output, bool write) {
    if (!XanthContainer.HasDclHeader(input))
      throw new InvalidDataException("Xanth DCL picture has an invalid compression header.");

    var codedLiterals = input[0] == 1;
    int dictionaryBits = input[1];
    var bits = new BitReader(input[2..]);
    long produced = 0;
    while (true) {
      if (bits.Read(1) == 1) {
        var lengthCode = LengthCodeLookup[bits.Peek(8)];
        bits.Skip(PkwareDclTables.LenBits[lengthCode]);
        int length = PkwareDclTables.LenBase[lengthCode];
        int extraBits = PkwareDclTables.ExLenBits[lengthCode];
        if (extraBits != 0)
          length += bits.Read(extraBits);
        bits.ThrowIfOverrun();

        if (length == PkwareDclTables.EndOfStreamLength)
          return produced;

        var repetition = length + 2;
        var distanceCode = DistanceCodeLookup[bits.Peek(8)];
        bits.Skip(PkwareDclTables.DistBits[distanceCode]);
        var extraDistance = repetition == 2 ? 2 : dictionaryBits;
        var distance = ((distanceCode << extraDistance) | bits.Read(extraDistance)) + 1;
        bits.ThrowIfOverrun();

        if (distance > produced)
          throw new InvalidDataException("Xanth DCL match refers to bytes before the start of the picture.");
        if (write) {
          if (produced + repetition > output.Length)
            throw new InvalidDataException("Xanth DCL match exceeds the picture size.");
          var target = (int)produced;
          for (var i = 0; i < repetition; ++i)
            output[target + i] = output[target + i - distance];
        }
        produced += repetition;
        continue;
      }

      int literal;
      if (!codedLiterals)
        literal = bits.Read(8);
      else {
        var entry = AsciiLookup[bits.Peek(LiteralTableBits)];
        literal = entry & 0xFF;
        bits.Skip(entry >> 8);
      }
      bits.ThrowIfOverrun();
      if (write) {
        if (produced >= output.Length)
          throw new InvalidDataException("Xanth DCL literal exceeds the picture size.");
        output[(int)produced] = (byte)literal;
      }
      ++produced;
    }
  }

  /// <summary>Builds a 256-entry table mapping the next 8 stream bits to the code they start with.</summary>
  private static byte[] BuildLookup(ReadOnlySpan<byte> codes, ReadOnlySpan<byte> lengths) {
    var table = new byte[256];
    for (var symbol = 0; symbol < codes.Length; ++symbol)
      for (var index = (int)codes[symbol]; index < 256; index += 1 << lengths[symbol])
        table[index] = (byte)symbol;
    return table;
  }

  /// <summary>Builds a 2^13-entry table: low byte = literal, high byte = code length.</summary>
  private static ushort[] BuildAsciiLookup() {
    var table = new ushort[1 << LiteralTableBits];
    for (var symbol = 0; symbol < 256; ++symbol) {
      var length = PkwareDclTables.ChBitsAsc[symbol];
      for (var index = (int)PkwareDclTables.ChCodeAsc[symbol]; index < table.Length; index += 1 << length)
        table[index] = (ushort)(symbol | (length << 8));
    }
    return table;
  }

  /// <summary>LSB-first bit reader that reads zeros past the end and reports the overrun afterwards.</summary>
  private ref struct BitReader {
    private readonly ReadOnlySpan<byte> _data;
    private long _position;

    public BitReader(ReadOnlySpan<byte> data) => this._data = data;

    public readonly int Peek(int count) {
      var value = 0;
      var byteIndex = this._position >> 3;
      var shift = (int)(this._position & 7);
      for (var i = 0; i * 8 - shift < count && i < 4; ++i) {
        var b = byteIndex + i < this._data.Length ? this._data[(int)(byteIndex + i)] : 0;
        value |= b << (i * 8);
      }
      return (value >> shift) & ((1 << count) - 1);
    }

    public void Skip(int count) => this._position += count;

    public int Read(int count) {
      var value = this.Peek(count);
      this._position += count;
      return value;
    }

    public readonly void ThrowIfOverrun() {
      if (this._position > (long)this._data.Length * 8)
        throw new InvalidDataException("PKWARE DCL stream ends before its end marker.");
    }
  }
}
