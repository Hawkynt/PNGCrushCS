using System;
using System.Buffers.Binary;

namespace FileFormat.Codecs.Hnm;

/// <summary>Where a Cryo LZ stream keeps its control bits.</summary>
internal enum CryoLzControl {

  /// <summary>Little-endian 16-bit words consumed least-significant bit first (HSQ: HNM0 and HNM1).</summary>
  Word16LowFirst,

  /// <summary>Little-endian 32-bit words consumed most-significant bit first (HNM4 IZ pictures).</summary>
  Word32HighFirst,
}

/// <summary>
/// Writes the LZ command grammar shared by Cryo's HSQ (HNM0/HNM1 rasters) and HNM4 intra pictures.
/// </summary>
/// <remarks>
/// The grammar is the one the decoders in <see cref="HnmRaster"/> and <see cref="Hnm4VideoDecoder"/>
/// read: a one bit before a literal byte; zero-zero plus two length bits (2..5) and a byte holding
/// 256 minus the distance (1..256); zero-one plus a little-endian word whose top thirteen bits hold
/// 8192 minus the distance (1..8192) and whose low three bits hold the length minus two (3..9), or
/// zero followed by a byte with the length minus two (3..257); a zero length byte ends the stream.
/// Control words are reserved in the output at the moment the reader would fetch them, so bits and
/// operand bytes interleave exactly as the reader consumes them.
/// <para/>
/// The parse is greedy with one step of lazy evaluation over a hash chain of three-byte prefixes,
/// scored by bits saved over coding the same bytes as literals. Matches never reach before the start
/// of the data, which every reader accepts, including the ones that refuse wrap-around.
/// </remarks>
internal static class CryoLzEncoder {

  private const int _LONG_WINDOW = 8192;
  private const int _SHORT_WINDOW = 256;
  private const int _LONGEST = 257;
  private const int _LONGEST_SHORT = 5;
  private const int _CHAIN_DEPTH = 48;
  private const int _HASH_BITS = 14;

  /// <summary>Compresses <paramref name="data"/>.</summary>
  /// <param name="data">The bytes to code.</param>
  /// <param name="control">The control-word layout.</param>
  /// <param name="matchEnd">No match may cover a byte at or beyond this position. FFmpeg's HNM4
  /// reader refuses a copy that reaches the last pixel, so that coder passes the length minus one.</param>
  internal static byte[] Compress(ReadOnlySpan<byte> data, CryoLzControl control, int matchEnd) {
    var output = new Output(control, data.Length + data.Length / 8 + 16);
    var chains = new Chains(data.Length);

    var position = 0;
    while (position < data.Length) {
      _Insert(data, chains, position);
      var (length, distance, score) = _Best(data, chains, position, matchEnd);
      if (score > 0 && position + 1 < data.Length) {
        _Insert(data, chains, position + 1);
        var (_, _, nextScore) = _Best(data, chains, position + 1, matchEnd);
        if (nextScore > score + 9)
          length = 0;
      }

      if (length == 0 || score <= 0) {
        output.Bit(true);
        output.Byte(data[position]);
        ++position;
        continue;
      }

      output.Bit(false);
      if (distance <= _SHORT_WINDOW && length <= _LONGEST_SHORT) {
        output.Bit(false);
        output.Bit(((length - 2) & 2) != 0);
        output.Bit(((length - 2) & 1) != 0);
        output.Byte((byte)(_SHORT_WINDOW - distance));
      } else {
        output.Bit(true);
        var code = length - 2;
        output.Word((ushort)(((_LONG_WINDOW - distance) << 3) | (code <= 7 ? code : 0)));
        if (code > 7)
          output.Byte((byte)code);
      }
      for (var i = 1; i < length; ++i)
        _Insert(data, chains, position + i);
      position += length;
    }

    output.Bit(false);
    output.Bit(true);
    output.Word(0);
    output.Byte(0);
    return output.ToArray();
  }

  private static int _Hash(ReadOnlySpan<byte> data, int at) {
    var key = (uint)((data[at] << 16) | (data[at + 1] << 8) | data[at + 2]);
    return (int)((key * 2654435761u) >> (32 - _HASH_BITS));
  }

  private static void _Insert(ReadOnlySpan<byte> data, Chains chains, int at) {
    while (chains.Inserted <= at) {
      var position = chains.Inserted++;
      if (position + 1 < data.Length) {
        var pair = (data[position] << 8) | data[position + 1];
        chains.PairChain[position] = chains.PairHead[pair];
        chains.PairHead[pair] = position;
      } else
        chains.PairChain[position] = -1;
      if (position + 2 < data.Length) {
        var hash = _Hash(data, position);
        chains.Chain[position] = chains.Head[hash];
        chains.Head[hash] = position;
      } else
        chains.Chain[position] = -1;
    }
  }

