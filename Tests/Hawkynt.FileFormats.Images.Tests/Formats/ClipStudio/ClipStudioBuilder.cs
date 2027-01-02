using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using FileFormat.Sqlite;

namespace FileFormat.ClipStudio.Tests;

/// <summary>Makes documents out of layers with any columns, without the writer's help for their pixels.</summary>
internal sealed class ClipStudioBuilder {

  private const int _Edge = 256;
  private const long _RootId = 1;

  private static readonly string[] _Tables = ["Canvas", "CanvasPreview", "Layer", "Mipmap", "MipmapInfo", "Offscreen", "VectorObjectList"];

  private readonly List<(string Table, (string Column, object? Value)[] Values)> _rows = [];
  private readonly List<(string Id, byte[] Payload)> _externals = [];
  private long _numbers = _RootId;

  public ClipStudioBuilder(double width, double height, long unit = 0, double dpi = 72)
    => this._rows.Add(("Canvas", [("MainId", 1L), ("CanvasUnit", unit), ("CanvasWidth", width), ("CanvasHeight", height), ("CanvasResolution", dpi), ("CanvasRootFolder", _RootId)]));

  /// <summary>Adds a layer with nothing but what is said here. It is visible and opaque if nothing else is said.</summary>
  public long Layer(params (string Column, object? Value)[] values) {
    var id = ++this._numbers;
    (string, object?)[] usual = [("LayerType", 1L), ("LayerVisibility", 1L), ("LayerOpacity", 256L), ("LayerComposite", 0L)];
    this._rows.Add(("Layer", [("MainId", id), .. usual.Where(u => values.All(v => v.Column != u.Item1)), .. values]));
    return id;
  }

  /// <summary>Adds a folder with the given layers, the lowest first.</summary>
  public long Folder(long[] children, params (string Column, object? Value)[] values) {
    this._Chain(children);
    return this.Layer([("LayerType", 0L), ("LayerFolder", 1L), ("LayerFirstChildIndex", children.FirstOrDefault()), .. values]);
  }

  private void _Chain(long[] layers) {
    for (var i = 0; i < layers.Length - 1; ++i) {
      var row = this._rows.FindIndex(r => r.Table == "Layer" && (long)r.Values[0].Value! == layers[i]);
      this._rows[row] = ("Layer", [.. this._rows[row].Values, ("LayerNextIndex", layers[i + 1])]);
    }
  }

  public void Row(string table, params (string Column, object? Value)[] values) => this._rows.Add((table, values));

  /// <summary>Stores pixels in one size and gives the number a layer has for them.</summary>
  public long Mipmap(long offscreen) {
    var (mipmap, info) = (++this._numbers, ++this._numbers);
    this.Row("Mipmap", ("MainId", mipmap), ("MipmapCount", 1L), ("BaseMipmapInfo", info));
    this.Row("MipmapInfo", ("MainId", info), ("ThisScale", 100.0), ("Offscreen", offscreen), ("NextIndex", 0L));
    return mipmap;
  }

  /// <summary>Stores coloured pixels of red, green, blue and opacity.</summary>
  public long Color(int width, int height, params byte[] pixels) => this._Offscreen(width, height, [0x21, 1, 4, 5, 65536, 4, 1024, 1, 256], null, 5 * _Edge * _Edge, (x, y, block) => {
    var (at, source) = (y % _Edge * _Edge + x % _Edge, 4 * (y * width + x));
    block[at] = pixels[source + 3];
    for (var c = 0; c < 3; ++c)
      block[_Edge * _Edge + 4 * at + 2 - c] = pixels[source + c];
  });

  /// <summary>Stores pixels of gray and opacity.</summary>
  public long Gray(int width, int height, params byte[] pixels) => this._Offscreen(width, height, [0x11, 1, 1, 2, 65536, 1, 256, 1, 256], null, 2 * _Edge * _Edge, (x, y, block) => {
    var (at, source) = (y % _Edge * _Edge + x % _Edge, 2 * (y * width + x));
    block[at] = pixels[source + 1];
    block[_Edge * _Edge + at] = pixels[source];
  });

  /// <summary>Stores black (0), white (1) and clear (2) pixels.</summary>
  public long Monochrome(int width, int height, params byte[] pixels) => this._Offscreen(width, height, [0x11, 1, 1, 1, 8192, 1, 32, 1, 32], null, 2 * _Edge * _Edge / 8, (x, y, block) => {
    var (at, bit) = (y % _Edge * 32 + x % _Edge / 8, (byte)(0x80 >> x % 8));
    if (pixels[y * width + x] < 2)
      block[at] |= bit;
    if (pixels[y * width + x] == 1)
      block[8192 + at] |= bit;
  });

  /// <summary>Stores a mask, and what is beyond its edges.</summary>
  public long Mask(int width, int height, byte outside, params byte[] pixels)
    => this._Offscreen(width, height, [0x01, 1, 0, 1, 0, 0, 0, 1, 256], outside, _Edge * _Edge, (x, y, block) => block[y % _Edge * _Edge + x % _Edge] = pixels[y * width + x]);

