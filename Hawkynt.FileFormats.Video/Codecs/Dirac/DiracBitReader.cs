using System;
using System.IO;

namespace FileFormat.Codecs.Dirac;

/// <summary>
/// Reads a Dirac / VC-2 data unit most significant bit first, with the specification's two ways of
/// running out of data.
/// </summary>
/// <remarks>
/// Header syntax that runs past the end of its data unit is a damaged stream and is refused. Inside a
/// bounded block — a low-delay or high-quality slice component, a core-syntax subband — ST 2042-1:2022
/// 10.5.2 defines every bit past the end of the block as <c>1</c>, which makes a truncated
/// exp-Golomb code terminate and every further coefficient read as zero. Encoders rely on that to cut
/// a slice short, so it is a decoding rule rather than a concealment.
/// </remarks>
internal sealed class DiracBitReader {

  private readonly byte[] _data;
  private readonly bool _onesPastEnd;
  private long _end;
  private long _position;

  /// <summary>Reads bytes <paramref name="offset"/> to <paramref name="offset"/>+<paramref name="length"/> of <paramref name="data"/>.</summary>
  internal DiracBitReader(byte[] data, int offset, int length, bool onesPastEnd) {
    if (offset < 0 || length < 0 || offset > data.Length - length)
      throw new InvalidDataException("A Dirac/VC-2 block lies outside the data unit holding it.");

    this._data = data;
    this._position = (long)offset * 8;
    this._end = this._position + (long)length * 8;
    this._onesPastEnd = onesPastEnd;
  }

  /// <summary>Reads the bits from <paramref name="startBit"/> up to <paramref name="endBit"/> of <paramref name="data"/>.</summary>
  internal DiracBitReader(byte[] data, long startBit, long endBit, bool onesPastEnd) {
    if (startBit < 0 || endBit < startBit || endBit > (long)data.Length * 8)
      throw new InvalidDataException("A Dirac/VC-2 block lies outside the data unit holding it.");

    this._data = data;
    this._position = startBit;
    this._end = endBit;
    this._onesPastEnd = onesPastEnd;
  }

  /// <summary>The bit position from the start of the byte array.</summary>
  internal long Position => this._position;

  /// <summary>How many bits remain before the end of the block.</summary>
  internal long BitsLeft => this._end - this._position;

  /// <summary>The byte the next aligned read starts at.</summary>
  internal int BytePosition => (int)((this._position + 7) >> 3);

  /// <summary>Narrows the block to end <paramref name="bits"/> bits from here; never widens it.</summary>
  internal void LimitTo(long bits) {
    var end = this._position + Math.Max(0, bits);
    if (end < this._end)
      this._end = end;
  }

  /// <summary>Moves to an absolute bit position inside the array.</summary>
  internal void Seek(long position) => this._position = position;

  internal void ByteAlign() => this._position = (this._position + 7) & ~7L;

  internal void SkipBytes(long bytes) {
    this.ByteAlign();
    this._position += bytes * 8;
  }

  internal int ReadBit() {
    if (this._position >= this._end) {
      if (this._onesPastEnd) {
        ++this._position;
        return 1;
      }

      throw new InvalidDataException("A Dirac/VC-2 header runs past the end of its data unit.");
    }

    var position = this._position++;
    return (this._data[position >> 3] >> (7 - (int)(position & 7))) & 1;
  }

  internal bool ReadBool() => this.ReadBit() != 0;

  /// <summary>Reads an unsigned big-endian value of up to 32 bits.</summary>
  internal uint ReadBits(int count) {
    uint value = 0;
    for (var i = 0; i < count; ++i)
      value = (value << 1) | (uint)this.ReadBit();
    return value;
  }

  /// <summary>ST 2042-1 A.4.3 <c>read_uint</c>: an interleaved exp-Golomb code.</summary>
  /// <remarks>
  /// Headers refuse a code longer than 32 data bits, which no field of the syntax can hold; inside a
  /// block a damaged run is left to wrap, because the bits past the end are ones and the read ends.
  /// </remarks>
  internal uint ReadUInt() {
    uint value = 1;
    var length = 0;
    while (this.ReadBit() == 0) {
      if (++length > 32 && !this._onesPastEnd)
        throw new InvalidDataException("A Dirac/VC-2 header holds an exp-Golomb code longer than 32 bits.");
      value = unchecked((value << 1) | (uint)this.ReadBit());
    }

    return unchecked(value - 1);
  }

  /// <summary>Reads an unsigned header value that must fit a signed 32-bit integer.</summary>
  internal int ReadUIntAsInt() {
    var value = this.ReadUInt();
    if (value > int.MaxValue)
      throw new InvalidDataException($"A Dirac/VC-2 header value of {value} is out of range.");
    return (int)value;
  }

  /// <summary><c>read_sint</c> for coefficients: the full 32-bit magnitude, signed, without wrapping.</summary>
  internal long ReadSIntLong() {
    long magnitude = this.ReadUInt();
    if (magnitude != 0 && this.ReadBit() != 0)
      magnitude = -magnitude;
    return magnitude;
  }

  /// <summary>ST 2042-1 A.4.4 <c>read_sint</c>: a magnitude followed, when non-zero, by a sign bit.</summary>
  internal int ReadSInt() {
    var magnitude = unchecked((int)this.ReadUInt());
    if (magnitude != 0 && this.ReadBit() != 0)
      magnitude = unchecked(-magnitude);
    return magnitude;
  }
}
