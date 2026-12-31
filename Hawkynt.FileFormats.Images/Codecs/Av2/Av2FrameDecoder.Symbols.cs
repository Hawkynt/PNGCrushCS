using System;
using static FileFormat.Codecs.Av2.Av2Math;
using System.IO;
using System.Numerics;
using System.Runtime.CompilerServices;

namespace FileFormat.Codecs.Av2;

internal sealed partial class Av2FrameDecoder {
  private const int _ValueShift = 48;

  private byte[] _symbolData = [];
  private int _symbolPosition;
  private int _symbolEnd;
  private ulong _symbolWindow;
  private uint _symbolRange;
  private int _symbolSpareBits;
  private ushort[] _tileCdf = new ushort[Av2CdfLayout.Length];

  private void _InitSymbol(int size) {
    this._reader.AlignToByte();
    var start = this._reader.Position >> 3;
    if (size <= 0 || start + size > this._reader.EndOfData >> 3)
      throw new InvalidDataException("An AV2 tile is longer than its unit.");

    this._symbolData = this._reader.Data;
    this._symbolPosition = start;
    this._symbolEnd = start + size;
    this._symbolWindow = 0;
    this._symbolSpareBits = -15;
    this._symbolRange = 1 << 15;
    this._RefillSymbolWindow();
    this._cdf.CopyTo(this._tileCdf, 0);
  }

  private void _RefillSymbolWindow() {
    // the window holds the inverted bits; behind the end of the tile zeros follow, which are ones here
    while (this._symbolSpareBits <= 40) {
      var next = this._symbolPosition < this._symbolEnd ? this._symbolData[this._symbolPosition] : (byte)0;
      ++this._symbolPosition;
      this._symbolWindow |= (ulong)(byte)~next << (_ValueShift - 8 - this._symbolSpareBits);
      this._symbolSpareBits += 8;
    }

    if (this._symbolPosition - this._symbolEnd > 4096)
      throw new InvalidDataException("An AV2 tile ends early.");
  }

  [MethodImpl(MethodImplOptions.AggressiveInlining)]
  private void _DropSymbolBits(int bits) {
    this._symbolWindow <<= bits;
    this._symbolSpareBits -= bits;
    if (this._symbolSpareBits < 0)
      this._RefillSymbolWindow();
  }

  private int _ReadLiteral(int bits) {
    this._frameSymbolCount += bits;
    var result = 0;
    for (var i = 0; i < bits; ++i) {
      var split = (ulong)(this._symbolRange >> 1) << _ValueShift;
      result <<= 1;
      if (this._symbolWindow < split)
        ++result;
      else
        this._symbolWindow -= split;

      this._DropSymbolBits(1);
    }

    return result;
  }

  private int _ReadNonSymmetric(int range) {
    var width = FloorLog2(range) + 1;
    var small = (1 << width) - range;
    var value = this._ReadLiteral(width - 1);
    return value < small ? value : (value << 1) - small + this._ReadLiteral(1);
  }

  private bool _ReadSymbolFlag(int offset) => this._ReadSymbol(offset, 2) != 0;

  private int _ReadSymbol(int offset, int count) {
    ++this._frameSymbolCount;
    var cdf = this._tileCdf.AsSpan(offset, count + 1);
    var increments = Av2SymbolTables.Increments.Slice((count - 2) * 8, 8);
    var value = (uint)(this._symbolWindow >> _ValueShift);
    var range = this._symbolRange >> 8;
    var current = this._symbolRange;
    uint previous;
    var symbol = -1;
    do {
      ++symbol;
      previous = current;
      var frequency = symbol == count - 1 ? 0u : (uint)(32768 - cdf[symbol]);
      var probability = ((frequency >> Av2Constants.EcProbShift) << 4) + (uint)increments[symbol];
      current = ((range * probability) >> 7) << 3;
    } while (value < current);

    var newRange = previous - current;
    if (newRange == 0)
      throw new InvalidDataException("The AV2 symbol decoder lost its range.");

    this._symbolWindow -= (ulong)current << _ValueShift;
    var bits = BitOperations.LeadingZeroCount(newRange) - 16;
    this._symbolRange = newRange << bits;
    this._DropSymbolBits(bits);
    if (this._disableCdfUpdate)
      return symbol;

    int uses = cdf[count];
    var interval = uses > 31 ? 2 : uses > 15 ? 1 : 0;
    var rate = 3 + interval + (count >= 4 ? 2 : 1) + Av2SymbolTables.RateAdjustments[cdf[count - 1] * 3 + interval];
    for (var i = 0; i < count - 1; ++i)
      if (i < symbol)
        cdf[i] -= (ushort)(cdf[i] >> rate);
      else
        cdf[i] += (ushort)((32768 - cdf[i]) >> rate);

    if (uses < 32)
      ++cdf[count];
    return symbol;
  }

