using System;
using System.Buffers.Binary;
using System.IO;

namespace FileFormat.Sai2;

/// <summary>The pixels of a layer (<c>lpix</c>) or mask (<c>mpix</c>): blocks of 32 by 32 pixels, 14 bits a channel, colours premultiplied.</summary>
/// <remarks>A layer has its rows of blocks packed one by one. In each, a mark says what comes: nothing for some blocks, one colour, packed pixels, or the end.</remarks>
internal static class Sai2Blocks {

  public const int Edge = 32;
  public const int Pixels = Edge * Edge;
  public const int Full = 0x4000;

  private const byte _Mark = 0xFF;
  private const int _Nothing = 0;
  private const int _OneColour = 5;
  private const int _Packed = 10;
  private const int _End = 15;

  /// <summary>Takes a block: its column and row in the grid, and its channels one after another.</summary>
  public delegate void Receiver(int column, int row, ReadOnlySpan<ushort> values);

  /// <summary>Fills in a block, or tells that it has nothing.</summary>
  public delegate bool Source(int column, int row, Span<ushort> values);

  /// <summary>Unpacks all blocks there are. The rows of blocks come side by side.</summary>
  /// <param name="data">The chunk.</param>
  /// <param name="left">The column on the canvas the grid begins at, in blocks.</param>
  /// <param name="columns">How many blocks a row has.</param>
  /// <param name="rows">How many rows there are.</param>
  /// <param name="channels">4 for a layer, 1 for a mask.</param>
  /// <param name="receive">Is given every block that has pixels.</param>
  public static void Unpack(ReadOnlyMemory<byte> data, int left, int columns, int rows, int channels, Receiver receive) {
    // An empty layer consists of zeros.
    if (rows == 0 || columns == 0 || (data.Length >= 4 && BinaryPrimitives.ReadUInt32LittleEndian(data.Span) == 0))
      return;
    if (!data.Span.StartsWith(Sai2Container.PackedTag) || (data.Length - 4) / 4 < rows)
      throw _Damaged();

    var offsets = new int[rows + 1];
    var at = 4L + 4L * rows;
    for (var row = 0; row < rows; ++row) {
      offsets[row] = (int)at;
      at += BinaryPrimitives.ReadUInt32LittleEndian(data.Span[(4 + 4 * row)..]);
      if (at > data.Length)
        throw _Damaged();
    }

    offsets[rows] = (int)at;
    Sai2Parallel.For(rows, row => _UnpackRow(data.Span[offsets[row]..offsets[row + 1]], left, columns, row, channels, receive));
  }

  /// <summary>Packs a grid of blocks.</summary>
  public static byte[] Pack(int left, int columns, int rows, int channels, Source source) {
    var packed = new byte[rows][];
    Sai2Parallel.For(rows, row => packed[row] = _PackRow(left, columns, row, channels, source));
    using var target = new MemoryStream();
    using var writer = new BinaryWriter(target);
    writer.Write(Sai2Container.PackedTag);
    foreach (var row in packed)
      writer.Write(row.Length);
    foreach (var row in packed)
      writer.Write(row);
    Sai2Container.Align(target);
    return target.ToArray();
  }

  private static void _UnpackRow(ReadOnlySpan<byte> data, int left, int columns, int row, int channels, Receiver receive) {
    Span<ushort> values = stackalloc ushort[Pixels * channels];
    var column = 0;
    while (true) {
      if (data.Length < 2 || data[0] != _Mark || (data[1] & 15) != (left + column & 15))
        throw _Damaged();

      var kind = data[1] >> 4;
      data = data[2..];
      if (kind == _End && column == columns)
        return;
      if (column >= columns)
        throw _Damaged();

      switch (kind) {
        case _Nothing:
          column += _Number(data) + 1;
          data = data[2..];
          break;
        case _OneColour:
          for (var channel = 0; channel < channels; ++channel) {
            var value = _Number(data);
            if (value > Full)
              throw _Damaged();

            values.Slice(channel * Pixels, Pixels).Fill((ushort)value);
            data = data[2..];
          }

          receive(column++, row, values);
          break;
        case _Packed:
          var size = _Number(data);
          if (size > data.Length - 2)
            throw _Damaged();

          _UnpackBlock(data.Slice(2, size), values);
          data = data[(2 + size)..];
          receive(column++, row, values);
          break;
        default:
          throw _Damaged();
      }
    }
  }

  private static void _UnpackBlock(ReadOnlySpan<byte> data, Span<ushort> values) {
    Span<short> differences = stackalloc short[Pixels];
    Span<ushort> nothing = stackalloc ushort[Edge];
    nothing.Clear();
    var reader = new Sai2BitReader(data);
    for (; !values.IsEmpty; values = values[Pixels..]) {
      reader.Read(differences);
      for (var i = 0; i < Pixels; i += Edge)
        if (!Sai2Prediction.Restore(differences.Slice(i, Edge), i == 0 ? nothing : values.Slice(i - Edge, Edge), values.Slice(i, Edge), Full))
          throw _Damaged();
    }
  }

  private static byte[] _PackRow(int left, int columns, int row, int channels, Source source) {
    using var target = new MemoryStream();
    var writer = new Sai2BitWriter();
    Span<ushort> values = stackalloc ushort[Pixels * channels];
    Span<short> differences = stackalloc short[Pixels];
    Span<ushort> nothing = stackalloc ushort[Edge];
    nothing.Clear();
    var empty = 0;
    for (var column = 0; column < columns; ++column) {
      if (!source(column, row, values)) {
        ++empty;
        continue;
      }

      PutEmpty(column);
      if (_IsOneColour(values)) {
        PutMark(_OneColour, column);
        for (var channel = 0; channel < channels; ++channel)
          PutNumber(values[channel * Pixels]);
        continue;
      }

      for (var plane = values; !plane.IsEmpty; plane = plane[Pixels..]) {
        for (var i = 0; i < Pixels; i += Edge)
          Sai2Prediction.Take(plane.Slice(i, Edge), i == 0 ? nothing : plane.Slice(i - Edge, Edge), differences.Slice(i, Edge), Full);
        writer.Write(differences);
      }

      var packed = writer.Finish();
      PutMark(_Packed, column);
      PutNumber(packed.Length);
      target.Write(packed);
    }

    PutEmpty(columns);
    PutMark(_End, columns);
    return target.ToArray();

    void PutEmpty(int end) {
      if (empty == 0)
        return;

      PutMark(_Nothing, end - empty);
      PutNumber(empty - 1);
      empty = 0;
    }

    void PutMark(int kind, int column) => target.Write([_Mark, (byte)(kind << 4 | left + column & 15)]);
    void PutNumber(int value) => target.Write([(byte)value, (byte)(value >> 8)]);
  }

  private static bool _IsOneColour(ReadOnlySpan<ushort> values) {
    for (; !values.IsEmpty; values = values[Pixels..])
      if (values[..Pixels].ContainsAnyExcept(values[0]))
        return false;
    return true;
  }

  private static int _Number(ReadOnlySpan<byte> data) => data.Length >= 2 ? BinaryPrimitives.ReadUInt16LittleEndian(data) : throw _Damaged();

  private static InvalidDataException _Damaged() => new("The pixels of a layer or mask are damaged.");
}
