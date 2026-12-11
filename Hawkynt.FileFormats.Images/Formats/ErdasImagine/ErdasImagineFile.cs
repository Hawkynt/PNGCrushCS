using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using FileFormat.Core;

namespace FileFormat.ErdasImagine;

/// <summary>An ERDAS IMAGINE raster: the Hierarchical File Architecture (HFA) <c>.img</c>, its spill and overview companions.</summary>
/// <remarks>
/// <para>
/// The picture is a composite of the layers: one layer is grey (or indexed, when it is a small integer
/// layer with a colour table), three or more are red, green and blue from the first three, and a last
/// layer named <c>Alpha</c> after one or three is alpha. Eight-bit-class layers (u1, u2, u4, u8, s8) come
/// out at eight bits, u16 and s16 at sixteen, everything else as 32-bit float; s8 and s16 are offset to
/// unsigned, u1/u2/u4 without a colour table are stretched to the full eight-bit range, and complex
/// layers give their magnitude. The exact samples of every layer, in every type, are on
/// <see cref="Layers"/>.
/// </para>
/// <para>
/// Page 0 is that composite at full resolution; each further page is one overview level, from
/// <c>Eimg_Layer_SubSample</c> nodes in the file or, when read by path, from the <c>.rrd</c> it names.
/// </para>
/// </remarks>
[FormatMagicBytes([0x45, 0x48, 0x46, 0x41, 0x5F, 0x48, 0x45, 0x41, 0x44, 0x45, 0x52, 0x5F, 0x54, 0x41, 0x47])]
[FormatMimeType("application/x-erdas-hfa", "image/x-erdas-hfa")]
[VerifiedBy(ConformanceOracle.Gdal)]
public sealed class ErdasImagineFile :
  IImageFormatReader<ErdasImagineFile>, IImageToRawImage<ErdasImagineFile>,
  IImageFromRawImage<ErdasImagineFile>, IImageFormatWriter<ErdasImagineFile>,
  IImageInfoReader<ErdasImagineFile>, IMultiImageFileFormat<ErdasImagineFile> {

  static string IImageFormatMetadata<ErdasImagineFile>.PrimaryExtension => ".img";

  /// <summary>
  /// The raster, its spill file, its overview file and an auxiliary file — every name HFA goes by.
  /// </summary>
  /// <remarks>
  /// <c>.img</c> is shared with several other formats, so the file is claimed by its
  /// <c>EHFA_HEADER_TAG</c> and nothing else. A spill (<c>.ige</c>) is read through the <c>.img</c>
  /// beside it. An <c>.rrd</c> or an <c>.aux</c> describes another file's raster and is refused with
  /// the name of that file, which is what GDAL does with them as well.
  /// </remarks>
  static string[] IImageFormatMetadata<ErdasImagineFile>.FileExtensions => [".img", ".ige", ".rrd", ".aux"];

  static FormatCapability IImageFormatMetadata<ErdasImagineFile>.Capabilities => FormatCapability.MultiImage;

  static bool? IImageFormatMetadata<ErdasImagineFile>.MatchesSignature(ReadOnlySpan<byte> header)
    => HfaDocument.HasSignature(header) ? true : null;

  static ErdasImagineFile IImageFormatReader<ErdasImagineFile>.FromSpan(ReadOnlySpan<byte> data) => ErdasImagineReader.FromSpan(data);
  static ErdasImagineFile IImageFormatReader<ErdasImagineFile>.FromFile(FileInfo file) => ErdasImagineReader.FromFile(file);
  static byte[] IImageFormatWriter<ErdasImagineFile>.ToBytes(ErdasImagineFile file) => ErdasImagineWriter.ToBytes(file);
  static void IImageFormatWriter<ErdasImagineFile>.WriteCompanions(ErdasImagineFile file, FileInfo target) => ErdasImagineWriter.WriteCompanions(file, target);

  /// <summary>The keyword prefix of the text entries that carry HFA's own structures through a <see cref="RawImage"/>.</summary>
  public const string KeywordPrefix = "HFA:";

  public int Width { get; init; }
  public int Height { get; init; }
  public IReadOnlyList<ErdasImagineLayer> Layers { get; init; } = [];

  /// <summary>The first layer's <c>Map_Info</c>.</summary>
  public ErdasImagineMapInfo? MapInfo { get; init; }

  /// <summary>GDAL's six-term affine transform, from <see cref="MapInfo"/> or an affine <c>MapToPixelXForm</c>.</summary>
  public double[]? GeoTransform { get; init; }

  public ErdasImagineProjection? Projection { get; init; }
  public ErdasImagineDatum? Datum { get; init; }

  /// <summary>The ESRI PE (WKT) coordinate system string in <c>ProjectionX</c>.</summary>
  public string? PeCoordinateSystem { get; init; }

  /// <summary>The items of the <c>GDAL_MetaData</c> table.</summary>
  public IReadOnlyList<KeyValuePair<string, string>> Metadata { get; init; } = [];

  /// <summary>The raster an auxiliary or overview file belongs to (<c>DependentFile</c>).</summary>
  public string? DependentFile { get; init; }

  /// <summary>Write side: run-length compress each block where that makes it smaller, as GDAL's <c>COMPRESSED=YES</c>.</summary>
  public bool Compressed { get; init; }

  /// <summary>Write side: keep the pixels in a spill file of this name (<c>USE_SPILL=YES</c>), written beside the <c>.img</c> by a path-aware write.</summary>
  public string? SpillFileName { get; init; }

  public static ImageInfo? ReadImageInfo(ReadOnlySpan<byte> header) {
    try {
      var file = ErdasImagineReader.ReadStructure(header);
      var plan = _Plan(file.Layers);
      return new(file.Width, file.Height, plan.BitsPerPixel, plan.ColorMode,
        file.Layers.Any(static l => l.Compressed) ? "RLE" : "None", 1 + _OverviewLevels(file.Layers));
    } catch (Exception exception) when (exception is InvalidDataException or ArgumentException or IndexOutOfRangeException or ArgumentOutOfRangeException) {
      return null;
    }
  }

  public static int ImageCount(ErdasImagineFile file) {
    ArgumentNullException.ThrowIfNull(file);
    return 1 + _OverviewLevels(file.Layers);
  }

  public static RawImage ToRawImage(ErdasImagineFile file) => ToRawImage(file, 0);

  public static RawImage ToRawImage(ErdasImagineFile file, int index) {
    ArgumentNullException.ThrowIfNull(file);
    if (file.Layers.Count == 0)
      throw new ArgumentException("The file has no layers.", nameof(file));

    var count = ImageCount(file);
    if (index < 0 || index >= count)
      throw new ArgumentOutOfRangeException(nameof(index), index, $"The file has {count} pages: the picture and {count - 1} overview levels.");

    var layers = index == 0 ? file.Layers : _Level(file.Layers, index - 1);
    var image = _Composite(layers);
    var metadata = _TextEntries(file);
    return metadata.Count == 0 ? image : new() {
      Width = image.Width,
      Height = image.Height,
      Format = image.Format,
      PixelData = image.PixelData,
      Palette = image.Palette,
      PaletteCount = image.PaletteCount,
      AlphaTable = image.AlphaTable,
      Metadata = new() { TextEntries = metadata },
    };
  }

  public static ErdasImagineFile FromRawImage(RawImage image) => ErdasImagineWriter.FromRawImage(image);

  // ==============================================================================================
  // The composite
  // ==============================================================================================

  private enum Depth { Eight, Sixteen, Float }

  private readonly record struct Plan(PixelFormat Format, int Colors, bool Alpha, Depth Depth, int BitsPerPixel, string ColorMode);

  private static Depth _DepthOf(ErdasImagineDataType type) => type switch {
    ErdasImagineDataType.U1 or ErdasImagineDataType.U2 or ErdasImagineDataType.U4 or ErdasImagineDataType.U8 or ErdasImagineDataType.S8 => Depth.Eight,
    ErdasImagineDataType.U16 or ErdasImagineDataType.S16 => Depth.Sixteen,
    _ => Depth.Float,
  };

  private static bool _IsIndexable(ErdasImagineLayer layer)
    => layer.ColorTable is { Count: > 0 and <= 256 } && layer.DataType is ErdasImagineDataType.U1 or ErdasImagineDataType.U2 or ErdasImagineDataType.U4 or ErdasImagineDataType.U8;

  private static Plan _Plan(IReadOnlyList<ErdasImagineLayer> layers) {
    var colors = layers.Count >= 3 ? 3 : 1;
    var alpha = layers.Count == colors + 1 && string.Equals(layers[colors].Name, "Alpha", StringComparison.OrdinalIgnoreCase);
    var used = colors + (alpha ? 1 : 0);
    if (colors == 1 && !alpha && _IsIndexable(layers[0]))
      return new(PixelFormat.Indexed8, 1, false, Depth.Eight, 8, "Indexed");

    var depth = Depth.Eight;
    for (var i = 0; i < used; ++i)
      depth = (Depth)Math.Max((int)depth, (int)_DepthOf(layers[i].DataType));

    var channels = colors + (alpha ? 1 : 0);
    var format = (colors, alpha, depth) switch {
      (1, false, Depth.Eight) => PixelFormat.Gray8,
      (1, false, Depth.Sixteen) => PixelFormat.Gray16,
      (1, false, _) => PixelFormat.GrayF32,
      (1, true, Depth.Eight) => PixelFormat.GrayAlpha16,
      (1, true, Depth.Sixteen) => PixelFormat.GrayAlpha32,
      (1, true, _) => PixelFormat.GrayAlphaF32,
      (_, false, Depth.Eight) => PixelFormat.Rgb24,
      (_, false, Depth.Sixteen) => PixelFormat.Rgb48,
      (_, false, _) => PixelFormat.RgbF32,
      (_, true, Depth.Eight) => PixelFormat.Rgba32,
      (_, true, Depth.Sixteen) => PixelFormat.Rgba64,
      _ => PixelFormat.RgbaF32,
    };

    var bits = channels * depth switch { Depth.Eight => 8, Depth.Sixteen => 16, _ => 32 };
    var mode = (colors, alpha) switch {
      (1, false) => "Grayscale",
      (1, true) => "GrayscaleAlpha",
      (_, false) => "RGB",
      _ => "RGBA",
    };

    return new(format, colors, alpha, depth, bits, mode);
  }

  private static RawImage _Composite(IReadOnlyList<ErdasImagineLayer> layers) {
    var plan = _Plan(layers);
    var first = layers[0];
    var pixels = first.Width * first.Height;
    foreach (var layer in layers.Take(plan.Colors + (plan.Alpha ? 1 : 0)))
      if (layer.Samples.Length < (long)pixels * HfaSamples.ElementSize(layer.DataType))
        throw new InvalidDataException($"Layer {layer.Name} carries no samples to show.");

    if (plan.Format == PixelFormat.Indexed8) {
      var table = first.ColorTable!;
      var indices = first.Samples[..pixels];

      // Values past the end of the table get black entries, so that every index has a colour.
      var entries = Math.Max(table.Count, indices.Length == 0 ? 0 : indices.Max() + 1);
      var palette = new byte[entries * 3];
      byte[]? alphaTable = null;
      for (var i = 0; i < table.Count; ++i) {
        palette[i * 3] = ErdasImagineColorTable.ToByte(table.Red[i]);
        palette[i * 3 + 1] = ErdasImagineColorTable.ToByte(table.Green[i]);
        palette[i * 3 + 2] = ErdasImagineColorTable.ToByte(table.Blue[i]);
        var opacity = ErdasImagineColorTable.ToByte(table.Opacity[i]);
        if (opacity != 255)
          alphaTable ??= Enumerable.Repeat((byte)255, entries).ToArray();
        if (alphaTable != null)
          alphaTable[i] = opacity;
      }

      return new() {
        Width = first.Width,
        Height = first.Height,
        Format = PixelFormat.Indexed8,
        PixelData = indices,
        Palette = palette,
        PaletteCount = entries,
        AlphaTable = alphaTable,
      };
    }

    var channels = plan.Colors + (plan.Alpha ? 1 : 0);
    var size = plan.Depth switch { Depth.Eight => 1, Depth.Sixteen => 2, _ => 4 };
    var data = new byte[(long)pixels * channels * size];
    for (var c = 0; c < channels; ++c) {
      var layer = layers[c];
      for (var i = 0; i < pixels; ++i) {
        var at = (i * channels + c) * size;
        switch (plan.Depth) {
          case Depth.Eight:
            data[at] = _Eight(layer, i);
            break;
          case Depth.Sixteen:
            BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(at), _Sixteen(layer, i));
            break;
          default:
            BinaryPrimitives.WriteSingleLittleEndian(data.AsSpan(at), (float)HfaSamples.ReadElement(layer.Samples, layer.DataType, i));
            break;
        }
      }
    }

    return new() { Width = first.Width, Height = first.Height, Format = plan.Format, PixelData = data };
  }

  private static byte _Eight(ErdasImagineLayer layer, int index) {
    var value = layer.Samples[index];
    return layer.DataType switch {
      ErdasImagineDataType.U1 => (byte)(value * 255),
      ErdasImagineDataType.U2 => (byte)(value * 85),
      ErdasImagineDataType.U4 => (byte)(value * 17),
      ErdasImagineDataType.S8 => (byte)((sbyte)value + 128),
      _ => value,
    };
  }

  private static ushort _Sixteen(ErdasImagineLayer layer, int index) => layer.DataType switch {
    ErdasImagineDataType.U16 => BinaryPrimitives.ReadUInt16LittleEndian(layer.Samples.AsSpan(index * 2)),
    ErdasImagineDataType.S16 => (ushort)(BinaryPrimitives.ReadInt16LittleEndian(layer.Samples.AsSpan(index * 2)) + 32768),
    _ => (ushort)(_Eight(layer, index) * 257),
  };

  // ==============================================================================================
  // Overview levels
  // ==============================================================================================

  /// <summary>How many overview levels every layer the composite uses has, at the same size in each.</summary>
  private static int _OverviewLevels(IReadOnlyList<ErdasImagineLayer> layers) {
    if (layers.Count == 0)
      return 0;

    var plan = _Plan(layers);
    var used = plan.Colors + (plan.Alpha ? 1 : 0);
    var levels = 0;
    for (; levels < layers[0].Overviews.Count; ++levels) {
      var reference = layers[0].Overviews[levels];
      for (var i = 1; i < used; ++i)
        if (layers[i].Overviews.Count <= levels || layers[i].Overviews[levels].Width != reference.Width || layers[i].Overviews[levels].Height != reference.Height)
          return levels;
    }

    return levels;
  }

  /// <summary>One overview level as layers; a thematic layer's colours carry down to an overview of the same type.</summary>
  private static List<ErdasImagineLayer> _Level(IReadOnlyList<ErdasImagineLayer> layers, int level) {
    var result = new List<ErdasImagineLayer>();
    foreach (var layer in layers) {
      if (layer.Overviews.Count <= level)
        break;

      var overview = layer.Overviews[level];
      result.Add(new() {
        Name = layer.Name,
        Width = overview.Width,
        Height = overview.Height,
        DataType = overview.DataType,
        Samples = overview.Samples,
        ColorTable = overview.ColorTable ?? (overview.DataType == layer.DataType ? layer.ColorTable : null),
      });
    }

    return result;
  }

  // ==============================================================================================
  // Metadata carried as text
  // ==============================================================================================

  private static string _Number(double value) => value.ToString("R", CultureInfo.InvariantCulture);

  private static string _Numbers(IEnumerable<double> values) => string.Join(" ", values.Select(_Number));

  /// <summary>Georeferencing, no-data and the <c>GDAL_MetaData</c> items, as keyword-tagged text a writer of any format can keep.</summary>
  internal static List<TextMetadataEntry> _TextEntries(ErdasImagineFile file) {
    var entries = new List<TextMetadataEntry>();
    foreach (var (key, value) in file.Metadata)
      entries.Add(new(key, value));

    void Add(string key, string? value) {
      if (value != null)
        entries.Add(new(KeywordPrefix + key, value));
    }

    if (file.GeoTransform != null)
      Add("GeoTransform", _Numbers(file.GeoTransform));

    if (file.MapInfo is { } map) {
      Add("MapInfo.proName", map.ProjectionName);
      Add("MapInfo.upperLeftCenter", _Numbers([map.UpperLeftCenterX, map.UpperLeftCenterY]));
      Add("MapInfo.lowerRightCenter", _Numbers([map.LowerRightCenterX, map.LowerRightCenterY]));
      Add("MapInfo.pixelSize", _Numbers([map.PixelWidth, map.PixelHeight]));
      Add("MapInfo.units", map.Units);
    }

    if (file.Projection is { } projection) {
      Add("Projection.proType", projection.ProjectionType.ToString(CultureInfo.InvariantCulture));
      Add("Projection.proNumber", projection.ProjectionNumber.ToString(CultureInfo.InvariantCulture));
      Add("Projection.proExeName", projection.ExeName);
      Add("Projection.proName", projection.Name);
      Add("Projection.proZone", projection.Zone.ToString(CultureInfo.InvariantCulture));
      Add("Projection.proParams", _Numbers(projection.Parameters));
      Add("Projection.sphereName", projection.SpheroidName);
      Add("Projection.spheroid", _Numbers([projection.SemiMajorAxis, projection.SemiMinorAxis, projection.EccentricitySquared, projection.Radius]));
    }

    if (file.Datum is { } datum) {
      Add("Datum.datumname", datum.Name);
      Add("Datum.type", datum.Type.ToString(CultureInfo.InvariantCulture));
      Add("Datum.params", _Numbers(datum.Parameters));
      Add("Datum.gridname", datum.GridName);
    }

    Add("PEString", file.PeCoordinateSystem);
    if (file.Layers.Count > 0 && file.Layers[0].NoData is { } noData)
      Add("NoData", _Number(noData));

    return entries;
  }

  /// <summary>Reads back what <see cref="_TextEntries"/> wrote: the structures, and the items left for <c>GDAL_MetaData</c>.</summary>
  internal static (ErdasImagineMapInfo? Map, double[]? GeoTransform, ErdasImagineProjection? Projection, ErdasImagineDatum? Datum, string? Pe, double? NoData, List<KeyValuePair<string, string>> Items)
    _FromTextEntries(ImageMetadata? metadata) {
    var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
    var items = new List<KeyValuePair<string, string>>();
    foreach (var entry in metadata?.TextEntries ?? []) {
      if (entry.Keyword.StartsWith(KeywordPrefix, StringComparison.OrdinalIgnoreCase))
        values[entry.Keyword[KeywordPrefix.Length..]] = entry.Text;
      else if (entry.Keyword.Length > 0)
        items.Add(new(entry.Keyword, entry.Text));
    }

    double[] Numbers(string key, int count) {
      var result = new double[count];
      if (!values.TryGetValue(key, out var text))
        return result;

      var parts = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
      for (var i = 0; i < Math.Min(count, parts.Length); ++i)
        double.TryParse(parts[i], NumberStyles.Float, CultureInfo.InvariantCulture, out result[i]);

      return result;
    }

    int Integer(string key) => values.TryGetValue(key, out var text) && int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var v) ? v : 0;
    string Text(string key) => values.GetValueOrDefault(key) ?? "";

    ErdasImagineMapInfo? map = null;
    if (values.ContainsKey("MapInfo.upperLeftCenter")) {
      var ul = Numbers("MapInfo.upperLeftCenter", 2);
      var lr = Numbers("MapInfo.lowerRightCenter", 2);
      var size = Numbers("MapInfo.pixelSize", 2);
      map = new(Text("MapInfo.proName"), ul[0], ul[1], lr[0], lr[1], size[0], size[1], Text("MapInfo.units"));
    }

    ErdasImagineProjection? projection = null;
    if (values.ContainsKey("Projection.proName")) {
      var spheroid = Numbers("Projection.spheroid", 4);
      projection = new(Integer("Projection.proType"), Integer("Projection.proNumber"), Text("Projection.proExeName"), Text("Projection.proName"),
        Integer("Projection.proZone"), Numbers("Projection.proParams", 15), Text("Projection.sphereName"), spheroid[0], spheroid[1], spheroid[2], spheroid[3]);
    }

    ErdasImagineDatum? datum = null;
    if (values.ContainsKey("Datum.datumname"))
      datum = new(Text("Datum.datumname"), Integer("Datum.type"), Numbers("Datum.params", 7), Text("Datum.gridname"));

    double? noData = values.TryGetValue("NoData", out var nd) && double.TryParse(nd, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed) ? parsed : null;
    var geoTransform = values.ContainsKey("GeoTransform") ? Numbers("GeoTransform", 6) : null;
    return (map, geoTransform, projection, datum, values.GetValueOrDefault("PEString"), noData, items);
  }
}
