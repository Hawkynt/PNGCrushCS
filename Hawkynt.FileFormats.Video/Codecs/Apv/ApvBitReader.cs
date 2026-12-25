using System;
using System.IO;

namespace FileFormat.Codecs.Apv;

/// <summary>
/// Reads the most-significant-bit-first fields of RFC 9924, 5.2, out of one syntax structure.
/// </summary>
/// <remarks>
/// Bounded by the structure it was handed and not by the packet: a tile component is read from
/// exactly the <c>tile_data_size</c> bytes its header states, so a codeword that would run past them
/// is a damaged stream and is refused here rather than read on into the next component. That is the
/// whole of the corruption handling the entropy decoder needs — no codeword can make it read a byte
/// it was not given.
/// </remarks>
internal ref struct ApvBitReader {

  private readonly ReadOnlySpan<byte> _data;
  private readonly long _sizeInBits;
  private long _position;

  internal ApvBitReader(ReadOnlySpan<byte> data) {
    this._data = data;
    this._sizeInBits = (long)data.Length * 8;
  }

  /// <summary>The number of bits read so far.</summary>
  internal readonly long Position => this._position;

  /// <summary>The number of bits not yet read.</summary>
  internal readonly long Remaining => this._sizeInBits - this._position;

  /// <summary>The number of whole bytes consumed, counting a partly read byte as consumed.</summary>
  internal readonly int BytesConsumed => (int)((this._position + 7) >> 3);

  /// <summary><c>read_bits(n)</c> for <paramref name="count"/> up to 32; zero bits read nothing.</summary>
  internal uint Bits(int count) {
    if (count == 0)
      return 0;

    if (count is < 0 or > 32)
      throw new InvalidDataException($"An APV syntax element claimed a {count}-bit field, which none is.");

    if (this._position + count > this._sizeInBits)
      throw new InvalidDataException(
        $"An APV syntax structure of {this._data.Length} bytes ended inside a {count}-bit field at bit {this._position}.");

    var at = (int)(this._position >> 3);
    var window = 0UL;
    for (var i = 0; i < 5; ++i)
      window = (window << 8) | (at + i < this._data.Length ? this._data[at + i] : 0UL);

    var shift = (int)(this._position & 7);
    this._position += count;
    // Five bytes cover any 32-bit field however it is aligned; the first unread bit goes to the top.
    return (uint)((window << (24 + shift)) >> (64 - count));
  }

  /// <summary>One bit.</summary>
  internal int Bit() {
    if (this._position >= this._sizeInBits)
      throw new InvalidDataException(
        $"An APV syntax structure of {this._data.Length} bytes ended in the middle of a codeword.");

    var bit = (this._data[(int)(this._position >> 3)] >> (7 - (int)(this._position & 7))) & 1;
    ++this._position;
    return bit;
  }

  /// <summary><c>byte_alignment()</c>, RFC 9924, 5.3.17: skips to the next byte boundary.</summary>
  internal void AlignToByte() {
    var aligned = (this._position + 7) & ~7L;
    if (aligned > this._sizeInBits)
      throw new InvalidDataException("An APV syntax structure ended before its byte alignment.");

    this._position = aligned;
  }
}