  private void _ExitSymbol() {
    this._reader.Position = this._symbolEnd * 8;
    var log2 = Math.Min(3, FloorLog2(this._tileCols * this._tileRows));
    if (this._enableAvgCdf && this._avgCdfType) {
      if (this._tileNum < 1 << log2)
        this._AverageCdf(log2);
    } else if (this._tileNum == this._contextUpdateTileId)
      this._tileCdf.CopyTo(this._savedCdf, 0);
  }

  private void _AverageCdf(int log2) {
    var first = this._tileNum == 0;
    foreach (var (offset, count, stride) in Av2CdfLayout.Groups)
      for (var start = offset; start < offset + count * stride; start += stride) {
        var target = this._savedCdf.AsSpan(start, stride);
        var tile = this._tileCdf.AsSpan(start, stride);
        if (first) {
          target[..(stride - 2)].Fill(1 << 15);
          target[stride - 2] = tile[stride - 2];
          target[stride - 1] = 0;
        }

        for (var i = 0; i < stride - 2; ++i)
          target[i] -= (ushort)((32768 - tile[i]) >> log2);

        target[stride - 1] += (ushort)(tile[stride - 1] >> log2);
      }
  }

  private void _FrameEndUpdateCdf() {
    this._savedCdf.CopyTo(this._cdf, 0);
    foreach (var (offset, count, stride) in Av2CdfLayout.Groups)
      for (var last = offset + stride - 1; last < offset + count * stride; last += stride)
        this._cdf[last] = (ushort)((3 * this._cdf[last]) >> 2);
  }

  private void _BlendCdfs(int slot) {
    var saved = this._slots[slot]?.Cdf ?? throw _MissingReference();
    foreach (var (offset, count, stride) in Av2CdfLayout.Groups)
      for (var start = offset; start < offset + count * stride; start += stride) {
        for (var i = start; i < start + stride - 2; ++i)
          this._cdf[i] = (ushort)(32768 - ((32768 - saved[i] + 7 * (32768 - this._cdf[i]) + 4) >> 3));

        var last = start + stride - 1;
        this._cdf[last] = (ushort)((saved[last] + 7 * this._cdf[last] + 4) >> 3);
      }
  }

  private void _InitCoeffCdfs() => Av2CdfLayout.FillCoefficients(this._cdf, this._baseQIdx <= 90 ? 0 : this._baseQIdx <= 140 ? 1 : this._baseQIdx <= 190 ? 2 : 3);

  private void _InitNonCoeffCdfs() => Av2CdfLayout.FillOthers(this._cdf, this._reducedTxPartSet);

  private void _LoadCdfs(int slot) => (this._slots[slot]?.Cdf ?? throw _MissingReference()).CopyTo(this._cdf, 0);

  private int _ReadShellClass() {
    var second = this._shellSet;
    var context = this._mvCtx;
    return this._mvPrecision switch {
      0 => second ? this._ReadSymbol(Av2CdfLayout.JointShell0Class1 + context * 7, 6) : this._ReadSymbol(Av2CdfLayout.JointShell0Class0 + context * 6, 5),
      1 => second ? this._ReadSymbol(Av2CdfLayout.JointShell1Class1 + context * 7, 6) : this._ReadSymbol(Av2CdfLayout.JointShell1Class0 + context * 7, 6),
      3 => second ? this._ReadSymbol(Av2CdfLayout.JointShell3Class1 + context * 8, 7) : this._ReadSymbol(Av2CdfLayout.JointShell3Class0 + context * 8, 7),
      4 => second ? this._ReadSymbol(Av2CdfLayout.JointShell4Class1 + context * 9, 8) : this._ReadSymbol(Av2CdfLayout.JointShell4Class0 + context * 8, 7),
      5 => second ? this._ReadSymbol(Av2CdfLayout.JointShell5Class1 + context * 9, 8) : this._ReadSymbol(Av2CdfLayout.JointShell5Class0 + context * 9, 8),
      6 => second ? this._ReadSymbol(Av2CdfLayout.JointShell6Class1 + context * 9, 8) : this._ReadSymbol(Av2CdfLayout.JointShell6Class0 + context * 9, 8),
      _ => throw new InvalidDataException("An AV2 block uses a motion vector precision that is not coded."),
    };
  }
}
