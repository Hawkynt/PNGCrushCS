using System;
using System.Buffers.Binary;
using System.IO;

namespace FileFormat.Pgf.Codec;

/// <summary>
/// Reads PGF macro blocks: a 16-bit word count, in ROI files a 16-bit block header, then the
/// bit-plane coded block of up to <see cref="BufferSize"/> wavelet coefficients.
/// </summary>
/// <remarks>Converted from libpgf's <c>CDecoder</c> and <c>CDecoder::CMacroBlock</c> (LGPL-2.1-or-later).</remarks>
internal sealed class PgfMacroBlockDecoder {

  /// <summary>Coefficients a macro block holds.</summary>
  public const int BufferSize = 16384;

  /// <summary>Bits of the run-length block length fields.</summary>
  public const int RlBlockSizeLength = 15;

  /// <summary>Bits of the bit-plane count.</summary>
  private const int _MAX_BIT_PLANES_LOG = 5;

  /// <summary>Bit planes a 32-bit build codes at most; a stored count of zero means one more.</summary>
  private const int _MAX_BIT_PLANES = 31;

  private const uint _CODE_BUFFER_BIT_LENGTH = BufferSize * PgfBits.WordWidth;

  private readonly byte[] _data;
  private readonly bool _roi;
  private int _position;

  private readonly int[] _value = new int[BufferSize];
  private readonly uint[] _code = new uint[BufferSize + 4]; // slack for reads just past a checked position
  private readonly bool[] _significant = new bool[BufferSize + 1];
  private int _bufferSize;
  private int _valuePosition;

  public PgfMacroBlockDecoder(byte[] data, int position, bool roi) {
    this._data = data;
    this._position = position;
    this._roi = roi;
  }

  /// <summary>The byte after the last block read.</summary>
  public int Position => this._position;

  /// <summary>Dequantizes the next coefficient into <paramref name="band"/>, reading a block when the current one is spent.</summary>
  public void Next(int[] band, int index, int quantParam) {
    if (this._valuePosition >= this._bufferSize)
      this.ReadBlock();

    if (this._valuePosition >= BufferSize)
      throw new InvalidDataException("PGF macro block overrun.");

    band[index] = this._value[this._valuePosition++] << quantParam;
  }

  /// <summary>Reads and decodes the next macro block.</summary>
  public void ReadBlock() {
    if (this._position + 2 > this._data.Length)
      throw new InvalidDataException("PGF data ends before a macro block.");

    var wordLength = BinaryPrimitives.ReadUInt16LittleEndian(this._data.AsSpan(this._position));
    this._position += 2;
    if (wordLength > BufferSize)
      throw new InvalidDataException($"PGF macro block of {wordLength} words exceeds the {BufferSize}-word buffer.");

    var bufferSize = BufferSize;
    if (this._roi) {
      if (this._position + 2 > this._data.Length)
        throw new InvalidDataException("PGF data ends inside a block header.");

      bufferSize = BinaryPrimitives.ReadUInt16LittleEndian(this._data.AsSpan(this._position)) & 0x7FFF;
      this._position += 2;
      if (bufferSize > BufferSize)
        throw new InvalidDataException("PGF block header names more coefficients than a buffer holds.");
    }

    var byteLength = wordLength * 4;
    if (this._position + byteLength > this._data.Length)
      throw new InvalidDataException("PGF data ends inside a macro block.");

    var source = this._data.AsSpan(this._position, byteLength);
    for (var i = 0; i < wordLength; ++i)
      this._code[i] = BinaryPrimitives.ReadUInt32LittleEndian(source[(i * 4)..]);

    Array.Clear(this._code, wordLength, this._code.Length - wordLength);
    this._position += byteLength;
    this._bufferSize = bufferSize;
    this._BitplaneDecode();
  }