  private long _Offscreen(int width, int height, uint[] layout, byte? initial, int blockSize, Action<int, int, byte[]> set) {
    var (columns, rows) = ((width + _Edge - 1) / _Edge, (height + _Edge - 1) / _Edge);
    var blocks = Enumerable.Range(0, columns * rows).Select(_ => new byte[blockSize]).ToArray();
    for (var y = 0; y < height; ++y)
      for (var x = 0; x < width; ++x)
        set(x, y, blocks[y / _Edge * columns + x / _Edge]);

    List<byte> payload = [];
    for (var i = 0; i < blocks.Length; ++i) {
      using var packed = new MemoryStream();
      using (var stream = new ZLibStream(packed, CompressionLevel.Optimal, true))
        stream.Write(blocks[i]);
      var length = (int)packed.Length;
      payload.AddRange([.. Numbers((uint)length + 112), .. Name("BlockDataBeginChunk"), .. Numbers((uint)i, (uint)blockSize, _Edge, _Edge, 1, (uint)length + 4), .. BitConverter.GetBytes(length), .. packed.ToArray(), .. Name("BlockDataEndChunk")]);
    }

    var id = "extrnlid" + (++this._numbers).ToString("X32");
    this._externals.Add((id, [.. Numbers(0, (uint)payload.Count), .. payload, .. Name("BlockStatus"), .. Numbers(12, 0, 4)]));

    var fill = initial is { } value ? value * 0x01010101u : 0;
    byte[] parameter = [.. Name("Parameter"), .. Numbers((uint)width, (uint)height, (uint)columns, (uint)rows), .. Numbers(layout), .. Numbers(65536, _Edge, _Edge, 8, 8, 0, 0)];
    byte[] color = [.. Name("InitColor"), .. Numbers(20, initial == null ? 0u : 1u, fill, 0, 4)];
    byte[] sizes = [.. Name("BlockSize"), .. Numbers(12, 0, 4)];
    this.Row("Offscreen", ("MainId", ++this._numbers), ("BlockData", Encoding.ASCII.GetBytes(id)),
      ("Attribute", (byte[])[.. Numbers(16, (uint)parameter.Length, (uint)color.Length, (uint)sizes.Length), .. parameter, .. color, .. sizes]));
    return this._numbers;
  }

  public static byte[] Numbers(params uint[] values) => [.. values.SelectMany(static v => BitConverter.GetBytes(BinaryPrimitives.ReverseEndianness(v)))];

  public static byte[] Reals(params double[] values) => [.. values.SelectMany(static v => BitConverter.GetBytes(v).Reverse())];

  public static byte[] Name(string name) => [.. Numbers((uint)name.Length), .. Encoding.BigEndianUnicode.GetBytes(name)];

  /// <summary>Settings of a gradient between two colours with an opacity each.</summary>
  public static byte[] Gradient(uint beyond, bool isCircular, bool isFilled, uint from, uint to, double x0, double y0, double x1, double y1) {
    byte[] body = [
      .. Numbers(2),
      .. Name("GradationData"), .. Numbers(72, 16, 28, 2, 16), .. _Stop(from, 0), .. _Stop(to, 0x8000),
      .. Name("GradationSetting"), .. Numbers(beyond, isCircular ? 1u : 0, 1), .. Reals(2 * Math.Sqrt((x1 - x0) * (x1 - x0) + (y1 - y0) * (y1 - y0)), 1, 0, x0, y0, x1, y1),
      .. Name("GradationSettingAdd0001"), .. Numbers(20, isFilled ? 1u : 0, 0, 0, 0, 1)
    ];
    return [.. Numbers((uint)body.Length + 4), .. body];

    static byte[] _Stop(uint rgba, uint position) => Numbers((rgba >> 24) * 0x01010101, (rgba >> 16 & 255) * 0x01010101, (rgba >> 8 & 255) * 0x01010101, (rgba & 255) * 0x01010101, 0, position, 0);
  }

  /// <summary>Settings of a correction.</summary>
  public static byte[] Correction(uint kind, params int[] values) => [.. Numbers(kind, (uint)(4 * values.Length)), .. Numbers([.. values.Select(static v => (uint)v)])];

  /// <summary>Puts the layers into the root folder, the lowest first, and makes the file.</summary>
  public byte[] Build(params long[] layers) {
    this._Chain(layers);
    this._rows.Add(("Layer", [("MainId", _RootId), ("LayerType", 256L), ("LayerFolder", 1L), ("LayerVisibility", 1L), ("LayerFirstChildIndex", layers.FirstOrDefault())]));

    var database = new SqliteWriter();
    foreach (var table in _Tables) {
      var columns = this._rows.Where(r => r.Table == table).SelectMany(static r => r.Values).Select(static v => v.Column).Prepend("MainId").Distinct();
      database.AddTable($"CREATE TABLE {table}(_PW_ID INTEGER PRIMARY KEY AUTOINCREMENT, {string.Join(", ", columns)})");
    }

    foreach (var (table, values) in this._rows)
      database.AddRow(table, values);
    return ClipStudioContainer.Assemble(new byte[16], this._externals, database.ToBytes());
  }
}
