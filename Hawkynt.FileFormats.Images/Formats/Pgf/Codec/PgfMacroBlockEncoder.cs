using System;
using System.Collections.Generic;
using System.IO;

namespace FileFormat.Pgf.Codec;

/// <summary>
/// Collects wavelet coefficients into macro blocks of <see cref="PgfMacroBlockDecoder.BufferSize"/>
/// values and bit-plane codes each full block, as libpgf's single-threaded encoder does.
/// </summary>
/// <remarks>Converted from libpgf's <c>CEncoder</c> and <c>CEncoder::CMacroBlock</c> (LGPL-2.1-or-later).</remarks>
internal sealed class PgfMacroBlockEncoder {

  private const int _BUFFER_SIZE = PgfMacroBlockDecoder.BufferSize;
  private const int _RL_LENGTH = PgfMacroBlockDecoder.RlBlockSizeLength;
  private const uint _MAX_CODE_LENGTH = (1u << _RL_LENGTH) - 1;
  private const int _MAX_BIT_PLANES_LOG = 5;
  private const int _MAX_BIT_PLANES = 31;
  private const int _BUFFER_WORDS = _BUFFER_SIZE / PgfBits.WordWidth;

  private readonly MemoryStream _output;
  private readonly uint[] _levelLength;
  private readonly int _levels;

  private readonly int[] _value = new int[_BUFFER_SIZE];
  private readonly uint[] _code = new uint[_BUFFER_SIZE + 1];
  private readonly bool[] _significant = new bool[_BUFFER_SIZE + 1];
  private readonly uint[] _sigBits = new uint[_BUFFER_WORDS];
  private readonly uint[] _refBits = new uint[_BUFFER_WORDS];
  private readonly uint[] _signBits = new uint[_BUFFER_WORDS];
  private int _valuePosition;
  private uint _maxAbsValue;
  private uint _codePosition;
  private int _lastLevelIndex = -1;
  private int _currentLevelIndex;
  private long _bufferStart;

  public PgfMacroBlockEncoder(MemoryStream output, int levels) {
    this._output = output;
    this._levels = levels;
    this._levelLength = new uint[levels];
    this._bufferStart = output.Position;
  }

  /// <summary>Bytes each level took, highest level first.</summary>
  public IReadOnlyList<uint> LevelLengths => this._levelLength;

  /// <summary>Appends one coefficient, coding the block first when it is full.</summary>
  public void Write(int value) {
    if (this._valuePosition == _BUFFER_SIZE)
      this._EncodeBuffer();

    this._value[this._valuePosition++] = value;
    var magnitude = (uint)Math.Abs((long)value);
    if (magnitude > this._maxAbsValue)
      this._maxAbsValue = magnitude;
  }

  /// <summary>Marks the end of the level being written; <paramref name="currentLevel"/> is the level that comes next.</summary>
  public void EndLevel(int currentLevel) => this._lastLevelIndex = this._levels - currentLevel - 1;

  /// <summary>Pads and codes the final, partly filled block.</summary>
  public void Flush() {
    if (this._valuePosition <= 0)
      return;

    Array.Clear(this._value, this._valuePosition, _BUFFER_SIZE - this._valuePosition);
    this._valuePosition = _BUFFER_SIZE;
    this._EncodeBuffer();
  }

  private void _EncodeBuffer() {
    this._BitplaneEncode(_BUFFER_SIZE);
    var wordLength = (ushort)PgfBits.Words(this._codePosition);
    Span<byte> two = stackalloc byte[2];
    System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(two, wordLength);
    this._output.Write(two);
    Span<byte> four = stackalloc byte[4];
    for (var i = 0; i < wordLength; ++i) {
      System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(four, this._code[i]);
      this._output.Write(four);
    }

    this._levelLength[this._currentLevelIndex] += (uint)(this._output.Position - this._bufferStart);
    this._currentLevelIndex = this._lastLevelIndex + 1;
    if (this._currentLevelIndex >= this._levels)
      this._currentLevelIndex = this._levels - 1;

    this._bufferStart = this._output.Position;
    this._valuePosition = 0;
    this._maxAbsValue = 0;
  }

  private int _NumberOfBitplanes() {
    if (this._maxAbsValue == 0)
      return 1;

    var count = 0;
    for (var v = this._maxAbsValue; v > 0; v >>= 1)
      ++count;

    return count == _MAX_BIT_PLANES + 1 ? 0 : count;
  }

