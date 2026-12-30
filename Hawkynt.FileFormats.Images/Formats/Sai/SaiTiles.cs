using System;
using System.Buffers.Binary;
using System.IO;
using System.Numerics;

namespace FileFormat.Sai;

/// <summary>The squares of 32 by 32 pixels a layer is stored in: a map of those it has, then the bytes of each, packed plane by plane.</summary>
internal sealed class SaiTiles {

  public const int Edge = 32;
  public const int Pixels = Edge * Edge;

  /// <summary>What a channel has where it is full: 14 bits, moved up by two.</summary>
  public const int Full = 0xFFFC;

  private const int _LongestRun = 128;
  private const byte _Nothing = 128;

  /// <summary>High bytes of blue, green, red and opacity, then the low bytes.</summary>
  private const int _RasterPlanes = 8;

  /// <summary>The low bytes, then the high bytes.</summary>
  private const int _SinglePlanes = 2;

  private readonly SaiLayer _layer;
  private readonly int _planes;

  /// <summary>Where the planes of a tile begin, or 0 for a tile the layer does not have.</summary>
  private readonly int[] _offsets;

  public SaiTiles(SaiLayer layer) {
    this._layer = layer;
    this._planes = layer.Kind == SaiLayerKind.Raster ? _RasterPlanes : _SinglePlanes;
    this._offsets = new int[layer.Columns * layer.Rows];
    var body = layer.Body.Span;
    if (body.Length < this._offsets.Length)
      throw _Damaged(layer);

    var at = this._offsets.Length;
    for (var i = 0; i < this._offsets.Length; ++i) {
      if (body[i] == 0)
        continue;

      this._offsets[i] = at;
      for (var plane = 0; plane < this._planes; ++plane)
        at = at + 2 <= body.Length ? at + 2 + BinaryPrimitives.ReadUInt16LittleEndian(body[at..]) : throw _Damaged(layer);
      if (at > body.Length)
        throw _Damaged(layer);
    }
  }

  /// <summary>Unpacks a part of a raster layer: red, green, blue and opacity from 0 to 1, colours premultiplied. False where it has no paint.</summary>
  public bool TryRead(int left, int top, int width, int height, Span<Vector4> target) {
    Span<ushort> tile = stackalloc ushort[Pixels * 4];
    return this._TryRead(left, top, width, height, target, tile, static (values, i) => new Vector4(values[i * 4 + 2], values[i * 4 + 1], values[i * 4], values[i * 4 + 3]) / Full);
  }

  /// <summary>Unpacks a part of a layer of one channel, from 0 to 1.</summary>
  public bool TryRead(int left, int top, int width, int height, Span<float> target) {
    Span<ushort> tile = stackalloc ushort[Pixels];
    return this._TryRead(left, top, width, height, target, tile, static (values, i) => values[i] / (float)Full);
  }

  private delegate T _Convert<out T>(ReadOnlySpan<ushort> values, int index);

  private bool _TryRead<T>(int left, int top, int width, int height, Span<T> target, Span<ushort> tile, _Convert<T> convert) where T : struct {
    target.Clear();
    var (x0, y0) = ((long)left - this._layer.Left, (long)top - this._layer.Top);
    var found = false;
    for (var row = Math.Max(0, y0 / Edge); row < this._layer.Rows && row * Edge < y0 + height; ++row)
      for (var column = Math.Max(0, x0 / Edge); column < this._layer.Columns && column * Edge < x0 + width; ++column) {
        if (this._offsets[row * this._layer.Columns + column] is not (> 0 and var offset))
          continue;

        this._Unpack(offset, tile);
        found = true;
        var (tileLeft, tileTop) = ((int)(column * Edge - x0), (int)(row * Edge - y0));
        for (var y = Math.Max(0, -tileTop); y < Edge && tileTop + y < height; ++y)
          for (var x = Math.Max(0, -tileLeft); x < Edge && tileLeft + x < width; ++x)
            target[(tileTop + y) * width + tileLeft + x] = convert(tile, y * Edge + x);
      }

    return found;
  }

  private void _Unpack(int offset, Span<ushort> tile) {
    var body = this._layer.Body.Span;
    var channels = tile.Length / Pixels;
    tile.Clear();
    for (var plane = 0; plane < this._planes; ++plane) {
      var length = BinaryPrimitives.ReadUInt16LittleEndian(body[offset..]);
      var isHigh = channels == 1 ? plane == 1 : plane < channels;
      this._UnpackPlane(body.Slice(offset + 2, length), tile[(plane % channels)..], channels, isHigh ? 8 : 0);
      offset += 2 + length;
    }
  }

  private void _UnpackPlane(ReadOnlySpan<byte> packed, Span<ushort> target, int step, int shift) {
    var at = 0;
    for (var i = 0; i < Pixels;) {
      if (at + 1 >= packed.Length)
        throw _Damaged(this._layer);

      var control = packed[at++];
      if (control == _Nothing)
        continue;

      var isRun = control > _Nothing;
      var count = isRun ? 257 - control : control + 1;
      if (i + count > Pixels || at + (isRun ? 1 : count) > packed.Length)
        throw _Damaged(this._layer);

      for (var end = i + count; i < end; ++i)
        target[i * step] |= (ushort)(packed[isRun ? at : at++] << shift);
      if (isRun)
        ++at;
    }
  }

  /// <summary>Packs one plane as the application does: a run wherever two neighbours are the same.</summary>
  public static void Pack(ReadOnlySpan<byte> plane, Stream target) {
    for (var start = 0; start < plane.Length;) {
      var limit = Math.Min(plane.Length, start + _LongestRun);
      var end = start + 1;
      while (end < limit && plane[end] == plane[start])
        ++end;

      if (end > start + 1) {
        target.WriteByte((byte)(257 - (end - start)));
        target.WriteByte(plane[start]);
      } else {
        while (end < limit && plane[end] != plane[end - 1])
          ++end;
        target.WriteByte((byte)(end - start - 1));
        target.Write(plane[start..end]);
      }

      start = end;
    }
  }

  private static InvalidDataException _Damaged(SaiLayer layer) => new($"The pixels of the layer '{layer.Name}' are damaged.");
}
