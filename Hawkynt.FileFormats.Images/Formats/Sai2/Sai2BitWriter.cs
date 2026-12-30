using System;
using System.Collections.Generic;
using System.Numerics;

namespace FileFormat.Sai2;

/// <summary>Writes the differences between neighbours the way <see cref="Sai2BitReader"/> reads them.</summary>
internal sealed class Sai2BitWriter {

  /// <summary>One less than the bits could say; the application does it so.</summary>
  private const int _LongestRun = Sai2BitReader.ShortestRun + (1 << Sai2BitReader.RunBits) - 2;

  private readonly List<byte> _data = [];
  private ulong _bits;
  private int _count;

  /// <summary>Writes one channel of a row or block.</summary>
  public void Write(ReadOnlySpan<short> values) {
    for (var i = 0; i < values.Length;) {
      if (values[i] == 0) {
        var run = values[i..Math.Min(values.Length, i + _LongestRun)].IndexOfAnyExcept((short)0);
        if (run < 0)
          run = Math.Min(values.Length - i, _LongestRun);
        if (run >= Sai2BitReader.ShortestRun) {
          this._PutCode(Sai2BitReader.RunCode);
          this._Put(run - Sai2BitReader.ShortestRun, Sai2BitReader.RunBits);
          i += run;
          continue;
        }

        this._PutCode(0);
        ++i;
        continue;
      }

      var size = Math.Abs((int)values[i]) + 1;
      var code = BitOperations.Log2((uint)size);
      this._PutCode(code);
      this._Put(size - (1 << code), code);
      this._Put(values[i++] < 0 ? 1 : 0, 1);
    }
  }

  /// <summary>Fills the last byte up with zeros and gives all of them away.</summary>
  public byte[] Finish() {
    if (this._count > 0)
      this._data.Add((byte)this._bits);
    (this._bits, this._count) = (0, 0);
    var result = this._data.ToArray();
    this._data.Clear();
    return result;
  }

  private void _PutCode(int code) => this._Put((code % 2 * 2 + 1) << code / 2, code / 2 + 2);

  private void _Put(int value, int count) {
    this._bits |= (ulong)(uint)value << this._count;
    this._count += count;
    for (; this._count >= 8; this._count -= 8) {
      this._data.Add((byte)this._bits);
      this._bits >>= 8;
    }
  }
}
