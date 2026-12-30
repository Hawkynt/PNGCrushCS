using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace FileFormat.Sai;

/// <summary>What the files in a SAI document say: the canvas, the tree of layers and the small picture.</summary>
internal sealed class SaiDocument {

  public const string CanvasPath = "/canvas";
  public const string LayerTablePath = "/laytbl";
  public const string MaskTablePath = "/subtbl";
  public const string LayerFolder = "/layers/";
  public const string MaskFolder = "/sublayers/";
  public const string ThumbnailPath = "/thumbnail";

  public const uint CanvasVersion = 0x10;
  public const long MaximumPixels = 1L << 27;

  /// <summary>How far the first pixel of a layer that was not moved lies outside of the canvas.</summary>
  public const int Border = 8;

  /// <summary>Type, number, place, size, one number, opacity and four switches, then the blend mode.</summary>
  public const int LayerHeaderSize = 37;

  public const int NameSize = 256;

  /// <summary>The longest edge of a layer, border included.</summary>
  public const int MaximumLayerEdge = 1 << 16;

  /// <summary>The longest edge of a canvas whose layers are not longer than that.</summary>
  public const int MaximumEdge = MaximumLayerEdge - 2 * Border;

  private const double _CentimetresPerInch = 2.54;

  /// <summary>The tags of the file. They are written as numbers, so the last letter comes first.</summary>
  public static readonly (SaiBlendMode Mode, string Tag)[] BlendTags = [
    (SaiBlendMode.PassThrough, "pass"), (SaiBlendMode.Normal, "norm"), (SaiBlendMode.Multiply, "mul "), (SaiBlendMode.Screen, "scrn"), (SaiBlendMode.Overlay, "over"),
    (SaiBlendMode.Luminosity, "add "), (SaiBlendMode.Shade, "sub "), (SaiBlendMode.LumiAndShade, "adsb"), (SaiBlendMode.BinaryColor, "cbin")
  ];

  /// <summary>Names come in the code page of the computer; the application is Japanese.</summary>
  private static Encoding _NameEncoding => CodePagesEncodingProvider.Instance.GetEncoding(932) ?? Encoding.Latin1;

  public int Width { get; private init; }
  public int Height { get; private init; }

  /// <summary>Dots per inch, or null where the document says nothing.</summary>
  public double? Dpi { get; private init; }

  /// <summary>The layers outside of any set, the topmost first.</summary>
  public IReadOnlyList<SaiLayer> Layers { get; private init; } = [];

  /// <summary>Reads the canvas and, unless only that is asked for, the layers.</summary>
  public static SaiDocument Read(SaiVolume volume, bool isCanvasOnly = false) {
    var canvas = volume.Read(CanvasPath) ?? throw new InvalidDataException("The document has no canvas.");
    if (canvas.Length < 12)
      throw new InvalidDataException("The canvas of the document is damaged.");

    var version = _Number(canvas, 0);
    if (version != CanvasVersion)
      throw new NotSupportedException($"The canvas of the document has the version {version}; only {CanvasVersion}, that of PaintTool SAI 1.0 and later, is known.");

    var (width, height) = (_Number(canvas, 4), _Number(canvas, 8));
    if (width == 0 || height == 0 || (ulong)width * height > MaximumPixels)
      throw new InvalidDataException($"A canvas of {width} by {height} pixels cannot be read.");

    double? dpi = null;
    foreach (var (tag, value) in _Fields(canvas, 12, out _))
      if (tag == "reso" && value.Length >= 8) {
        var resolution = _Number(value.Span, 0) / 65536.0;
        dpi = resolution <= 0 ? null : value.Span[6] == 1 ? resolution * _CentimetresPerInch : resolution;
      }

    return new() {
      Width = (int)width,
      Height = (int)height,
      Dpi = dpi,
      Layers = isCanvasOnly ? [] : _ReadLayers(volume)
    };
  }

  private static List<SaiLayer> _ReadLayers(SaiVolume volume) {
    var all = _ReadTable(volume, LayerTablePath, LayerFolder);
    var byId = all.ToDictionary(static layer => layer.Id);
    foreach (var mask in _ReadTable(volume, MaskTablePath, MaskFolder))
      if (byId.TryGetValue(mask.Owner, out var owner) && mask.Kind == SaiLayerKind.Mask)
        owner.Mask = mask;

    // The table goes from the lowest layer to the topmost.
    all.Reverse();
    var members = all.ToLookup(static layer => layer.Owner);
    var reached = 0;
    var result = Take(0);
    if (reached != all.Count)
      throw new InvalidDataException("Layers of the document are in sets it does not have, or in themselves.");
    return result;

    List<SaiLayer> Take(uint owner) {
      var layers = members[owner].ToList();
      reached += layers.Count;
      foreach (var layer in layers)
        if (layer.Kind == SaiLayerKind.Set)
          layer.Children = Take(layer.Id);
      return layers;
    }
  }

