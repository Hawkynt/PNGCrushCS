using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace FileFormat.Sai2;

/// <summary>Reads and writes what a document says of its layers (<c>layr</c>), and their pixels.</summary>
internal static class Sai2LayerCodec {

  public const string RecordTag = "layr";
  public const string PixelTag = "lpix";

  private const int _HeaderSize = 56;
  private const int _DeepestFolder = 255;

  /// <summary>Farther away, or longer, than this no grid of blocks is.</summary>
  private const int _FarthestBlock = 1 << 24;

  private static readonly (Sai2LayerKind Kind, string Tag)[] _Kinds = [
    (Sai2LayerKind.Raster, "norm"), (Sai2LayerKind.Folder, "fold"), (Sai2LayerKind.Text, "text"), (Sai2LayerKind.Shape, "shap"),
    (Sai2LayerKind.Linework, "liwk"), (Sai2LayerKind.PerspectiveRuler, "pers"), (Sai2LayerKind.PerspectiveGrid, "grid")
  ];

  private static readonly (Sai2BlendMode Mode, string Tag)[] _Modes = [
    (Sai2BlendMode.Normal, "norm"), (Sai2BlendMode.PassThrough, "pass"), (Sai2BlendMode.Multiply, "mult"), (Sai2BlendMode.Screen, "scrn"),
    (Sai2BlendMode.Overlay, "over"), (Sai2BlendMode.Shade, "sub "), (Sai2BlendMode.Luminosity, "add "), (Sai2BlendMode.LumiAndShade, "sbad"),
    (Sai2BlendMode.Burn, "burn"), (Sai2BlendMode.Dodge, "ddge"), (Sai2BlendMode.BurnAndDodge, "bndg"), (Sai2BlendMode.Darken, "dark"),
    (Sai2BlendMode.Lighten, "litn"), (Sai2BlendMode.DarkerColor, "drkc"), (Sai2BlendMode.LighterColor, "litc"), (Sai2BlendMode.ColorBurn, "cbrn"),
    (Sai2BlendMode.LinearBurn, "lbrn"), (Sai2BlendMode.ColorDodge, "cddg"), (Sai2BlendMode.LinearDodge, "lddg"), (Sai2BlendMode.SoftLight, "slit"),
    (Sai2BlendMode.HardLight, "hlit"), (Sai2BlendMode.VividLight, "ilit"), (Sai2BlendMode.VividLightCompatible, "vlit"), (Sai2BlendMode.LinearLight, "llit"),
    (Sai2BlendMode.PinLight, "plit"), (Sai2BlendMode.HardMix, "hmix"), (Sai2BlendMode.Difference, "diff"), (Sai2BlendMode.Exclusion, "excl"),
    (Sai2BlendMode.Subtract, "fsub"), (Sai2BlendMode.Divide, "fdiv"), (Sai2BlendMode.Hue, "hue "), (Sai2BlendMode.Saturation, "sat "),
    (Sai2BlendMode.Color, "col "), (Sai2BlendMode.Luminance, "lum ")
  ];

  /// <summary>Reads the tree of layers. They come from the topmost to the lowest, a folder before its members, each with how deep it lies.</summary>
  public static IReadOnlyList<Sai2Layer> Read(Sai2Container container) {
    var bodies = new Dictionary<uint, ReadOnlyMemory<byte>>();
    foreach (var (id, data) in container.Read(PixelTag))
      bodies.TryAdd(id, data);

    var records = container.Read(RecordTag).ToArray();
    var at = 0;
    return Take(0);

    List<Sai2Layer> Take(int depth) {
      var result = new List<Sai2Layer>();
      while (at < records.Length) {
        var record = records[at];
        if (record.Data.Length < _HeaderSize)
          throw new InvalidDataException($"The layer {record.Id} is damaged.");
        if (record.Data.Span[52] < depth)
          break;

        ++at;
        var isFolder = _Tag(record.Data.Span[16..]) == "fold";
        result.Add(_ReadLayer(record.Id, record.Data, bodies.GetValueOrDefault(record.Id), isFolder && depth < _DeepestFolder ? Take(depth + 1) : []));
      }

      return result;
    }
  }

  private static Sai2Layer _ReadLayer(uint id, ReadOnlyMemory<byte> record, ReadOnlyMemory<byte> body, IReadOnlyList<Sai2Layer> children) {
    var data = record.Span;
    var (name, hasMask) = ("", false);
    for (var at = _HeaderSize; at + 8 <= data.Length && _Number(data, at) != 0;) {
      var size = (uint)_Number(data, at + 4);
      if (size > data.Length - at - 8)
        throw new InvalidDataException($"The layer {id} is damaged.");

      var value = data.Slice(at + 8, (int)size);
      switch (_Tag(data[at..])) {
        case "name" when size >= 2:
          var length = Math.Min(BinaryPrimitives.ReadUInt16LittleEndian(value) * 2, value.Length - 2 & ~1);
          name = Encoding.Unicode.GetString(value.Slice(2, length));
          break;
        case "lmsk":
          hasMask = true;
          break;
      }

      at += 8 + (int)size;
    }

    var (kind, mode) = (_Tag(data[16..]), _Tag(data[44..]));
    return new() {
      Id = id,
      Kind = _Kinds.Where(known => known.Tag == kind).Select(static known => known.Kind).DefaultIfEmpty(Sai2LayerKind.Unknown).First(),
      Name = name,
      Left = _Number(data, 28),
      Top = _Number(data, 32),
      Columns = _Number(data, 36),
      Rows = _Number(data, 40),
      BlendMode = _Modes.Where(known => known.Tag == mode).Select(static known => known.Mode).DefaultIfEmpty(Sai2BlendMode.Unknown).First(),
      Opacity = Math.Clamp(_Number(data, 48), 0, 100),
      IsOpacityKept = (data[53] & 1) != 0,
      IsVisible = (data[54] & 1) != 0,
      IsClipped = (data[55] & 1) != 0,
      HasMask = hasMask,
      Children = children,
      Body = body
    };
  }

