using System;
using System.IO;
using System.Numerics;

namespace FileFormat.Sai2;

/// <summary>Reads the differences between neighbours, a number of bits each, from the lowest bit of a byte to the highest.</summary>
internal ref struct Sai2BitReader(ReadOnlySpan<byte> data) {

  /// <summary>The code that stands for several neighbours without a difference.</summary>
  public const int RunCode = 15;

  public const int RunBits = 7;

  /// <summary>Fewer than this are written one by one.</summary>
  public const int ShortestRun = 8;

  private readonly ReadOnlySpan<byte> _data = data;
  private ulong _bits;
  private int _count;
  private int _at;

  /// <summary>How many bytes were read, the one that was begun included.</summary>
  public readonly int BytesRead => this._at - this._count / 8;

  /// <summary>Reads as many differences as fit into the target, one channel of a row or block.</summary>
  public void Read(scoped Span<short> target) {
    for (var i = 0; i < target.Length;) {
      while (this._count <= 56 && this._at < this._data.Length) {
        this._bits |= (ulong)this._data[this._at++] << this._count;
        this._count += 8;
      }

      var zeros = BitOperations.TrailingZeroCount(this._bits | 1UL << 63);
      var code = 2 * zeros + (int)(this._bits >> zeros + 1 & 1);
      if (code > RunCode)
        throw _Damaged();

      this._Skip(zeros + 2);
      if (code == 0) {
        target[i++] = 0;
        continue;
      }

      if (code == RunCode) {
        var run = this._Take(RunBits) + ShortestRun;
        if (run > target.Length - i)
          throw _Damaged();

        target.Slice(i, run).Clear();
        i += run;
        continue;
      }

      var size = (1 << code | this._Take(code)) - 1;
      target[i++] = (short)(this._Take(1) == 0 ? size : -size);
    }
  }

  private int _Take(int count) {
    var result = (int)(this._bits & (1UL << count) - 1);
    this._Skip(count);
    return result;
  }

  private void _Skip(int count) {
    this._bits >>= count;
    this._count -= count;
    if (this._count < 0)
      throw _Damaged();
  }

  private static InvalidDataException _Damaged() => new("The packed pixels of the document are damaged.");
}