  private static List<SaiLayer> _ReadTable(SaiVolume volume, string tablePath, string folder) {
    var result = new List<SaiLayer>();
    if (volume.Read(tablePath) is not { } table)
      return result;

    var count = table.Length < 4 ? uint.MaxValue : _Number(table, 0);
    if (count > (table.Length - 4) / 8)
      throw new InvalidDataException("The table of layers is damaged.");

    var seen = new HashSet<uint>();
    for (var i = 0; i < count; ++i) {
      var id = _Number(table, 4 + i * 8);
      if (id == 0 || !seen.Add(id))
        throw new InvalidDataException($"The table of layers has the layer {id} more than once, or it is none.");
      result.Add(_ReadLayer(id, volume.Read($"{folder}{id:x8}") ?? throw new InvalidDataException($"The document lacks the layer {id}.")));
    }

    return result;
  }

  private static SaiLayer _ReadLayer(uint id, byte[] data) {
    if (data.Length < LayerHeaderSize)
      throw new InvalidDataException($"The layer {id} is damaged.");

    var fields = _Fields(data, LayerHeaderSize, out var end).ToLookup(static field => field.Tag, static field => field.Value);
    var kind = (SaiLayerKind)_Number(data, 0);
    var (width, height) = (_Number(data, 16), _Number(data, 20));
    if (kind is SaiLayerKind.Set or SaiLayerKind.Linework)
      (width, height) = (0, 0);
    else if (width > MaximumLayerEdge || height > MaximumLayerEdge || width % SaiTiles.Edge != 0 || height % SaiTiles.Edge != 0)
      throw new InvalidDataException($"The layer {id} has a size of {width} by {height} pixels, which is not made of tiles.");

    var texture = Field("texp", 3);
    var fringe = Field("peff", 3);
    var mode = _Tag(data.AsSpan(33));
    return new() {
      Id = id,
      Kind = kind,
      Name = Text("name"),
      Left = (int)_Number(data, 8) - Border,
      Top = (int)_Number(data, 12) - Border,
      Columns = (int)width / SaiTiles.Edge,
      Rows = (int)height / SaiTiles.Edge,
      Opacity = Math.Min((int)data[28], 100),
      IsVisible = data[29] != 0,
      IsOpacityKept = data[30] != 0,
      IsClipped = data[31] != 0,
      BlendMode = BlendTags.Where(known => known.Tag == mode).Select(static known => known.Mode).DefaultIfEmpty(SaiBlendMode.Unknown).First(),
      Owner = fields.Contains("plid") ? Reference("plid") : Reference("pfid"),
      MaskFlags = Reference("lmfl"),
      Texture = Text("texn") is { Length: > 0 } name ? name : null,
      TextureScale = texture.IsEmpty ? 100 : BinaryPrimitives.ReadUInt16LittleEndian(texture.Span),
      TextureStrength = texture.IsEmpty ? 20 : texture.Span[2],
      HasFringe = !fringe.IsEmpty && fringe.Span[0] != 0,
      FringeOpacity = fringe.IsEmpty ? 100 : fringe.Span[1],
      FringeWidth = fringe.IsEmpty ? 1 : fringe.Span[2],
      Body = data.AsMemory(end)
    };

    ReadOnlyMemory<byte> Field(string tag, int size) => fields[tag].FirstOrDefault() is { } value && value.Length >= size ? value : default;
    uint Reference(string tag) => Field(tag, 4) is { IsEmpty: false } value ? _Number(value.Span, 0) : 0;

    string Text(string tag) {
      var value = Field(tag, 1).Span;
      var length = value.IndexOf((byte)0);
      return _NameEncoding.GetString(length < 0 ? value : value[..length]);
    }
  }

  /// <summary>Takes fields apart: a tag, a size and that many bytes, until a tag is 0.</summary>
  private static List<(string Tag, ReadOnlyMemory<byte> Value)> _Fields(byte[] data, int at, out int end) {
    var result = new List<(string, ReadOnlyMemory<byte>)>();
    for (; at + 4 <= data.Length; ) {
      if (_Number(data, at) == 0) {
        end = at + 4;
        return result;
      }

      if (at + 8 > data.Length || _Number(data, at + 4) > data.Length - at - 8)
        break;

      var size = (int)_Number(data, at + 4);
      result.Add((_Tag(data.AsSpan(at)), data.AsMemory(at + 8, size)));
      at += 8 + size;
    }

    throw new InvalidDataException("The fields of a canvas or layer do not end.");
  }

  private static string _Tag(ReadOnlySpan<byte> bytes) => new([(char)bytes[3], (char)bytes[2], (char)bytes[1], (char)bytes[0]]);

  private static uint _Number(ReadOnlySpan<byte> data, int at) => BinaryPrimitives.ReadUInt32LittleEndian(data[at..]);
}