  private void _BitplaneEncode(int size) {
    var bufferSize = (uint)size;
    Array.Clear(this._significant, 0, size);
    this._significant[bufferSize] = true;
    Array.Clear(this._code, 0, size);
    // Sign and refinement words are reused across planes without clearing, exactly as libpgf does:
    // the bits past each plane's length are copied along, so clearing them would change the output.
    Array.Clear(this._refBits);
    Array.Clear(this._signBits);
    this._codePosition = 0;

    var planes = this._NumberOfBitplanes();
    PgfBits.SetValue(this._code, 0, (uint)planes, _MAX_BIT_PLANES_LOG);
    this._codePosition += _MAX_BIT_PLANES_LOG;
    if (planes == 0)
      planes = _MAX_BIT_PLANES + 1;

    var planeMask = 1u << (planes - 1);
    for (var plane = planes - 1; plane >= 0; --plane) {
      Array.Clear(this._sigBits);
      var sigLength = this._DecomposeBitplane(bufferSize, planeMask, this._codePosition + _RL_LENGTH + 1, out var signLength, out var codeLength);
      uint wordPos;
      if (sigLength > 0 && codeLength <= _MAX_CODE_LENGTH && codeLength < PgfBits.AlignWord(sigLength) + PgfBits.AlignWord(signLength) + 2 * _RL_LENGTH) {
        // Run-length coding of significance and signs together pays.
        PgfBits.Set(this._code, this._codePosition++);
        PgfBits.SetValue(this._code, this._codePosition, codeLength, _RL_LENGTH);
        this._codePosition += _RL_LENGTH + codeLength;
      } else {
        PgfBits.Clear(this._code, this._codePosition++);
        PgfBits.SetValue(this._code, this._codePosition, sigLength, _RL_LENGTH);
        this._codePosition += _RL_LENGTH;

        var useRunLength = signLength != 0;
        if (useRunLength)
          codeLength = this._RunLengthSigns(this._codePosition + _RL_LENGTH + 1, signLength);

        if (useRunLength && codeLength <= _MAX_CODE_LENGTH && codeLength < signLength) {
          PgfBits.Set(this._code, this._codePosition++);
          PgfBits.SetValue(this._code, this._codePosition, codeLength, _RL_LENGTH);
          wordPos = PgfBits.Words(this._codePosition + _RL_LENGTH + codeLength);
        } else {
          PgfBits.Clear(this._code, this._codePosition++);
          PgfBits.SetValue(this._code, this._codePosition, signLength, _RL_LENGTH);
          wordPos = PgfBits.Words(this._codePosition + _RL_LENGTH);
          var signWords = PgfBits.Words(signLength);
          for (var k = 0u; k < signWords; ++k)
            this._code[wordPos++] = this._signBits[k];
        }

        var sigWords = PgfBits.Words(sigLength);
        for (var k = 0u; k < sigWords; ++k)
          this._code[wordPos++] = this._sigBits[k];

        this._codePosition = wordPos << PgfBits.WordWidthLog;
      }

      wordPos = PgfBits.Words(this._codePosition);
      var refWords = PgfBits.Words(bufferSize - sigLength);
      for (var k = 0u; k < refWords; ++k)
        this._code[wordPos++] = this._refBits[k];

      this._codePosition = wordPos << PgfBits.WordWidthLog;
      planeMask >>= 1;
    }
  }

  private bool _BitAt(uint pos, uint planeMask) => ((uint)Math.Abs((long)this._value[pos]) & planeMask) != 0;

  /// <summary>
  /// Splits one bit plane into significance, refinement and sign bit sets and, speculatively, writes
  /// the run-length code of significance and signs into the code buffer at <paramref name="codePos"/>.
  /// </summary>
  private uint _DecomposeBitplane(uint bufferSize, uint planeMask, uint codePos, out uint signLength, out uint codeLength) {
    uint sigPos = 0, valuePos = 0, refPos = 0, count = 0;
    signLength = 0;
    var start = codePos;
    var k = 3u;
    var runLength = 1u << (int)k;
    while (valuePos < bufferSize) {
      var valueEnd = valuePos;
      while (!this._significant[valueEnd])
        ++valueEnd;

      while (valuePos < valueEnd) {
        if (this._BitAt(valuePos, planeMask)) {
          PgfBits.Set(this._code, codePos++);
          if (k > 0) {
            PgfBits.SetValue(this._code, codePos, count, k);
            codePos += k;
            --k;
            runLength >>= 1;
          }

          if (this._value[valuePos] < 0) {
            PgfBits.Set(this._signBits, signLength++);
            PgfBits.Set(this._code, codePos++);
          } else {
            PgfBits.Clear(this._signBits, signLength++);
            PgfBits.Clear(this._code, codePos++);
          }

          PgfBits.Set(this._sigBits, sigPos++);
          this._significant[valuePos] = true;
          count = 0;
        } else {
          ++count;
          if (count == runLength) {
            PgfBits.Clear(this._code, codePos++);
            if (k < PgfBits.WordWidth) {
              ++k;
              runLength <<= 1;
            }

            count = 0;
          }

          ++sigPos;
        }

        ++valuePos;
      }

      if (valuePos < bufferSize) {
        if (this._BitAt(valuePos++, planeMask))
          PgfBits.Set(this._refBits, refPos);
        else
          PgfBits.Clear(this._refBits, refPos);

        ++refPos;
      }
    }

    PgfBits.Set(this._code, codePos++);
    if (k > 0) {
      PgfBits.SetValue(this._code, codePos, count, k);
      codePos += k;
    }

    PgfBits.Set(this._code, codePos++);
    codeLength = codePos - start;
    return sigPos;
  }

  private uint _RunLengthSigns(uint codePos, uint signLength) {
    var start = codePos;
    var k = 0u;
    var runLength = 1u;
    uint signPos = 0;
    while (signPos < signLength) {
      var count = PgfBits.CountOnes(this._signBits, signPos, Math.Min(runLength, signLength - signPos));
      if (count == runLength) {
        signPos += count;
        PgfBits.Set(this._code, codePos++);
        if (k < PgfBits.WordWidth) {
          ++k;
          runLength <<= 1;
        }
      } else {
        signPos += count + 1;
        PgfBits.Clear(this._code, codePos++);
        if (k > 0) {
          PgfBits.SetValue(this._code, codePos, count, k);
          codePos += k;
          --k;
          runLength >>= 1;
        }
      }
    }

    return codePos - start;
  }
}