  /// <summary>Writes the record of a visible, opaque raster layer.</summary>
  public static byte[] WriteRecord(uint id, string name, int columns, int rows) {
    using var target = new MemoryStream();
    using var writer = new BinaryWriter(target);
    writer.Write("layr"u8);
    writer.Write(id);
    writer.Write(0);
    writer.Write(1);
    writer.Write("norm"u8);
    writer.Write(0L);
    writer.Write(0L);
    writer.Write(columns);
    writer.Write(rows);
    writer.Write("norm"u8);
    writer.Write(100);
    writer.Write(0x10000);
    writer.Write("name"u8);
    writer.Write(2 + 2 * name.Length + 3 & ~3);
    writer.Write((ushort)name.Length);
    writer.Write(Encoding.Unicode.GetBytes(name));
    Sai2Container.Align(target);
    writer.Write(0);
    return target.ToArray();
  }

  /// <summary>Draws a layer onto a clear canvas.</summary>
  public static byte[] Draw(Sai2Layer layer, int width, int height) {
    if (Math.Abs((long)layer.Left) > _FarthestBlock || Math.Abs((long)layer.Top) > _FarthestBlock || layer.Columns is < 0 or > _FarthestBlock || layer.Rows is < 0 or > _FarthestBlock)
      throw new InvalidDataException($"The layer '{layer.Name}' has a size or place that is not possible.");

    var result = new byte[width * height * 4];
    if (layer.Body.IsEmpty)
      return result;

    Sai2Blocks.Unpack(layer.Body, layer.Left, layer.Columns, layer.Rows, 4, (column, row, values) => {
      var (left, top) = ((layer.Left + column) * Sai2Blocks.Edge, (layer.Top + row) * Sai2Blocks.Edge);
      for (var y = Math.Max(0, -top); y < Sai2Blocks.Edge && top + y < height; ++y)
        for (var x = Math.Max(0, -left); x < Sai2Blocks.Edge && left + x < width; ++x) {
          var at = y * Sai2Blocks.Edge + x;
          int opacity = values[3 * Sai2Blocks.Pixels + at];
          if (opacity == 0)
            continue;

          var pixel = result.AsSpan(((top + y) * width + left + x) * 4, 4);
          for (var channel = 0; channel < 3; ++channel)
            pixel[2 - channel] = (byte)Math.Min(255, (values[channel * Sai2Blocks.Pixels + at] * 255 + opacity / 2) / opacity);
          pixel[3] = (byte)((opacity * 255 + Sai2Blocks.Full / 2) / Sai2Blocks.Full);
        }
    });
    return result;
  }

  /// <summary>Packs a picture as the pixels of a layer that begins where the canvas does.</summary>
  public static byte[] Pack(byte[] pixels, int width, int height) => Sai2Blocks.Pack(0, BlocksFor(width), BlocksFor(height), 4, (column, row, values) => {
    values.Clear();
    var (left, top) = (column * Sai2Blocks.Edge, row * Sai2Blocks.Edge);
    var isPainted = false;
    for (var y = 0; y < Sai2Blocks.Edge && top + y < height; ++y)
      for (var x = 0; x < Sai2Blocks.Edge && left + x < width; ++x) {
        var pixel = pixels.AsSpan(((top + y) * width + left + x) * 4, 4);
        if (pixel[3] == 0)
          continue;

        isPainted = true;
        var at = y * Sai2Blocks.Edge + x;
        var opacity = (pixel[3] * Sai2Blocks.Full + 127) / 255;
        values[3 * Sai2Blocks.Pixels + at] = (ushort)opacity;
        for (var channel = 0; channel < 3; ++channel)
          values[channel * Sai2Blocks.Pixels + at] = (ushort)((pixel[2 - channel] * opacity + 127) / 255);
      }

    return isPainted;
  });

  public static int BlocksFor(int edge) => (edge + Sai2Blocks.Edge - 1) / Sai2Blocks.Edge;

  private static string _Tag(ReadOnlySpan<byte> data) => Encoding.Latin1.GetString(data[..4]);

  private static int _Number(ReadOnlySpan<byte> data, int at) => BinaryPrimitives.ReadInt32LittleEndian(data[at..]);
}
