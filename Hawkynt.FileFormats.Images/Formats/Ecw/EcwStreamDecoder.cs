using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;

namespace FileFormat.Ecw;

/// <summary>Reads the coefficients of one subband in one tile, or the directory of tiles, row by row.</summary>
internal ref struct EcwStreamDecoder {

  private const int _LEAF = 1 << 16;

  private readonly ReadOnlySpan<byte> _data;
  private readonly EcwEncoding _encoding;
  private readonly EcwModel? _model;
  private readonly List<(int First, int Second)>? _tree;
  private readonly int _root;
  private int _position = 1;
  private int _pendingZeros;
  private int _bits;
  private int _bitCount;
  private uint _low;
  private uint _range;
  private uint _current;
  private short _value;

  /// <param name="data">The stream and whatever follows it in its tile.</param>
  public EcwStreamDecoder(ReadOnlySpan<byte> data) {
    if (data.IsEmpty)
      throw new InvalidDataException("An ECW tile ends before one of its subbands.");

    this._data = data;
    this._encoding = (EcwEncoding)data[0];
    switch (this._encoding) {
      case EcwEncoding.Raw or EcwEncoding.Empty or EcwEncoding.ZeroRuns:
        break;
      case EcwEncoding.Prefix:
        this._tree = [];
        this._root = this._ReadTree(this._tree);
        break;
      case EcwEncoding.Arithmetic or EcwEncoding.ArithmeticDeltas:
        // The first byte carries nothing.
        this._position = 2;
        this._current = this._NextOrZero();
        this._low = this._current >> 1;
        this._range = 128;
        this._model = new();
        if (this._encoding == EcwEncoding.ArithmeticDeltas)
          this._value = (short)((this._DataByte() << 8) | this._DataByte());
        break;
      default:
        throw new InvalidDataException($"An ECW tile is packed in the unknown way {data[0]}.");
    }
  }

  public void Read(scoped Span<short> row) {
    switch (this._encoding) {
      case EcwEncoding.Empty:
        row.Clear();
        break;
      case EcwEncoding.Raw:
        foreach (ref var coefficient in row)
          coefficient = (short)this._Word();
        break;
      case EcwEncoding.ZeroRuns or EcwEncoding.Prefix:
        this._ReadWords(row);
        break;
      case EcwEncoding.Arithmetic:
        foreach (ref var coefficient in row)
          coefficient = (short)(this._DataByte() | (this._DataByte() << 8));
        break;
      default:
        foreach (ref var coefficient in row)
          coefficient = this._value += (sbyte)this._DataByte();
        break;
    }
  }

  private void _ReadWords(scoped Span<short> row) {
    while (!row.IsEmpty) {
      if (this._pendingZeros == 0) {
        var word = this._encoding == EcwEncoding.Prefix ? this._PrefixWord() : this._Word();
        if ((word & EcwWord.ZeroRun) == 0) {
          row[0] = EcwWord.ToCoefficient(word);
          row = row[1..];
          continue;
        }

        this._pendingZeros = word & ~EcwWord.ZeroRun;
        if (this._pendingZeros == 0)
          throw new InvalidDataException("An ECW tile has a run of no zeros.");
      }

      var zeros = Math.Min(this._pendingZeros, row.Length);
      row[..zeros].Clear();
      row = row[zeros..];
      this._pendingZeros -= zeros;
    }
  }

  private int _Word() {
    if (this._position > this._data.Length - 2)
      throw _TooShort();

    var word = BinaryPrimitives.ReadUInt16LittleEndian(this._data[this._position..]);
    this._position += 2;
    return word;
  }

  private uint _NextOrZero() => this._position < this._data.Length ? this._data[this._position++] : 0u;

  private int _ReadTree(List<(int First, int Second)> tree) {
    var mostNodes = this._Word();
    Stack<(int Node, bool HasFirst)> open = [];
    for (var nodes = 0; nodes < mostNodes; ++nodes) {
      if (this._position >= this._data.Length)
        throw _TooShort();

      int kind = this._data[this._position++];
      if (kind == 0) {
        open.Push((tree.Count, false));
        tree.Add(default);
        continue;
      }

      // A leaf closes every node whose second branch it ends.
      var reference = _LEAF | ((kind & EcwWord.ShortLeaf) != 0 ? EcwWord.FromShortLeaf(kind) : this._Word());
      for (;;) {
        if (!open.TryPop(out var parent))
          return reference;

        if (!parent.HasFirst) {
          tree[parent.Node] = (reference, 0);
          open.Push((parent.Node, true));
          break;
        }

        tree[parent.Node] = (tree[parent.Node].First, reference);
        reference = parent.Node;
      }
    }

    throw new InvalidDataException("The prefix code of an ECW tile has more nodes than it states.");
  }

  private int _PrefixWord() {
    var node = this._root;
    while (node < _LEAF) {
      if (this._bitCount == 0) {
        this._bits = (int)this._NextOrZero();
        this._bitCount = 8;
      }

      var (first, second) = this._tree![node];
      node = (this._bits & 1) == 0 ? first : second;
      this._bits >>= 1;
      --this._bitCount;
    }

    return node & ~_LEAF;
  }

  private int _DataByte() {
    var symbol = this._Symbol();
    return symbol != EcwModel.EndSymbol ? symbol : throw new InvalidDataException("An ECW tile ends its data too early.");
  }

  private int _Symbol() {
    while (this._range <= 1 << 23) {
      this._low = (this._low << 8) | ((this._current << 7) & 0xFF);
      this._current = this._NextOrZero();
      this._low |= this._current >> 1;
      this._range <<= 8;
    }

    var model = this._model!;
    var step = this._range >> EcwModel.TotalBits;
    var symbol = model.Find((int)Math.Min(this._low / step, EcwModel.Total - 1));
    var start = step * (uint)model.Start(symbol);
    var end = model.Start(symbol + 1);
    this._low -= start;
    this._range = end < EcwModel.Total ? step * (uint)end - start : this._range - start;
    model.Update(symbol);
    return symbol;
  }

  private static InvalidDataException _TooShort() => new("An ECW tile is too short for its coefficients.");
}