  // Buffer   ::= <nPlanes>(5 bits) foreach(plane i): Plane[i]
  // Plane[i] ::= [ Sig1 | Sig2 ] [DWORD alignment] refBits
  // Sig1     ::= 1 <codeLen>(15 bits) codedSigAndSignBits
  // Sig2     ::= 0 <sigLen>(15 bits) [Sign1 | Sign2 ] [DWORD alignment] sigBits
  // Sign1    ::= 1 <codeLen>(15 bits) codedSignBits
  // Sign2    ::= 0 <signLen>(15 bits) [DWORD alignment] signBits
  private void _BitplaneDecode() {
    var bufferSize = (uint)this._bufferSize;
    this._valuePosition = 0;
    Array.Clear(this._significant, 0, (int)bufferSize);
    this._significant[bufferSize] = true;
    Array.Clear(this._value);

    var planes = PgfBits.GetValue(this._code, 0, _MAX_BIT_PLANES_LOG);
    var codePos = (uint)_MAX_BIT_PLANES_LOG;
    if (planes == 0)
      planes = _MAX_BIT_PLANES + 1;

    var planeMask = 1 << (int)(planes - 1);
    for (var plane = (int)planes - 1; plane >= 0; --plane) {
      uint sigLength;

      // Malformed data may push the position past the buffer; libpgf stops decoding there.
      if (codePos + RlBlockSizeLength >= _CODE_BUFFER_BIT_LENGTH)
        return;

      if (PgfBits.Get(this._code, codePos)) {
        ++codePos;
        var codeLength = PgfBits.GetValue(this._code, codePos, RlBlockSizeLength);
        var sigPos = codePos + RlBlockSizeLength;
        codePos = PgfBits.AlignWord(sigPos + codeLength);
        if (sigPos + bufferSize > _CODE_BUFFER_BIT_LENGTH || codePos + bufferSize > _CODE_BUFFER_BIT_LENGTH)
          return;

        sigLength = this._ComposeRunLengthCoded(bufferSize, planeMask, sigPos, codePos >> PgfBits.WordWidthLog);
      } else {
        ++codePos;
        sigLength = PgfBits.GetValue(this._code, codePos, RlBlockSizeLength);
        codePos += RlBlockSizeLength;
        if (codePos + RlBlockSizeLength >= _CODE_BUFFER_BIT_LENGTH)
          return;

        if (PgfBits.Get(this._code, codePos)) {
          ++codePos;
          var codeLength = PgfBits.GetValue(this._code, codePos, RlBlockSizeLength);
          var signPos = codePos + RlBlockSizeLength;
          var sigPos = PgfBits.AlignWord(signPos + codeLength);
          codePos = PgfBits.AlignWord(sigPos + sigLength);
          if (sigPos + bufferSize > _CODE_BUFFER_BIT_LENGTH || signPos + bufferSize > _CODE_BUFFER_BIT_LENGTH || codePos + bufferSize > _CODE_BUFFER_BIT_LENGTH)
            return;

          sigLength = this._ComposeRunLengthSigns(bufferSize, planeMask, sigPos, codePos, signPos);
        } else {
          ++codePos;
          var signLength = PgfBits.GetValue(this._code, codePos, RlBlockSizeLength);
          var signPos = PgfBits.AlignWord(codePos + RlBlockSizeLength);
          var sigPos = PgfBits.AlignWord(signPos + signLength);
          codePos = PgfBits.AlignWord(sigPos + sigLength);
          if (sigPos + bufferSize > _CODE_BUFFER_BIT_LENGTH || signPos + bufferSize > _CODE_BUFFER_BIT_LENGTH || codePos + bufferSize > _CODE_BUFFER_BIT_LENGTH)
            return;

          sigLength = this._ComposePlain(bufferSize, planeMask, sigPos, codePos, signPos);
        }
      }

      codePos = PgfBits.AlignWord(codePos + bufferSize - sigLength);
      planeMask >>= 1;
    }
  }

  private void _SetBit(uint pos, int planeMask) {
    if (this._value[pos] >= 0)
      this._value[pos] |= planeMask;
    else
      this._value[pos] -= planeMask;
  }

  private void _SetSign(uint pos, bool negative) {
    if (negative)
      this._value[pos] = -this._value[pos];
  }

  /// <summary>Counts the not yet significant coefficients from <paramref name="valuePos"/>, using the sentinel at the end.</summary>
  private uint _InsignificantRun(uint valuePos) {
    var end = valuePos;
    while (!this._significant[end])
      ++end;

    return end - valuePos;
  }

  /// <summary>Significance, sign and refinement bits each stored as plain bit sets.</summary>
  private uint _ComposePlain(uint bufferSize, int planeMask, uint sigBase, uint refBase, uint signBase) {
    uint valuePos = 0, signPos = 0, refPos = 0, sigPos = 0;
    while (valuePos < bufferSize) {
      var sigEnd = this._InsignificantRun(valuePos) + sigPos;
      while (sigPos < sigEnd) {
        var zeros = PgfBits.CountZeros(this._code, sigBase + sigPos, sigEnd - sigPos);
        sigPos += zeros;
        valuePos += zeros;
        if (sigPos < sigEnd) {
          this._SetBit(valuePos, planeMask);
          this._SetSign(valuePos, PgfBits.Get(this._code, signBase + signPos++));
          this._significant[valuePos++] = true;
          ++sigPos;
        }
      }

      if (valuePos < bufferSize) {
        if (PgfBits.Get(this._code, refBase + refPos))
          this._SetBit(valuePos, planeMask);

        ++refPos;
        ++valuePos;
      }
    }

    return sigPos;
  }

