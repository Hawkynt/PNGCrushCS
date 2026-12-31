using System;
using System.Buffers.Binary;
using System.IO;

namespace FileFormat.Codecs.Mdec;

/// <summary>Reads an MDEC bitstream, most significant bit first.</summary>
/// <remarks>Reading ahead past the end gives zeros; taking bits that are not there throws.</remarks>
internal ref struct MdecBitReader {

  private readonly ReadOnlySpan<byte> _data;
  private readonly int _end;
  private int _position;

  private MdecBitReader(ReadOnlySpan<byte> padded, int length) {
    this._data = padded;
    this._end = length * 8;
  }

  /// <summary>Opens a bitstream.</summary>
  /// <param name="data">The bitstream as it is stored.</param>
  /// <param name="littleEndianWords">Whether it is stored in little-endian sixteen-bit words, as all but Lain's are.</param>
  internal static MdecBitReader Open(ReadOnlySpan<byte> data, bool littleEndianWords) {
    var padded = new byte[(data.Length + 1) / 2 * 2 + 8];
    data.CopyTo(padded);
    if (littleEndianWords)
      for (var i = 0; i < data.Length; i += 2)
        (padded[i], padded[i + 1]) = (padded[i + 1], padded[i]);
    return new(padded, data.Length);
  }

  /// <summary>The next <paramref name="count"/> bits, one to twenty-four, left where they are.</summary>
  internal readonly int Peek(int count)
    => (int)(BinaryPrimitives.ReadUInt32BigEndian(this._data[(this._position >> 3)..]) << (this._position & 7) >> (32 - count));

  internal void Skip(int count) {
    this._position += count;
    if (this._position > this._end)
      throw new InvalidDataException("The MDEC bitstream ends before its picture does.");
  }

  internal int Read(int count) {
    var value = this.Peek(count);
    this.Skip(count);
    return value;
  }

  internal int ReadSigned(int count) => this.Read(count) << (32 - count) >> (32 - count);
}
