using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace FileFormat.Sai.Tests;

/// <summary>What a layer of a made-up document has.</summary>
internal sealed record SaiBuilderLayer(uint Id, string Name) {
  public SaiLayerKind Kind { get; init; } = SaiLayerKind.Raster;
  public string Mode { get; init; } = "norm";
  public int Opacity { get; init; } = 100;
  public bool IsVisible { get; init; } = true;
  public bool IsOpacityKept { get; init; }
  public bool IsClipped { get; init; }

  /// <summary>The set it is in, or the layer it masks.</summary>
  public uint Owner { get; init; }

  /// <summary>How far it was moved.</summary>
  public (int X, int Y) Moved { get; init; }

  /// <summary>Red, green, blue and opacity in 14 bits, premultiplied, for a pixel of the layer; the first is 8 pixels outside of the canvas.</summary>
  public Func<int, int, (int R, int G, int B, int A)> Paint { get; init; } = static (_, _) => (0, 0, 0, 0);

  /// <summary>More fields, by their tags.</summary>
  public (string Tag, byte[] Value)[] Fields { get; init; } = [];
}

/// <summary>Makes SAI documents of any layers, which the writer of the library does not.</summary>
internal static class SaiBuilder {

  /// <summary>One colour everywhere, given in 8 bits.</summary>
  public static Func<int, int, (int R, int G, int B, int A)> Fill(int r, int g, int b, int a = 255)
    => (_, _) => (r * a * 16383 / 65025, g * a * 16383 / 65025, b * a * 16383 / 65025, a * 16383 / 255);

  /// <summary>Puts a document together; the lowest layer comes first.</summary>
  public static byte[] Build(int width, int height, SaiBuilderLayer[] layers, SaiBuilderLayer[]? masks = null, uint resolution = 72 << 16, ushort resolutionUnit = 0, uint version = SaiDocument.CanvasVersion) {
    var files = new List<(string, byte[])> {
      (SaiDocument.CanvasPath, [.. Numbers(version, (uint)width, (uint)height), .. Field("reso", [.. Numbers(resolution), 0, 0, (byte)resolutionUnit, 0]), .. Numbers(0)]),
      (SaiDocument.LayerTablePath, _Table(layers)),
      (SaiDocument.LayerFolder, [])
    };
    files.AddRange(layers.Select(layer => ($"{SaiDocument.LayerFolder}{layer.Id:x8}", _Layer(layer, width, height))));
    if (masks != null) {
      files.Add((SaiDocument.MaskTablePath, _Table(masks)));
      files.Add((SaiDocument.MaskFolder, []));
      files.AddRange(masks.Select(mask => ($"{SaiDocument.MaskFolder}{mask.Id:x8}", _Layer(mask, width, height))));
    }

    return SaiVolumeWriter.Write(files, 1, 2);
  }

  public static byte[] Numbers(params uint[] values) {
    var result = new byte[values.Length * 4];
    for (var i = 0; i < values.Length; ++i)
      BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(i * 4), values[i]);
    return result;
  }

  public static byte[] Field(string tag, byte[] value) => [.. _Tag(tag), .. Numbers((uint)value.Length), .. value];

  private static byte[] _Tag(string tag) => [.. Encoding.ASCII.GetBytes(tag).Reverse()];

  private static byte[] _Table(SaiBuilderLayer[] layers) => [.. Numbers((uint)layers.Length), .. layers.SelectMany(static layer => Numbers(layer.Id, (uint)layer.Kind))];

  private static byte[] _Layer(SaiBuilderLayer layer, int width, int height) {
    var (columns, rows) = ((width + 47) / 32, (height + 47) / 32);
    var name = new byte[SaiDocument.NameSize];
    CodePagesEncodingProvider.Instance.GetEncoding(932)!.GetBytes(layer.Name, name);
    using var target = new MemoryStream();
    target.Write(Numbers((uint)layer.Kind, layer.Id, (uint)layer.Moved.X, (uint)layer.Moved.Y, (uint)columns * 32, (uint)rows * 32, 0));
    target.Write([(byte)layer.Opacity, _Switch(layer.IsVisible), _Switch(layer.IsOpacityKept), _Switch(layer.IsClipped), 0]);
    target.Write(_Tag(layer.Mode));
    target.Write(Field("name", name));
    if (layer.Owner != 0)
      target.Write(Field(layer.Kind == SaiLayerKind.Mask ? "plid" : "pfid", Numbers(layer.Owner)));
    foreach (var (tag, value) in layer.Fields)
      target.Write(Field(tag, value));
    target.Write(Numbers(0));
    if (layer.Kind != SaiLayerKind.Raster)
      return target.ToArray();

    // Every second empty tile is written nevertheless, as the application sometimes does.
    var tiles = Enumerable.Range(0, columns * rows).Select(i => _Tile(layer, i % columns * 32, i / columns * 32)).Select(static (tile, i) => tile.IsClear && i % 2 == 0 ? null : tile.Packed).ToArray();
    target.Write([.. tiles.Select(static tile => _Switch(tile != null))]);
    foreach (var tile in tiles)
      target.Write(tile ?? []);
    return target.ToArray();
  }

  private static byte _Switch(bool isOn) => (byte)(isOn ? 1 : 0);

  private static (bool IsClear, byte[] Packed) _Tile(SaiBuilderLayer layer, int left, int top) {
    var values = new int[4 * SaiTiles.Pixels];
    for (var i = 0; i < SaiTiles.Pixels; ++i)
      (values[2 * SaiTiles.Pixels + i], values[SaiTiles.Pixels + i], values[i], values[3 * SaiTiles.Pixels + i]) = layer.Paint(left + i % 32, top + i / 32);

    using var target = new MemoryStream();
    foreach (var shift in new[] { 6, -2 })
      for (var channel = 0; channel < 4; ++channel) {
        using var packed = new MemoryStream();
        SaiTiles.Pack(Array.ConvertAll(values[(channel * SaiTiles.Pixels)..((channel + 1) * SaiTiles.Pixels)], value => (byte)(shift > 0 ? value >> shift : value << -shift)), packed);
        target.Write([(byte)packed.Length, (byte)(packed.Length >> 8)]);
        packed.WriteTo(target);
      }

    return (values.All(static value => value == 0), target.ToArray());
  }
}
