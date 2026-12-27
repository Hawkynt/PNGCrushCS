using System;
using System.Collections.Generic;
using System.IO;

namespace FileFormat.Hus;

/// <summary>
/// The compression Husqvarna Viking's HUS and VIP apply to each of their three stitch streams.
/// </summary>
/// <remarks>
/// It is LHA's static-Huffman LZ77 (the <c>-lh5-</c> family): blocks of a 16-bit token count, a
/// code-length code, the literal/length code and the distance code, then the tokens. Codes are
/// read most significant bit first. Expanding is converted from pyembroidery's <c>EmbCompress.py</c>
/// (MIT) and reads exactly what it reads; see <c>THIRD-PARTY-NOTICE.pyembroidery.txt</c>.
/// <para/>
/// Compressing writes stored blocks: a block whose literal code gives all 256 byte values an 8-bit
/// code, so each byte is its own code and no back-references are used. That is a valid block of the
/// scheme, not an extension of it, so any decoder of the format expands it. pyembroidery's own
/// <c>compress</c> aims at the same thing but writes the block's token count low byte first while
/// every decoder reads it high byte first, which corrupts streams of 256 to 511 bytes and others;
/// this writes the count as the decoders read it and a single-symbol distance code instead of its
/// incomplete one.
/// </remarks>
internal static class HusCompression {

  /// <summary>The most tokens one block can count.</summary>
  private const int _MaximumBlockTokens = 0xFFFF;

  /// <summary>
  /// Expands one stream, stopping once it holds more than <paramref name="expectedLength"/> bytes,
  /// at an end token, or when the input runs out, exactly as pyembroidery does.
  /// </summary>
  /// <remarks>Like pyembroidery it may return a few bytes more than asked for, or fewer.</remarks>
  public static byte[] Expand(ReadOnlySpan<byte> input, int expectedLength) {
    if (expectedLength < 0)
      throw new InvalidDataException("A HUS stream states a negative length.");

    var expander = new _Expander(input.ToArray());
    return expander.Run(expectedLength);
  }

  /// <summary>Compresses one stream into stored blocks.</summary>
  public static byte[] Compress(ReadOnlySpan<byte> data) {
    var writer = new _BitWriter();
    var at = 0;
    do {
      var count = Math.Min(_MaximumBlockTokens, data.Length - at);
      writer.Write(count, 16);
      // Code-length code: none listed (5 bits of zero), every length read as the single value 10.
      writer.Write(0, 5);
      writer.Write(10, 5);
      // Literal code: 256 lengths, each the code-length code's only value less two, so 8; reading
      // them costs no bits because that code has a single symbol.
      writer.Write(256, 9);
      // Distance code: none listed, the single value 0. Stored blocks never refer back.
      writer.Write(0, 5);
      writer.Write(0, 5);
      for (var i = 0; i < count; ++i)
        writer.Write(data[at + i], 8);
      at += count;
    } while (at < data.Length);

    return writer.ToArray();
  }

  private sealed class _BitWriter {
    private readonly List<byte> _bytes = [];
    private int _current;
    private int _used;

    public void Write(int value, int bits) {
      for (var bit = bits - 1; bit >= 0; --bit) {
        this._current = (this._current << 1) | ((value >> bit) & 1);
        if (++this._used != 8)
          continue;

        this._bytes.Add((byte)this._current);
        this._current = 0;
        this._used = 0;
      }
    }

    public byte[] ToArray() {
      if (this._used != 0)
        this._bytes.Add((byte)(this._current << (8 - this._used)));
      this._current = 0;
      this._used = 0;
      return [.. this._bytes];
    }
  }

  /// <summary>A canonical Huffman table, or a single value read with no bits at all.</summary>
  private sealed class _Huffman {
    private readonly int[]? _lengths;
    private readonly int[]? _table;
    private readonly int _width;
    private readonly int _value;

    public _Huffman(int value) => this._value = value;

    public _Huffman(int[] lengths) {
      this._lengths = lengths;
      foreach (var length in lengths)
        this._width = Math.Max(this._width, length);
      if (this._width is 0 or > 16)
        throw new InvalidDataException($"A HUS stream builds a code whose longest length is {this._width}.");

      // Lowest index first among equal lengths, shorter codes first; pyembroidery's build_table.
      var table = new List<int>(1 << this._width);
      var size = 1 << this._width;
      // An oversubscribed code lists more entries than 16 bits can index; those are never looked
      // up, so they are not built.
      var full = 1 << this._width;
      for (var bitLength = 1; bitLength <= this._width && table.Count < full; ++bitLength) {
        size >>= 1;
        for (var index = 0; index < lengths.Length && table.Count < full; ++index)
          if (lengths[index] == bitLength)
            for (var i = 0; i < size && table.Count < full; ++i)
              table.Add(index);
      }

      this._table = [.. table];
    }