  /// <summary>
  /// Significance and sign bits run-length coded together: a 0 stands for a run of 2^k zeros, a 1
  /// is followed by a k-bit count of zeros before a significant coefficient and then its sign.
  /// </summary>
  private uint _ComposeRunLengthCoded(uint bufferSize, int planeMask, uint codePos, uint refWord) {
    uint valuePos = 0, refPos = 0, sigPos = 0;
    var k = 3u;
    var runLength = 1u << (int)k;
    uint rest = 0;
    var setOne = false;
    var refBase = refWord << PgfBits.WordWidthLog;
    while (valuePos < bufferSize) {
      var sigEnd = this._InsignificantRun(valuePos) + sigPos;
      while (sigPos < sigEnd) {
        if (codePos > _CODE_BUFFER_BIT_LENGTH)
          return sigPos;

        if (rest != 0 || setOne) {
          sigPos += rest;
          valuePos += rest;
          rest = 0;
        } else if (PgfBits.Get(this._code, codePos++)) {
          if (k > 0) {
            var count = PgfBits.GetValue(this._code, codePos, k);
            codePos += k;
            sigPos += count;
            valuePos += count;
            --k;
            runLength >>= 1;
          }

          setOne = true;
        } else {
          sigPos += runLength;
          valuePos += runLength;
          if (k < PgfBits.WordWidth) {
            ++k;
            runLength <<= 1;
          }
        }

        if (sigPos < sigEnd) {
          if (setOne) {
            setOne = false;
            this._SetBit(valuePos, planeMask);
            this._SetSign(valuePos, PgfBits.Get(this._code, codePos++));
            this._significant[valuePos++] = true;
            ++sigPos;
          }
        } else {
          rest = sigPos - sigEnd;
          sigPos = sigEnd;
          valuePos -= rest;
        }
      }

      if (valuePos < bufferSize) {
        if (PgfBits.Get(this._code, refBase + refPos))
          this._SetBit(valuePos, planeMask);

        ++refPos;
        ++valuePos;
      }
    }

    return sigPos;
  }

  /// <summary>
  /// Plain significance bits with run-length coded signs: a 1 stands for a run of 2^k negative
  /// signs, a 0 is followed by a k-bit count of negative signs that a positive one ends.
  /// </summary>
  private uint _ComposeRunLengthSigns(uint bufferSize, int planeMask, uint sigBase, uint refBase, uint signPos) {
    uint valuePos = 0, refPos = 0, sigPos = 0, count = 0;
    var k = 0u;
    var runLength = 1u;
    var signBit = false;
    var zeroAfterRun = false;
    while (valuePos < bufferSize) {
      var sigEnd = this._InsignificantRun(valuePos) + sigPos;
      while (sigPos < sigEnd) {
        if (signPos > _CODE_BUFFER_BIT_LENGTH)
          return sigPos;

        var zeros = PgfBits.CountZeros(this._code, sigBase + sigPos, sigEnd - sigPos);
        sigPos += zeros;
        valuePos += zeros;
        if (sigPos >= sigEnd)
          continue;

        this._SetBit(valuePos, planeMask);
        if (count == 0) {
          if (zeroAfterRun) {
            signBit = false;
            zeroAfterRun = false;
          } else if (PgfBits.Get(this._code, signPos++)) {
            count = runLength - 1;
            signBit = true;
            if (k < PgfBits.WordWidth) {
              ++k;
              runLength <<= 1;
            }
          } else {
            if (k > 0) {
              count = PgfBits.GetValue(this._code, signPos, k);
              signPos += k;
              --k;
              runLength >>= 1;
            }

            if (count > 0) {
              --count;
              signBit = true;
              zeroAfterRun = true;
            } else
              signBit = false;
          }
        } else
          --count;

        this._SetSign(valuePos, signBit);
        this._significant[valuePos++] = true;
        ++sigPos;
      }

      if (valuePos < bufferSize) {
        if (PgfBits.Get(this._code, refBase + refPos))
          this._SetBit(valuePos, planeMask);

        ++refPos;
        ++valuePos;
      }
    }

    return sigPos;
  }
}
