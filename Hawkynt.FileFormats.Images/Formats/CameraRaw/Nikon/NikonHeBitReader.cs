using System;
using System.IO;

namespace FileFormat.CameraRaw;

/// <summary>
/// The most-significant-bit-first reader of the Nikon High Efficiency codestream.
/// </summary>
/// <remarks>
/// It keeps a 64-bit window topped up from aligned big-endian 32-bit words, exactly as LibRaw's
/// <c>bitstream_reader</c> does: the window starts at the 8-byte boundary below the first byte, words
/// are fetched only while they lie before the end rounded up to four bytes, and anything after that
/// reads as zero bits. Positions are offsets into the whole strip, which LibRaw also holds in one
/// freshly allocated (so suitably aligned) buffer, so the word boundaries fall in the same places and
/// the skips, alignments and length checks the decoder relies on give the same answers. It is a value
/// type on purpose: copying one starts an independent reader at the same position, which is how the
/// sign, significance and bitplane-count streams of a packet are read side by side.
/// </remarks>
internal struct NikonHeBitReader {

  private readonly byte[] _data;
  private readonly int _end;
  private ulong _window;
  private int _next;
  private int _bitsLeft;

  /// <summary>A reader of <paramref name="data"/> from byte <paramref name="start"/> up to byte <paramref name="end"/>.</summary>
  public NikonHeBitReader(byte[] data, int start, int end) {
    this._data = data;
    var aligned = start & ~7;
    this._next = aligned + 8;
    this._end = (end + 3) & ~3;
    this._bitsLeft = 64 - 8 * (start & 7);
    this._window = ((ulong)this._Word(aligned) << 32 | this._Word(aligned + 4)) << (64 - this._bitsLeft);
    this._Fill();
  }

  /// <summary>The byte the next unread whole byte sits in.</summary>
  public readonly int Position => this._next + ((32 - this._bitsLeft) >> 3) - 4;

  /// <summary>How many bits have been consumed since <paramref name="start"/>.</summary>
  public readonly int UsedBits(int start) => 8 * (this._next - start) - this._bitsLeft;

  /// <summary>How many bits this reader is ahead of <paramref name="origin"/>.</summary>
  public readonly int BitsAheadOf(in NikonHeBitReader origin) => origin._bitsLeft - this._bitsLeft + 8 * (this._next - origin._next);

  /// <summary>The next <paramref name="count"/> bits (at most 32) as an unsigned number.</summary>
  public uint Read(int count) {
    var value = (uint)(this._window >> (64 - count));
    this._window <<= count;
    this._bitsLeft -= count;
    this._Fill();
    return value;
  }

  /// <summary>Skips <paramref name="count"/> bits, however many.</summary>
  public void Skip(int count) {
    var words = count >> 5;
    if (words > 2) {
      this._next += 4 * (words - 2);
      words = 2;
    }

    while (words-- > 0) {
      this._window <<= 32;
      this._bitsLeft -= 32;
      this._Fill();
    }

    this._window <<= count & 0x1F;
    this._bitsLeft -= count & 0x1F;
    this._Fill();
  }

  /// <summary>Skips to the next multiple of <paramref name="bits"/> (a power of two) as the window counts it.</summary>
  public void Align(int bits) {
    var skip = (bits - 1) & this._bitsLeft;
    if (skip == 0)
      return;

    this._window <<= skip;
    this._bitsLeft -= skip;
    this._Fill();
  }

  /// <summary>
  /// A signed unary residual: as many one bits as the magnitude (at most 15), a terminating zero,
  /// then for a nonzero magnitude a sign bit (1 negative).
  /// </summary>
  public int ReadUnarySigned() {
    if ((this._Peek(8) & 0xFE) == 0xFE) {
      var magnitude = 7;
      this._window <<= 7;
      this._bitsLeft -= 7;
      this._Fill();
      while (magnitude < 15 && this.Read(1) != 0)
        ++magnitude;
      return this.Read(1) != 0 ? -magnitude : magnitude;
    }

    int value = NikonHeTables.UnarySigned[this._Peek(8)];
    var length = Math.Abs(value) + 2 - (value == 0 ? 1 : 0);
    this._window <<= length;
    this._bitsLeft -= length;
    this._Fill();
    return value;
  }

