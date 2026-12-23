using System.Buffers.Binary;
using System.IO;

namespace FileFormat.Codecs;

/// <summary>
/// The Toponoky bit writer: fields go in most significant bit first and leave as 32-bit
/// little-endian words.
/// </summary>
internal sealed class ToponokyBitWriter(int capacity) {

  private readonly MemoryStream _output = new(capacity);
  private ulong _accumulator;
  private int _pending;

  /// <summary>Appends the low <paramref name="bits"/> (0 to 32) bits of <paramref name="value"/>.</summary>
  public void Put(int bits, uint value) {
    this._accumulator = (this._accumulator << bits) | value;
    this._pending += bits;
    if (this._pending < 32)
      return;

    this._pending -= 32;
    this._WriteWord((uint)(this._accumulator >> this._pending));
  }

  /// <summary>
  /// Writes the last, partly filled word (a zero word when nothing is pending) and the four bytes the
  /// vendor counts in the packet size without ever writing; they are zero here.
  /// </summary>
  public byte[] Finish() {
    this._WriteWord((uint)(this._accumulator << (32 - this._pending)));
    this._WriteWord(0);
    return this._output.ToArray();
  }

  private void _WriteWord(uint word) {
    System.Span<byte> bytes = stackalloc byte[4];
    BinaryPrimitives.WriteUInt32LittleEndian(bytes, word);
    this._output.Write(bytes);
  }
}
