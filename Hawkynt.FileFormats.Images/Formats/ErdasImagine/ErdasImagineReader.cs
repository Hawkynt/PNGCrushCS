using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace FileFormat.ErdasImagine;

/// <summary>Reads ERDAS IMAGINE (HFA) files, with their spill (<c>.ige</c>) and overview (<c>.rrd</c>) companions.</summary>
/// <remarks>
/// Converted from GDAL's <c>frmts/hfa</c> (MIT, see <c>THIRD-PARTY-NOTICE.GDAL.txt</c>): band discovery
/// from <c>HFAParseBandInfo</c>, block access from <c>HFABand::LoadBlockInfo</c>,
/// <c>LoadExternalBlockInfo</c>, <c>GetRasterBlock</c> and <c>NullBlock</c>, overviews from
/// <c>HFABand::LoadOverviews</c>, colour tables from <c>HFABand::GetPCT</c>, histograms from
/// <c>HFARasterBand::ReadHistogramMetadata</c>, georeferencing from <c>HFAGetMapInfo</c>,
/// <c>HFAGetGeoTransform</c>, <c>HFAGetProParameters</c>, <c>HFAGetDatum</c> and <c>HFAGetPEString</c>,
/// and dataset metadata from <c>HFAGetMetadata</c>.
/// <para/>
/// Where GDAL quietly returns zeros for a block that is not in the file, this refuses: a truncated
/// file is reported rather than shown as a picture with a black hole in it.
/// </remarks>
public static class ErdasImagineReader {

  /// <summary>The most bytes one layer's samples may take before the file is refused as oversized.</summary>
  public const long MaxLayerBytes = 1L << 30;

  /// <summary>The widest block a layer may declare; real files use 64, GDAL writes 32 to 2048.</summary>
  private const int _MAX_BLOCK = 1 << 14;

  public static ErdasImagineFile FromSpan(ReadOnlySpan<byte> data) => _Read(data.ToArray(), null, null);

  public static ErdasImagineFile FromBytes(byte[] data) => FromSpan(data);

  public static ErdasImagineFile FromStream(Stream stream) => FromSpan(StreamBytes.ReadAll(stream));

  /// <summary>Reads a file and whatever beside it the file refers to: spill files and <c>.rrd</c> overviews.</summary>
  /// <remarks>A spill file opened directly is read through the <c>.img</c> of the same name it belongs to.</remarks>
  public static ErdasImagineFile FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    if (!file.Exists)
      throw new FileNotFoundException("ERDAS IMAGINE file not found.", file.FullName);

    var data = File.ReadAllBytes(file.FullName);
    var directory = file.DirectoryName ?? ".";
    if (!HfaDocument.HasSignature(data) && data.AsSpan().StartsWith(HfaDocument.SpillSignature)) {
      foreach (var extension in new[] { ".img", ".IMG" }) {
        var owner = new FileInfo(Path.Combine(directory, Path.GetFileNameWithoutExtension(file.Name) + extension));
        if (owner.Exists)
          return FromFile(owner);
      }

      throw new InvalidDataException($"{file.Name} is an ERDAS IMAGINE spill file; it holds only pixels, and the .img that describes them is not beside it.");
    }