    /// <summary>Looks up the symbol the next 16 bits start with, and how many bits its code takes.</summary>
    public (int Value, int Length) Lookup(int sixteenBits) {
      if (this._table == null)
        return (this._value, 0);

      var index = sixteenBits >> (16 - this._width);
      if (index >= this._table.Length)
        throw new InvalidDataException("A HUS stream uses a code its table does not define.");

      var value = this._table[index];
      return (value, this._lengths![value]);
    }
  }

  private sealed class _Expander(byte[] input) {
    private long _position;
    private int _blockTokens = -1;
    private _Huffman? _characters;
    private _Huffman? _distances;

    private int _Peek(int count) {
      // Bits past the end read as zero, as pyembroidery's get_bits makes them.
      long value = 0;
      for (var i = 0; i < count; ++i) {
        var bit = this._position + i;
        var byteIndex = bit >> 3;
        var set = byteIndex < input.Length && ((input[byteIndex] >> (7 - (int)(bit & 7))) & 1) != 0;
        value = (value << 1) | (set ? 1L : 0L);
      }

      return (int)value;
    }

    private int _Pop(int count) {
      var value = this._Peek(count);
      this._position += count;
      return value;
    }

    private int _VariableLength() {
      var m = this._Pop(3);
      if (m != 7)
        return m;

      for (var i = 0; i < 13; ++i) {
        if (this._Pop(1) != 1)
          break;
        ++m;
      }

      return m;
    }

    private _Huffman _CharacterLengthCode() {
      var count = this._Pop(5);
      if (count == 0)
        return new(this._Pop(5));

      var lengths = new int[count];
      for (var index = 0; index < count;) {
        // After the third length, two bits say how many lengths to skip.
        if (index == 3) {
          index += this._Pop(2);
          if (index >= count)
            throw new InvalidDataException("A HUS stream skips past the end of its code-length table.");
        }

        lengths[index++] = this._VariableLength();
      }

      return new(lengths);
    }

    private _Huffman _CharacterCode(_Huffman lengthCode) {
      var count = this._Pop(9);
      if (count == 0)
        return new(this._Pop(9));

      var lengths = new int[count];
      for (var index = 0; index < count;) {
        var (c, bits) = lengthCode.Lookup(this._Peek(16));
        this._position += bits;
        switch (c) {
          case 0:
            index += 1;
            break;
          case 1:
            index += 3 + this._Pop(4);
            break;
          case 2:
            index += 20 + this._Pop(9);
            break;
          default:
            lengths[index++] = c - 2;
            break;
        }
      }

      return new(lengths);
    }

    private _Huffman _DistanceCode() {
      var count = this._Pop(5);
      if (count == 0)
        return new(this._Pop(5));

      var lengths = new int[count];
      for (var i = 0; i < count; ++i)
        lengths[i] = this._VariableLength();
      return new(lengths);
    }

    private int _Token() {
      if (this._blockTokens <= 0) {
        this._blockTokens = this._Pop(16);
        var lengthCode = this._CharacterLengthCode();
        this._characters = this._CharacterCode(lengthCode);
        this._distances = this._DistanceCode();
      }

      --this._blockTokens;
      var (value, bits) = this._characters!.Lookup(this._Peek(16));
      this._position += bits;
      return value;
    }

    private int _Distance() {
      var (value, bits) = this._distances!.Lookup(this._Peek(16));
      this._position += bits;
      if (value == 0)
        return 0;

      var extra = value - 1;
      if (extra > 24)
        throw new InvalidDataException("A HUS stream refers further back than any stream reaches.");
      return (1 << extra) + this._Pop(extra);
    }

    public byte[] Run(int expectedLength) {
      var output = new List<byte>(Math.Min(expectedLength + 1, 1 << 20));
      var totalBits = (long)input.Length * 8;
      while (totalBits > this._position && output.Count <= expectedLength) {
        var token = this._Token();
        if (token <= 255) {
          output.Add((byte)token);
          continue;
        }

        if (token == 510)
          break;

        var length = token - 253;
        var back = this._Distance() + 1;
        var from = output.Count - back;
        if (from < 0)
          throw new InvalidDataException("A HUS stream refers back before its start.");

        for (var i = 0; i < length; ++i)
          output.Add(output[from + i]);
      }

      return [.. output];
    }
  }
}