  /// <summary>Most recent positions of each three-byte hash and each two-byte pair, linked backwards.</summary>
  private sealed class Chains(int length) {
    internal readonly int[] Head = _Filled(1 << _HASH_BITS);
    internal readonly int[] Chain = new int[length];
    internal readonly int[] PairHead = _Filled(1 << 16);
    internal readonly int[] PairChain = new int[length];
    internal int Inserted;

    private static int[] _Filled(int size) {
      var result = new int[size];
      result.AsSpan().Fill(-1);
      return result;
    }
  }

  private static (int Length, int Distance, int Score) _Best(ReadOnlySpan<byte> data, Chains chains, int at, int matchEnd) {
    var limit = Math.Min(_LONGEST, matchEnd - at);
    if (limit < 2)
      return (0, 0, 0);

    var bestLength = 0;
    var bestDistance = 0;
    var bestScore = 0;

    // Two-byte matches only pay in the short form, so look for them in its window directly.
    var pairs = _CHAIN_DEPTH;
    for (var candidate = chains.PairChain[at]; candidate >= 0 && pairs-- > 0; candidate = chains.PairChain[candidate]) {
      var distance = at - candidate;
      if (distance > _SHORT_WINDOW)
        break;
      var length = _Extend(data, at, candidate, Math.Min(limit, _LONGEST_SHORT));
      var score = _Score(length, distance);
      if (score > bestScore) {
        (bestLength, bestDistance, bestScore) = (length, distance, score);
        if (length == Math.Min(limit, _LONGEST_SHORT))
          break;
      }
    }

    if (limit >= 3 && at + 2 < data.Length) {
      var depth = _CHAIN_DEPTH;
      for (var candidate = chains.Chain[at]; candidate >= 0 && depth-- > 0; candidate = chains.Chain[candidate]) {
        var distance = at - candidate;
        if (distance > _LONG_WINDOW)
          break;
        if (bestLength > 0 && bestLength < limit && data[candidate + bestLength] != data[at + bestLength])
          continue;
        var length = _Extend(data, at, candidate, limit);
        var score = _Score(length, distance);
        if (score > bestScore) {
          (bestLength, bestDistance, bestScore) = (length, distance, score);
          if (length == limit)
            break;
        }
      }
    }
    return (bestLength, bestDistance, bestScore);
  }

  private static int _Extend(ReadOnlySpan<byte> data, int at, int source, int limit) {
    var length = 0;
    while (length < limit && data[source + length] == data[at + length])
      ++length;
    return length;
  }

  /// <summary>Bits saved over coding the same bytes as nine-bit literals.</summary>
  private static int _Score(int length, int distance) {
    if (length < 2)
      return 0;
    if (distance <= _SHORT_WINDOW && length <= _LONGEST_SHORT)
      return 9 * length - 12;
    if (length < 3)
      return 0;
    return 9 * length - (length <= 9 ? 18 : 26);
  }

  /// <summary>The growing output with its reserved control word.</summary>
  private sealed class Output(CryoLzControl control, int capacity) {

    private byte[] _buffer = new byte[Math.Max(capacity, 16)];
    private int _length;
    private int _controlAt = -1;
    private int _bitsLeft;

    private int _WordBits => control == CryoLzControl.Word16LowFirst ? 16 : 32;

    internal void Bit(bool value) {
      if (this._bitsLeft == 0) {
        this._controlAt = this._length;
        this._Reserve(this._WordBits / 8);
        this._length += this._WordBits / 8;
        this._bitsLeft = this._WordBits;
      }
      var index = control == CryoLzControl.Word16LowFirst ? 16 - this._bitsLeft : this._bitsLeft - 1;
      --this._bitsLeft;
      if (!value)
        return;
      if (control == CryoLzControl.Word16LowFirst) {
        var word = BinaryPrimitives.ReadUInt16LittleEndian(this._buffer.AsSpan(this._controlAt));
        BinaryPrimitives.WriteUInt16LittleEndian(this._buffer.AsSpan(this._controlAt), (ushort)(word | (1 << index)));
      } else {
        var word = BinaryPrimitives.ReadUInt32LittleEndian(this._buffer.AsSpan(this._controlAt));
        BinaryPrimitives.WriteUInt32LittleEndian(this._buffer.AsSpan(this._controlAt), word | (1u << index));
      }
    }

    internal void Byte(byte value) {
      this._Reserve(1);
      this._buffer[this._length++] = value;
    }

    internal void Word(ushort value) {
      this._Reserve(2);
      BinaryPrimitives.WriteUInt16LittleEndian(this._buffer.AsSpan(this._length), value);
      this._length += 2;
    }

    private void _Reserve(int count) {
      if (this._length + count <= this._buffer.Length)
        return;
      Array.Resize(ref this._buffer, Math.Max(this._buffer.Length * 2, this._length + count));
    }

    internal byte[] ToArray() => this._buffer.AsSpan(0, this._length).ToArray();
  }
}