    return _Read(data, file.Name, name => {
      // A companion is named in the file; only its last component is used, so a name with a path in
      // it cannot reach outside the file's own folder.
      var path = Path.Combine(directory, Path.GetFileName(name.Replace('\\', '/')));
      return File.Exists(path) ? File.ReadAllBytes(path) : null;
    });
  }

  /// <summary>What <see cref="FromSpan"/> would decode, without decoding a single block.</summary>
  internal static ErdasImagineFile ReadStructure(ReadOnlySpan<byte> data) => _Read(data.ToArray(), null, null, pixels: false);

  private sealed class Context(Func<string, byte[]?>? companions) {
    private readonly Dictionary<string, HfaDocument?> _documents = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, byte[]?> _files = new(StringComparer.OrdinalIgnoreCase);

    public bool HasCompanions => companions != null;

    public byte[]? File(string name) {
      if (companions == null)
        return null;
      if (!this._files.TryGetValue(name, out var data))
        this._files[name] = data = companions(name);

      return data;
    }

    public HfaDocument? Document(string name) {
      if (this._documents.TryGetValue(name, out var document))
        return document;

      var data = this.File(name);
      document = data != null && HfaDocument.HasSignature(data) ? HfaDocument.Parse(data, Path.GetFileName(name)) : null;
      this._documents[name] = document;
      return document;
    }
  }

  private static ErdasImagineFile _Read(byte[] data, string? fileName, Func<string, byte[]?>? companions, bool pixels = true) {
    var document = HfaDocument.Parse(data, fileName);
    var context = new Context(companions);

    // HFAParseBandInfo: every Eimg_Layer directly under the root with a size is a band, and the
    // first whose size differs from the first band's ends the list.
    var layerNodes = new List<HfaNode>();
    int width = 0, height = 0;
    foreach (var node in document.Root.Children) {
      if (!string.Equals(node.TypeName, "Eimg_Layer", StringComparison.OrdinalIgnoreCase))
        continue;

      var record = node.Record;
      var w = record?.Long("width") ?? 0;
      var h = record?.Long("height") ?? 0;
      if (w <= 0 || h <= 0)
        continue;

      if (layerNodes.Count == 0) {
        width = (int)Math.Min(w, int.MaxValue);
        height = (int)Math.Min(h, int.MaxValue);
      } else if (w != width || h != height) {
        break;
      }

      layerNodes.Add(node);
    }

    var dependent = document.Root.Child("DependentFile")?.Record?.String("dependent");
    if (layerNodes.Count == 0)
      throw new InvalidDataException(
        dependent != null
          ? $"This HFA file only describes reduced-resolution overviews or statistics of {dependent}; it has no raster layer of its own."
          : "This HFA file has no raster layer (no Eimg_Layer under its root).");

    var layers = new List<ErdasImagineLayer>();
    for (var i = 0; i < layerNodes.Count; ++i)
      layers.Add(_Layer(layerNodes[i], i, context, pixels, dependent, overviews: true));

    var first = layerNodes[0];
    var mapInfo = _MapInfo(first);
    return new() {
      Width = width,
      Height = height,
      Layers = layers,
      MapInfo = mapInfo,
      GeoTransform = _GeoTransform(first, mapInfo, layerNodes.Count),
      Projection = _Projection(first),
      Datum = _Datum(first),
      PeCoordinateSystem = _PeString(first),
      Metadata = _Metadata(document.Root),
      DependentFile = dependent,
    };
  }

  // ==============================================================================================
  // Layers
  // ==============================================================================================

  private static ErdasImagineLayer _Layer(HfaNode node, int index, Context context, bool pixels, string? dependent, bool overviews) {
    var record = node.Record!;
    var width = (int)(record.Long("width") ?? 0);
    var height = (int)(record.Long("height") ?? 0);
    var blockWidth = (int)(record.Long("blockWidth") ?? 0);
    var blockHeight = (int)(record.Long("blockHeight") ?? 0);
    var pixelType = record.Long("pixelType") ?? -1;
    var name = node.Name.Length > 0 ? node.Name : $"Layer_{index + 1}";

    if (width <= 0 || height <= 0 || blockWidth is <= 0 or > _MAX_BLOCK || blockHeight is <= 0 or > _MAX_BLOCK)
      throw new InvalidDataException($"Layer {name} is {width}x{height} in {blockWidth}x{blockHeight} blocks, which no raster can be.");
    if (pixelType is < 0 or > (long)ErdasImagineDataType.C128)
      throw new InvalidDataException($"Layer {name} has pixel type {pixelType}, which the format does not define.");

    var type = (ErdasImagineDataType)pixelType;
    var bytes = (long)width * height * HfaSamples.ElementSize(type);
    if (bytes > MaxLayerBytes)
      throw new InvalidDataException($"Layer {name} is {width}x{height} {HfaSamples.NameOf(type)} — {bytes} bytes of samples, more than the {MaxLayerBytes} this reader will hold.");

    var noData = _NoData(node);
    var dms = node.Child("RasterDMS")?.Record;
    var samples = pixels ? _Samples(node, name, width, height, blockWidth, blockHeight, type, noData, context, dependent) : [];

    List<ErdasImagineLayer> reduced = [];
    if (overviews)
      foreach (var overview in _OverviewNodes(node, context)) {
        var subRecord = overview.Record;
        if (subRecord?.Long("width") is not > 0 || subRecord.Long("height") is not > 0)
          continue;

        reduced.Add(_Layer(overview, 0, context, pixels, dependent, overviews: false));
      }

    var (colorTable, histogram) = _DescriptorTable(node);
    return new() {
      Name = name,
      Width = width,
      Height = height,
      DataType = type,
      Thematic = record["layerType"] is HfaEnumValue { Value: 0 },
      BlockWidth = blockWidth,
      BlockHeight = blockHeight,
      Compressed = (dms?.Long("compressionType") ?? 0) != 0,
      Samples = samples,
      NoData = noData,
      ColorTable = colorTable,
      Histogram = histogram,
      Statistics = _Statistics(node),
      Overviews = reduced,
    };
  }

  private static double? _NoData(HfaNode node) {
    var value = node.Child("Eimg_NonInitializedValue")?.Record?.BaseData("valueBD");
    return value?.Value(0);
  }

  private static byte[] _Samples(HfaNode node, string name, int width, int height, int blockWidth, int blockHeight,
    ErdasImagineDataType type, double? noData, Context context, string? dependent) {
    var blocksPerRow = (width + blockWidth - 1) / blockWidth;
    var blocksPerColumn = (height + blockHeight - 1) / blockHeight;
    var blocks = (long)blocksPerRow * blocksPerColumn;
    var element = HfaSamples.ElementSize(type);
    var blockPixels = blockWidth * blockHeight;
    var rawSize = (int)(((long)blockPixels * HfaSamples.BitsOf(type) + 7) / 8);

    var reader = _BlockSource(node, name, type, blocksPerRow, blocksPerColumn, rawSize, context, dependent);
    var samples = new byte[(long)width * height * element];
    var buffer = new byte[(long)blockPixels * element];
    var fill = new byte[element];
    if (noData is { } nd)
      HfaSamples.WriteElement(fill, type, 0, nd);

    for (var block = 0L; block < blocks; ++block) {
      var (valid, compressed, data) = reader((int)block);
      if (!valid) {
        // NullBlock: a block never written holds the no-data value, or zero.
        for (var i = 0; i < blockPixels; ++i)
          fill.CopyTo(buffer, (long)i * element);
      } else if (compressed) {
        HfaRunLength.Decode(data.Span, buffer, blockPixels, type);
      } else {
        _Unpack(data.Span, buffer, blockPixels, type);
      }

      var bx = (int)(block % blocksPerRow) * blockWidth;
      var by = (int)(block / blocksPerRow) * blockHeight;
      var columns = Math.Min(blockWidth, width - bx);
      var rows = Math.Min(blockHeight, height - by);
      for (var row = 0; row < rows; ++row)
        Buffer.BlockCopy(buffer, row * blockWidth * element, samples, ((by + row) * width + bx) * element, columns * element);
    }

    return samples;
  }

  /// <summary>Raw block data: sub-byte samples packed low bits first, everything else little-endian.</summary>
  private static void _Unpack(ReadOnlySpan<byte> data, Span<byte> elements, int pixels, ErdasImagineDataType type) {
    if (HfaSamples.IsSubByte(type)) {
      for (var i = 0; i < pixels; ++i)
        elements[i] = (byte)HfaSamples.ReadSample(data, type, i);
      return;
    }

    data[..(pixels * HfaSamples.ElementSize(type))].CopyTo(elements);
  }

  /// <summary>Where each block's bytes are: the layer's own block list, or a spill file's layer stack.</summary>
  private static Func<int, (bool Valid, bool Compressed, ReadOnlyMemory<byte> Data)> _BlockSource(
    HfaNode node, string name, ErdasImagineDataType type, int blocksPerRow, int blocksPerColumn, int rawSize,
    Context context, string? dependent) {
    var blocks = blocksPerRow * blocksPerColumn;
    var file = node.Document.Data;

    var dmsNode = node.Child("RasterDMS");
    if (dmsNode != null) {
      var infos = dmsNode.Record?.Records("blockinfo") ?? [];
      if (infos.Length < blocks)
        throw new InvalidDataException($"Layer {name} has {blocks} blocks but its RasterDMS lists {infos.Length}; the file is truncated or corrupt.");

      return block => {
        var info = infos[block];
        var valid = (info.Long("logvalid") ?? 0) != 0;
        var compressed = (info.Long("compressionType") ?? 0) != 0;
        if (!valid)
          return (false, false, default);

        var offset = info.Long("offset") ?? 0;
        var size = compressed ? info.Long("size") ?? 0 : rawSize;
        if (size < 0 || offset < 0 || offset > file.Length - size)
          throw new InvalidDataException($"Block {block} of layer {name} lies at {offset}+{size}, outside the {file.Length}-byte file; it is truncated.");

        return (true, compressed, file.AsMemory((int)offset, (int)size));
      };
    }

    var external = node.Child("ExternalRasterDMS")?.Record;
    if (external == null)
      throw new InvalidDataException(
        dependent != null
          ? $"Layer {name} has no pixels of its own: this is an auxiliary file whose raster data is in {dependent}."
          : $"Layer {name} has neither a RasterDMS nor an ExternalRasterDMS, so there is no raster data to read.");

    var spillName = external.String("fileName") ?? "";
    var spill = _Spill(node.Document, spillName, context)
                ?? throw new InvalidDataException(
                  context.HasCompanions
                    ? $"Layer {name} keeps its pixels in the spill file {spillName}, which is not beside it."
                    : $"Layer {name} keeps its pixels in the spill file {spillName}; open the .img by its path so the spill file can be found.");

    if (!spill.AsSpan().StartsWith(HfaDocument.SpillSignature))
      throw new InvalidDataException($"The spill file {spillName} does not start with ERDAS_IMG_EXTERNAL_RASTER.");

    var stackCount = external.Long("layerStackCount") ?? 1;
    var stackIndex = external.Long("layerStackIndex") ?? 0;
    var validAt = _BigInt(external, "layerStackValidFlagsOffset");
    var dataAt = _BigInt(external, "layerStackDataOffset");
    var bytesPerRow = (blocksPerRow + 7) / 8;
    var mapBytes = (long)bytesPerRow * blocksPerColumn + 20;
    if (validAt < 0 || validAt > spill.Length - mapBytes || stackCount < 1 || stackIndex < 0 || stackIndex >= stackCount)
      throw new InvalidDataException($"The spill file {spillName} is too short for the block map layer {name} needs.");

    return block => {
      var column = block % blocksPerRow;
      var row = block / blocksPerRow;
      var bit = (long)row * bytesPerRow * 8 + column + 20 * 8;
      if (((spill[validAt + (bit >> 3)] >> (int)(bit & 7)) & 1) == 0)
        return (false, false, default);

      var offset = dataAt + (long)rawSize * block * stackCount + stackIndex * rawSize;
      if (offset < 0 || offset > spill.Length - rawSize)
        throw new InvalidDataException($"Block {block} of layer {name} lies at {offset} in the spill file {spillName}, past its end; it is truncated.");

      return (true, false, spill.AsMemory((int)offset, rawSize));
    };
  }

  /// <summary>A two-word offset, low word first (<c>GetBigIntField</c>).</summary>
  private static long _BigInt(HfaRecord record, string field) => record[field] switch {
    long[] { Length: >= 2 } words => (words[0] & 0xFFFFFFFF) | (words[1] << 32),
    long[] { Length: 1 } words => words[0],
    long value => value,
    _ => -1,
  };

  /// <summary><c>HFAGetIGEFilename</c>: the named spill file, or the file's own name with the spill's extension.</summary>
  private static byte[]? _Spill(HfaDocument document, string name, Context context) {
    if (name.Length == 0)
      return null;

    var data = context.File(name);
    if (data != null || document.FileName == null)
      return data;

    return context.File(Path.GetFileNameWithoutExtension(document.FileName) + Path.GetExtension(name));
  }

  private static IEnumerable<HfaNode> _OverviewNodes(HfaNode node, Context context) {
    var found = new List<HfaNode>();
    var names = node.Child("RRDNamesList")?.Record?.Records("nameList") ?? [];
    foreach (var entry in names) {
      var text = entry.String("string");
      var open = text?.IndexOf("(:", StringComparison.Ordinal) ?? -1;
      if (text == null || open < 0)
        continue;

      var fileName = Path.GetFileName(text[..open].Replace('\\', '/'));
      var document = string.Equals(fileName, node.Document.FileName, StringComparison.OrdinalIgnoreCase)
        ? node.Document
        : context.Document(fileName);

      // Users rename their files; GDAL then looks for this file's own name with .rrd.
      if (document == null && node.Document.FileName != null)
        document = context.Document(Path.GetFileNameWithoutExtension(node.Document.FileName) + ".rrd");
      if (document == null)
        continue;

      var path = text[(open + 2)..].TrimEnd(')').Replace(':', '.');
      var overview = document.Root.Named(path);
      if (overview != null)
        found.Add(overview);
    }

    if (found.Count > 0)
      return found;

    foreach (var child in node.Children)
      if (string.Equals(child.TypeName, "Eimg_Layer_SubSample", StringComparison.OrdinalIgnoreCase))
        found.Add(child);

    found.Sort((a, b) => (b.Record?.Long("width") ?? 0).CompareTo(a.Record?.Long("width") ?? 0));
    return found;
  }

  private static (ErdasImagineColorTable? ColorTable, double[]? Histogram) _DescriptorTable(HfaNode node) {
    var table = node.Child("Descriptor_Table");
    if (table == null)
      return (null, null);

    ErdasImagineColorTable? colors = null;
    var red = table.Child("Red")?.Record;
    var count = red?.Long("numRows") ?? 0;
    if (red != null && count is > 0 and <= 65536) {
      var columns = new double[4][];
      var ok = true;
      string[] names = ["Red", "Green", "Blue", "Opacity"];
      for (var i = 0; i < 4 && ok; ++i) {
        var column = table.Child(names[i])?.Record;
        columns[i] = column == null ? _Ones((int)count) : _Column(node.Document, column, (int)count, real: true) ?? [];
        ok = columns[i].Length == count;
      }

      if (ok) {
        // A BFUnique bin function puts entry i at the value values[i]; the gaps stay transparent black,
        // as they do in GDAL's colour table.
        if (_UniqueBins(table, (int)count) is { } values && values.All(static b => b is >= 0 and <= 65535)) {
          var size = (int)values.Max() + 1;
          var spread = new double[4][];
          for (var c = 0; c < 4; ++c) {
            spread[c] = new double[size];
            for (var i = 0; i < values.Length; ++i)
              spread[c][(int)values[i]] = columns[c][i];
          }

          columns = spread;
        }

        colors = new(columns[0], columns[1], columns[2], columns[3]);
      }
    }

    double[]? histogram = null;
    var histogramColumn = table.Child("Histogram")?.Record;
    var bins = histogramColumn?.Long("numRows") ?? 0;
    if (histogramColumn != null && bins is > 0 and <= 1_000_000) {
      var real = histogramColumn.String("dataType")?.StartsWith("real", StringComparison.OrdinalIgnoreCase) ?? false;
      histogram = _Column(node.Document, histogramColumn, (int)bins, real);

      // HFARasterBand::ReadHistogramMetadata: unique bin values that are small whole numbers
      // become the indices of the histogram.
      if (histogram != null && _UniqueBins(table, histogram.Length) is { } binValues
          && binValues.All(static v => v == Math.Floor(v) && v is >= 0 and <= 1000)) {
        var spread = new double[(int)binValues.Max() + 1];
        for (var i = 0; i < binValues.Length; ++i)
          spread[(int)binValues[i]] = histogram[i];
        histogram = spread;
      }
    }

    return (colors, histogram);
  }

  /// <summary><c>HFAReadBFUniqueBins</c>: the value each row of a descriptor table stands for, when its bin function says so.</summary>
  private static double[]? _UniqueBins(HfaNode table, int rows) {
    var function = table.Child("#Bin_Function840#");
    if (function == null || !string.Equals(function.TypeName, "Edsc_BinFunction840", StringComparison.OrdinalIgnoreCase))
      return null;

    var binFunction = function.Record?.Record("binFunction");
    if (binFunction == null || !string.Equals(binFunction.String("type"), "BFUnique", StringComparison.OrdinalIgnoreCase))
      return null;

    // The MIF object is a base array of f64: a header whose type word is at 20, the values from 24.
    var mif = binFunction.Bytes("MIFObject");
    if (mif == null || rows <= 0 || mif.Length < 24 + 8L * rows || mif[20] != 0x0A || mif[21] != 0)
      return null;

    var bins = new double[rows];
    for (var i = 0; i < rows; ++i)
      bins[i] = BinaryPrimitives.ReadDoubleLittleEndian(mif.AsSpan(24 + i * 8));

    return bins.Any(double.IsNaN) ? null : bins;
  }

  private static double[] _Ones(int count) {
    var ones = new double[count];
    Array.Fill(ones, 1.0);
    return ones;
  }

  private static double[]? _Column(HfaDocument document, HfaRecord column, int rows, bool real) {
    var at = column.Long("columnDataPtr") ?? 0;
    var size = real ? 8 : 4;
    if (at <= 0 || at > document.Data.Length - (long)rows * size)
      return null;

    var values = new double[rows];
    var data = document.Data.AsSpan((int)at);
    for (var i = 0; i < rows; ++i)
      values[i] = real ? BinaryPrimitives.ReadDoubleLittleEndian(data[(i * 8)..]) : BinaryPrimitives.ReadInt32LittleEndian(data[(i * 4)..]);

    return values;
  }

  private static ErdasImagineStatistics? _Statistics(HfaNode node) {
    var record = node.Child("Statistics")?.Record;
    if (record == null || !string.Equals(record.TypeName, "Esta_Statistics", StringComparison.Ordinal))
      return null;

    return new(
      record.Double("minimum") ?? 0, record.Double("maximum") ?? 0, record.Double("mean") ?? 0,
      record.Double("median") ?? 0, record.Double("mode") ?? 0, record.Double("stddev") ?? 0);
  }

  // ==============================================================================================
  // Georeferencing and metadata
  // ==============================================================================================

  private static ErdasImagineMapInfo? _MapInfo(HfaNode layer) {
    var node = layer.Child("Map_Info");
    if (node == null)
      foreach (var child in layer.Children)
        if (string.Equals(child.TypeName, "Eprj_MapInfo", StringComparison.OrdinalIgnoreCase)) {
          node = child;
          break;
        }

    var record = node?.Record;
    if (record == null)
      return null;

    var upperLeft = record.Record("upperLeftCenter");
    var lowerRight = record.Record("lowerRightCenter");
    var size = record.Record("pixelSize");

    // Some writers name the pixel size fields x and y (GDAL #3338).
    var pixelWidth = size?.Double("width") ?? size?.Double("x") ?? 0;
    var pixelHeight = size?.Double("height") ?? size?.Double("y") ?? 0;
    return new(
      record.String("proName") ?? "",
      upperLeft?.Double("x") ?? 0, upperLeft?.Double("y") ?? 0,
      lowerRight?.Double("x") ?? 0, lowerRight?.Double("y") ?? 0,
      pixelWidth, pixelHeight,
      record.String("units") ?? "");
  }

  /// <summary><c>HFAGetGeoTransform</c>: from the map info where there is one, else from an affine <c>MapToPixelXForm</c>.</summary>
  private static double[]? _GeoTransform(HfaNode layer, ErdasImagineMapInfo? mapInfo, int bands) {
    if (mapInfo != null)
      return GeoTransformOf(mapInfo);

    var xform = layer.Named("MapToPixelXForm.XForm0")?.Record;
    if (xform == null || layer.Named("MapToPixelXForm.XForm1") != null || bands == 0)
      return null;
    if (xform.Long("order") != 1 || xform.Long("numdimtransform") != 2 || xform.Long("numdimpolynomial") != 2 || xform.Long("termcount") != 3)
      return null;

    var matrix = xform.BaseData("polycoefmtx");
    var vector = xform.BaseData("polycoefvector");
    if (matrix == null || vector == null)
      return null;

    double[] forward = [
      vector.Value(0) ?? 0, matrix.Value(0) ?? 0, matrix.Value(2) ?? 0,
      vector.Value(1) ?? 0, matrix.Value(1) ?? 0, matrix.Value(3) ?? 0,
    ];

    // HFAInvGeoTransform, then from pixel centre to pixel corner.
    var transform = new double[6];
    var determinant = forward[1] * forward[5] - forward[2] * forward[4];
    if (Math.Abs(determinant) >= 1e-15) {
      var inverse = 1.0 / determinant;
      transform[1] = forward[5] * inverse;
      transform[4] = -forward[4] * inverse;
      transform[2] = -forward[2] * inverse;
      transform[5] = forward[1] * inverse;
      transform[0] = (forward[2] * forward[3] - forward[0] * forward[5]) * inverse;
      transform[3] = (-forward[1] * forward[3] + forward[0] * forward[4]) * inverse;
    }

    transform[0] -= transform[1] * 0.5;
    transform[0] -= transform[2] * 0.5;
    transform[3] -= transform[4] * 0.5;
    transform[3] -= transform[5] * 0.5;
    return transform;
  }

  /// <summary>The GDAL-order affine transform (origin x, pixel width, row rotation, origin y, column rotation, pixel height) a map info describes.</summary>
  public static double[] GeoTransformOf(ErdasImagineMapInfo mapInfo) {
    ArgumentNullException.ThrowIfNull(mapInfo);

    var transform = new double[6];
    transform[0] = mapInfo.UpperLeftCenterX - mapInfo.PixelWidth * 0.5;
    transform[1] = mapInfo.PixelWidth == 0 ? 1.0 : mapInfo.PixelWidth;
    transform[5] = mapInfo.UpperLeftCenterY >= mapInfo.LowerRightCenterY ? -mapInfo.PixelHeight : mapInfo.PixelHeight;
    if (transform[5] == 0)
      transform[5] = 1.0;

    transform[3] = mapInfo.UpperLeftCenterY - transform[5] * 0.5;

    // Arc-seconds, which GDAL turns into degrees.
    if (string.Equals(mapInfo.Units, "ds", StringComparison.OrdinalIgnoreCase))
      for (var i = 0; i < 6; ++i)
        transform[i] /= 3600.0;

    return transform;
  }

  private static ErdasImagineProjection? _Projection(HfaNode layer) {
    var record = layer.Child("Projection")?.Record;
    if (record == null || !string.Equals(record.TypeName, "Eprj_ProParameters", StringComparison.Ordinal))
      return null;

    var type = record.Long("proType") ?? -1;
    if (type is not (0 or 1))
      return null;

    var parameters = new double[15];
    var stored = record.Doubles("proParams") ?? [];
    Array.Copy(stored, parameters, Math.Min(15, stored.Length));
    var spheroid = record.Record("proSpheroid");
    return new(
      (int)type, (int)(record.Long("proNumber") ?? 0), record.String("proExeName") ?? "", record.String("proName") ?? "",
      (int)(record.Long("proZone") ?? 0), parameters,
      spheroid?.String("sphereName") ?? "", spheroid?.Double("a") ?? 0, spheroid?.Double("b") ?? 0,
      spheroid?.Double("eSquared") ?? 0, spheroid?.Double("radius") ?? 0);
  }

  private static ErdasImagineDatum? _Datum(HfaNode layer) {
    var record = layer.Named("Projection.Datum")?.Record;
    if (record == null)
      return null;

    var parameters = new double[7];
    var stored = record.Doubles("params") ?? [];
    Array.Copy(stored, parameters, Math.Min(7, stored.Length));
    var type = record.Long("type") ?? 3;
    return new(record.String("datumname") ?? "", type is < 0 or > 3 ? 3 : (int)type, parameters, record.String("gridname") ?? "");
  }

  /// <summary>
  /// The ESRI PE coordinate system in a <c>ProjectionX</c> node: a MIF object whose own dictionary
  /// travels with it, decoded through that dictionary.
  /// </summary>
  private static string? _PeString(HfaNode layer) {
    var node = layer.Child("ProjectionX");
    var projection = node?.Record?.Record("projection");
    var type = projection?.String("type");
    if (projection == null || !string.Equals(type, "PE_COORDSYS", StringComparison.OrdinalIgnoreCase))
      return null;

    var dictionaryText = projection.String("MIFDictionary");
    var mif = projection.Bytes("MIFObject");
    if (dictionaryText != null && mif != null) {
      var mifType = new HfaDictionary(dictionaryText).Find(type!);
      var text = mifType?.Decode(mif, 0).String("coordSys");
      if (!string.IsNullOrEmpty(text))
        return text;
    }

    return null;
  }

  /// <summary>The single-row <c>GDAL_MetaData</c> table under the root: one string column per item.</summary>
  private static List<KeyValuePair<string, string>> _Metadata(HfaNode root) {
    var items = new List<KeyValuePair<string, string>>();
    var table = root.Child("GDAL_MetaData");
    if (table == null || !string.Equals(table.TypeName, "Edsc_Table", StringComparison.OrdinalIgnoreCase) || table.Record?.Long("numrows") != 1)
      return items;

    var data = root.Document.Data;
    foreach (var column in table.Children) {
      if (column.Name.StartsWith('#'))
        continue;

      var record = column.Record;
      if (record == null || !string.Equals(record.String("dataType"), "string", StringComparison.OrdinalIgnoreCase))
        continue;

      var at = record.Long("columnDataPtr") ?? 0;
      var length = record.Long("maxNumChars") ?? 0;
      if (at <= 0)
        continue;
      if (length <= 0) {
        items.Add(new(column.Name, ""));
        continue;
      }

      if (at >= data.Length)
        continue;

      length = Math.Min(length, data.Length - at);
      items.Add(new(column.Name, HfaRecord.Text(data.AsSpan((int)at, (int)length))));
    }

    return items;
  }
}
