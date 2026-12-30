using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;

namespace FileFormat.Procreate;

/// <summary>What <c>Document.archive</c> says about the canvas and its layers.</summary>
internal sealed class ProcreateDocument {

  /// <summary>The most pixels a canvas may have here, the limit of the other drawing formats too.</summary>
  public const long MaximumPixels = 1L << 27;

  private const int _MaximumLayers = 65536;
  private const int _MaximumDepth = 32;

  /// <summary>The names of the blend mode, newest first: the older ones say Normal for a mode their readers did not know.</summary>
  private static readonly string[] _BlendKeys = ["extendedBlend2", "extendedBlend", "blend"];

  public int CanvasWidth { get; private init; }
  public int CanvasHeight { get; private init; }
  public int TileSize { get; private init; }
  public ProcreateOrientation Orientation { get; private init; }
  public bool IsFlippedHorizontally { get; private init; }
  public bool IsFlippedVertically { get; private init; }
  public bool IsBackgroundHidden { get; private set; }

  /// <summary>Red, green, blue and opacity, from 0 to 1.</summary>
  public float[] BackgroundColor { get; private init; } = [1, 1, 1, 1];

  public string? Name { get; private init; }
  public string? Author { get; private init; }
  public double? Dpi { get; private init; }
  public string? ColorProfileName { get; private init; }
  public byte[]? ColorProfile { get; private init; }
  public IReadOnlyList<ProcreateLayer> Layers { get; private init; } = [];

  /// <summary>The flattened picture the application keeps.</summary>
  public ProcreateLayer? Composite { get; private init; }

  public static ProcreateDocument Read(byte[] data) {
    var archive = new KeyedArchive(data);
    var root = archive.Root;
    var (width, height) = _Size(archive.Get<string>(root, "size"));
    var tileSize = archive.GetInteger(root, "tileSize") ?? 0;
    if (tileSize is < 1 or > 16384)
      throw new InvalidDataException($"The document has tiles of {tileSize} pixels.");

    var profile = archive.Get<Dictionary<string, object>>(root, "colorProfile");
    var orientation = archive.GetInteger(root, "orientation") ?? 1;
    var left = _MaximumLayers;
    var composite = archive.Get<Dictionary<string, object>>(root, "composite");
    return new() {
      CanvasWidth = width,
      CanvasHeight = height,
      TileSize = (int)tileSize,
      Orientation = orientation is >= 1 and <= 4 ? (ProcreateOrientation)orientation : ProcreateOrientation.Upright,
      IsFlippedHorizontally = archive.GetFlag(root, "flippedHorizontally"),
      IsFlippedVertically = archive.GetFlag(root, "flippedVertically"),
      IsBackgroundHidden = archive.GetFlag(root, "backgroundHidden"),
      BackgroundColor = _Color(archive.Get<byte[]>(root, "backgroundColor")),
      Name = archive.Get<string>(root, "name"),
      Author = archive.Get<string>(root, "authorName"),
      Dpi = archive.GetNumber(root, "SilicaDocumentArchiveDPIKey") is > 0 and < 1e6 and var dpi ? dpi : null,
      ColorProfileName = profile == null ? null : archive.Get<string>(profile, "SiColorProfileArchiveICCNameKey"),
      ColorProfile = profile == null ? null : archive.Get<byte[]>(profile, "SiColorProfileArchiveICCDataKey") is { Length: > 128 } icc ? icc : null,
      // "layers" has the groups taken apart, or lacks them; it is all there is in old documents.
      Layers = _Layers(archive, root, root.ContainsKey("unwrappedLayers") ? "unwrappedLayers" : "layers", 0, ref left),
      Composite = composite == null ? null : _Layer(archive, composite, 0, ref left)
    };
  }

  /// <summary>The same canvas with nothing below its layers.</summary>
  public ProcreateDocument OnClearGround() {
    var result = (ProcreateDocument)this.MemberwiseClone();
    result.IsBackgroundHidden = true;
    return result;
  }

  private static (int Width, int Height) _Size(string? text) {
    var parts = (text ?? string.Empty).Trim('{', '}', ' ').Split(',');
    if (parts.Length != 2
        || !double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var width)
        || !double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var height)
        || !(width is >= 1 and <= int.MaxValue && height is >= 1 and <= int.MaxValue))
      throw new InvalidDataException($"The document has no sensible canvas size: '{text}'.");
    if (Math.Floor(width) * Math.Floor(height) > MaximumPixels)
      throw new InvalidDataException($"A canvas of {width} by {height} pixels is too large.");

    return ((int)width, (int)height);
  }

  private static float[] _Color(byte[]? data) {
    if (data is not { Length: 16 })
      return [1, 1, 1, 1];

    var result = new float[4];
    for (var i = 0; i < result.Length; ++i)
      result[i] = BinaryPrimitives.ReadSingleLittleEndian(data.AsSpan(i * 4)) is var value && float.IsFinite(value) ? Math.Clamp(value, 0, 1) : 1;
    return result;
  }

  private static List<ProcreateLayer> _Layers(KeyedArchive archive, Dictionary<string, object> from, string key, int depth, ref int left) {
    if (depth > _MaximumDepth)
      throw new InvalidDataException("The groups of the document are nested without end.");

    var result = new List<ProcreateLayer>();
    foreach (var member in archive.GetObjects(from, key))
      result.Add(_Layer(archive, member, depth, ref left));
    return result;
  }

  private static ProcreateLayer _Layer(KeyedArchive archive, Dictionary<string, object> value, int depth, ref int left) {
    if (--left < 0)
      throw new InvalidDataException($"The document has more than {_MaximumLayers} layers.");

    var opacity = Math.Clamp((float)(archive.GetNumber(value, "opacity") ?? 1), 0, 1);
    var name = archive.Get<string>(value, "name");
    if (archive.ClassOf(value) == "SilicaGroup")
      return new() {
        Name = name,
        IsGroup = true,
        Opacity = opacity,
        IsHidden = archive.GetFlag(value, "isHidden"),
        IsClipped = archive.GetFlag(value, "isClipped"),
        Children = _Layers(archive, value, "children", depth + 1, ref left)
      };

    var modes = _BlendKeys.Select(key => archive.GetInteger(value, key)).OfType<long>().Select(static mode => (ProcreateBlendMode)(int)Math.Clamp(mode, -1, int.MaxValue)).ToArray();
    return new() {
      Name = name,
      Id = archive.Get<string>(value, "UUID") ?? throw new InvalidDataException("A layer of the document does not say where its pixels are."),
      BlendMode = modes.Where(ProcreateBlending.IsKnown).Concat(modes).FirstOrDefault(),
      Opacity = opacity,
      IsHidden = archive.GetFlag(value, "hidden"),
      IsClipped = archive.GetFlag(value, "clipped"),
      // A mask has none itself.
      Mask = depth <= _MaximumDepth && archive.Get<Dictionary<string, object>>(value, "mask") is { } mask ? _Layer(archive, mask, _MaximumDepth + 1, ref left) : null
    };
  }
}