  /// <summary>An unsigned unary number: the count of one bits before the next zero, within the window.</summary>
  public int ReadUnaryUnsigned() {
    var length = 1;
    while (length <= this._bitsLeft && (this._Peek(length) & 1) != 0)
      ++length;
    this._window <<= length;
    this._bitsLeft -= length;
    this._Fill();
    return length - 1;
  }

  /// <summary>
  /// The magnitudes of one code group of four coefficients, their bitplanes interleaved most
  /// significant first, reconstructed by the deadzone quantiser and scaled up by the wavelet's
  /// fractional bits.
  /// </summary>
  public void ReadDeadzoneMagnitudes(Span<int> coefficients, int bitplanes, int truncation, int scale) {
    this._ReadBitplanes(coefficients, bitplanes);
    var midpoint = truncation != 0 ? 1u << (truncation - 1) : 0u;
    for (var i = 0; i < 4; ++i)
      if (coefficients[i] != 0)
        coefficients[i] = (int)((((uint)coefficients[i] << truncation) | midpoint) << scale);
  }

  /// <summary>As <see cref="ReadDeadzoneMagnitudes"/>, preceded by the group's four sign bits.</summary>
  public void ReadDeadzone(Span<int> coefficients, int bitplanes, int truncation, int scale) {
    var signs = this;
    this.Skip(4);
    this.ReadDeadzoneMagnitudes(coefficients, bitplanes, truncation, scale);
    _ApplySigns(coefficients, ref signs);
  }

  /// <summary>The magnitudes of one code group reconstructed by the uniform quantiser.</summary>
  public void ReadUniformMagnitudes(Span<int> coefficients, int bitplanes, int truncation, int scale) {
    if (bitplanes > NikonHeTables.UniformReciprocal.Length)
      throw new InvalidDataException($"A Nikon High Efficiency code group states {bitplanes} bitplanes, more than the uniform quantiser defines.");

    this._ReadBitplanes(coefficients, bitplanes);
    var reciprocal = NikonHeTables.UniformReciprocal[bitplanes - 1];
    for (var i = 0; i < 4; ++i)
      coefficients[i] = (int)(((uint)coefficients[i] * reciprocal >> (16 - truncation)) << scale);
  }

  /// <summary>As <see cref="ReadUniformMagnitudes"/>, preceded by the group's four sign bits.</summary>
  public void ReadUniform(Span<int> coefficients, int bitplanes, int truncation, int scale) {
    var signs = this;
    this.Skip(4);
    this.ReadUniformMagnitudes(coefficients, bitplanes, truncation, scale);
    _ApplySigns(coefficients, ref signs);
  }

  private static void _ApplySigns(Span<int> coefficients, ref NikonHeBitReader signs) {
    for (var i = 0; i < 4; ++i)
      if (signs.Read(1) != 0 && coefficients[i] != 0)
        coefficients[i] = -coefficients[i];
  }

  private void _ReadBitplanes(Span<int> coefficients, int bitplanes) {
    for (var bit = 0; bit < bitplanes; ++bit)
      for (var i = 0; i < 4; ++i)
        coefficients[i] = (int)(((uint)coefficients[i] << 1) | this.Read(1));
  }

  private readonly uint _Peek(int count) => (uint)(this._window >> (64 - count));

  private void _Fill() {
    if (this._bitsLeft >= 32)
      return;

    ulong word = this._next >= this._end ? 0 : this._Word(this._next);
    this._window |= word << (32 - this._bitsLeft);
    this._next += 4;
    this._bitsLeft += 32;
  }

  /// <summary>The big-endian word at a byte offset; bytes outside the strip read as zero.</summary>
  private readonly uint _Word(int at) {
    var data = this._data;
    if (at >= 0 && at + 4 <= data.Length)
      return (uint)(data[at] << 24 | data[at + 1] << 16 | data[at + 2] << 8 | data[at + 3]);

    var word = 0u;
    for (var i = 0; i < 4; ++i)
      word = word << 8 | ((uint)(at + i) < (uint)data.Length ? data[at + i] : 0u);
    return word;
  }
}
