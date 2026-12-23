using System;
using System.Buffers.Binary;
using System.IO;

namespace FileFormat.Codecs;

/// <summary>Reads what <see cref="ToponokyBitWriter"/> wrote, most significant bit first.</summary>
/// <remarks>
/// A whole vendor packet never needs a word past its end. Two missing words are read as zeros, so a
/// packet whose four never-written trailing bytes were dropped still decodes; past that the packet is
/// refused, which also bounds every decoding loop on damaged input.
/// </remarks>
internal ref struct ToponokyBitReader(ReadOnlySpan<byte> packet) {

  private const int _SPARE_WORDS = 2;

  private readonly ReadOnlySpan<byte> _packet = packet;
  private int _position;
  private ulong _accumulator;
  private int _pending;

  /// <summary>Reads a field of <paramref name="bits"/> (0 to 32) bits.</summary>
  public uint Get(int bits) {
    if (this._pending < bits) {
      this._accumulator = (this._accumulator << 32) | this._NextWord();
      this._pending += 32;
    }

    this._pending -= bits;
    return (uint)((this._accumulator >> this._pending) & ((1ul << bits) - 1));
  }

  private uint _NextWord() {
    var at = this._position;
    this._position += 4;
    if (at + 4 <= this._packet.Length)
      return BinaryPrimitives.ReadUInt32LittleEndian(this._packet[at..]);
    if (at < this._packet.Length) {
      Span<byte> tail = stackalloc byte[4];
      tail.Clear();
      this._packet[at..].CopyTo(tail);
      return BinaryPrimitives.ReadUInt32LittleEndian(tail);
    }
    if (at >= this._packet.Length + 4 * _SPARE_WORDS)
      throw new InvalidDataException($"The Toponoky packet of {this._packet.Length} byte(s) ends before the frame does.");

    return 0;
  }
}
