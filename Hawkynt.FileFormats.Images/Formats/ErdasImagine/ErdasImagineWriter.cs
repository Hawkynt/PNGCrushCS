using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using FileFormat.Core;

namespace FileFormat.ErdasImagine;

/// <summary>Writes ERDAS IMAGINE (HFA) files the way GDAL's HFA driver lays them out.</summary>
/// <remarks>
/// Converted from GDAL's <c>HFACreateLL</c>, <c>HFACreate</c>, <c>HFACreateLayer</c> and <c>HFACreateSpillStack</c>
/// (<c>hfaopen.cpp</c>), <c>HFABand::SetPCT</c> / <c>SetNoDataValue</c> (<c>hfaband.cpp</c>), the georeferencing
/// writers in <c>hfadataset.cpp</c> and <c>HFACompress</c> (<c>hfacompress.cpp</c>). The dictionary is GDAL's
/// <c>aszDefaultDD</c>, verbatim. Unlike GDAL, all the pointed-to data (blocks, column data, layer
/// dictionaries) goes before the node tree, so every node is written once, in order.
/// </remarks>
public static class ErdasImagineWriter {

  /// <summary>GDAL's default data dictionary (<c>aszDefaultDD</c> in <c>hfaopen.cpp</c>).</summary>
  private const string _DICTIONARY =
    "{1:lversion,1:LfreeList,1:LrootEntryPtr,1:sentryHeaderLength,1:LdictionaryPtr,}Ehfa_File," +
    "{1:Lnext,1:Lprev,1:Lparent,1:Lchild,1:Ldata,1:ldataSize,64:cname,32:ctype,1:tmodTime,}Ehfa_Entry," +
    "{16:clabel,1:LheaderPtr,}Ehfa_HeaderTag," +
    "{1:LfreeList,1:lfreeSize,}Ehfa_FreeListNode," +
    "{1:lsize,1:Lptr,}Ehfa_Data," +
    "{1:lwidth,1:lheight,1:e3:thematic,athematic,fft of real-valued data,layerType,1:e13:u1,u2,u4,u8,s8,u16,s16,u32,s32,f32,f64,c64,c128,pixelType,1:lblockWidth,1:lblockHeight,}Eimg_Layer," +
    "{1:lwidth,1:lheight,1:e3:thematic,athematic,fft of real-valued data,layerType,1:e13:u1,u2,u4,u8,s8,u16,s16,u32,s32,f32,f64,c64,c128,pixelType,1:lblockWidth,1:lblockHeight,}Eimg_Layer_SubSample," +
    "{1:e2:raster,vector,type,1:LdictionaryPtr,}Ehfa_Layer," +
    "{1:LspaceUsedForRasterData,}ImgFormatInfo831," +
    "{1:sfileCode,1:Loffset,1:lsize,1:e2:false,true,logvalid,1:e2:no compression,ESRI GRID compression,compressionType,}Edms_VirtualBlockInfo," +
    "{1:lmin,1:lmax,}Edms_FreeIDList," +
    "{1:lnumvirtualblocks,1:lnumobjectsperblock,1:lnextobjectnum,1:e2:no compression,RLC compression,compressionType,0:poEdms_VirtualBlockInfo,blockinfo,0:poEdms_FreeIDList,freelist,1:tmodTime,}Edms_State," +
    "{0:pcstring,}Emif_String," +
    "{1:oEmif_String,fileName,2:LlayerStackValidFlagsOffset,2:LlayerStackDataOffset,1:LlayerStackCount,1:LlayerStackIndex,}ImgExternalRaster," +
    "{1:oEmif_String,algorithm,0:poEmif_String,nameList,}Eimg_RRDNamesList," +
    "{1:oEmif_String,projection,1:oEmif_String,units,}Eimg_MapInformation," +
    "{1:oEmif_String,dependent,}Eimg_DependentFile," +
    "{1:oEmif_String,ImageLayerName,}Eimg_DependentLayerName," +
    "{1:lnumrows,1:lnumcolumns,1:e13:EGDA_TYPE_U1,EGDA_TYPE_U2,EGDA_TYPE_U4,EGDA_TYPE_U8,EGDA_TYPE_S8,EGDA_TYPE_U16,EGDA_TYPE_S16,EGDA_TYPE_U32,EGDA_TYPE_S32,EGDA_TYPE_F32,EGDA_TYPE_F64,EGDA_TYPE_C64,EGDA_TYPE_C128,datatype,1:e4:EGDA_SCALAR_OBJECT,EGDA_TABLE_OBJECT,EGDA_MATRIX_OBJECT,EGDA_RASTER_OBJECT,objecttype,}Egda_BaseData," +
    "{1:*bvalueBD,}Eimg_NonInitializedValue," +
    "{1:dx,1:dy,}Eprj_Coordinate," +
    "{1:dwidth,1:dheight,}Eprj_Size," +
    "{0:pcproName,1:*oEprj_Coordinate,upperLeftCenter,1:*oEprj_Coordinate,lowerRightCenter,1:*oEprj_Size,pixelSize,0:pcunits,}Eprj_MapInfo," +
    "{0:pcdatumname,1:e3:EPRJ_DATUM_PARAMETRIC,EPRJ_DATUM_GRID,EPRJ_DATUM_REGRESSION,type,0:pdparams,0:pcgridname,}Eprj_Datum," +
    "{0:pcsphereName,1:da,1:db,1:deSquared,1:dradius,}Eprj_Spheroid," +
    "{1:e2:EPRJ_INTERNAL,EPRJ_EXTERNAL,proType,1:lproNumber,0:pcproExeName,0:pcproName,1:lproZone,0:pdproParams,1:*oEprj_Spheroid,proSpheroid,}Eprj_ProParameters," +
    "{1:dminimum,1:dmaximum,1:dmean,1:dmedian,1:dmode,1:dstddev,}Esta_Statistics," +
    "{1:lnumBins,1:e4:direct,linear,logarithmic,explicit,binFunctionType,1:dminLimit,1:dmaxLimit,1:*bbinLimits,}Edsc_BinFunction," +
    "{0:poEmif_String,LayerNames,1:*bExcludedValues,1:oEmif_String,AOIname,1:lSkipFactorX,1:lSkipFactorY,1:*oEdsc_BinFunction,BinFunction,}Eimg_StatisticsParameters830," +
    "{1:lnumrows,}Edsc_Table," +
    "{1:lnumRows,1:LcolumnDataPtr,1:e4:integer,real,complex,string,dataType,1:lmaxNumChars,}Edsc_Column," +
    "{1:lposition,0:pcname,1:e2:EMSC_FALSE,EMSC_TRUE,editable,1:e3:LEFT,CENTER,RIGHT,alignment,0:pcformat,1:e3:DEFAULT,APPLY,AUTO-APPLY,formulamode,0:pcformula,1:dcolumnwidth,0:pcunits,1:e5:NO_COLOR,RED,GREEN,BLUE,COLOR,colorflag,0:pcgreenname,0:pcbluename,}Eded_ColumnAttributes_1," +
    "{1:lversion,1:lnumobjects,1:e2:EAOI_UNION,EAOI_INTERSECTION,operation,}Eaoi_AreaOfInterest," +
    "{1:x{0:pcstring,}Emif_String," +
    "type,1:x{0:pcstring,}Emif_String," +
    "MIFDictionary,0:pCMIFObject,}Emif_MIFObject," +
    "{1:x{1:x{0:pcstring,}Emif_String," +
    "type,1:x{0:pcstring,}Emif_String," +
    "MIFDictionary,0:pCMIFObject,}Emif_MIFObject," +
    "projection,1:x{0:pcstring,}Emif_String," +
    "title,}Eprj_MapProjection842," +
    "{0:poEmif_String,titleList,}Exfr_GenericXFormHeader," +
    "{1:lorder,1:lnumdimtransform,1:lnumdimpolynomial,1:ltermcount,0:plexponentlist,1:*bpolycoefmtx,1:*bpolycoefvector,}Efga_Polynomial," +
    ".";

  /// <summary>An <c>Ehfa_Entry</c> record padded to GDAL's <c>entryHeaderLength</c>.</summary>
  private const int _ENTRY_BYTES = 128;

  /// <summary>Where the spill file's block maps start: magic, a byte, five words, two bytes.</summary>
  private const int _SPILL_MAPS_AT = 26 + 1 + 5 * 4 + 2;

  /// <summary>The largest block side GDAL's reader and this one accept.</summary>
  private const int _MAX_BLOCK = 1 << 14;

  private const short _DATA_TYPE_REAL = 1;
  private const short _DATA_TYPE_STRING = 3;
  private const short _PIXEL_TYPE_F64 = 10;

  public static byte[] ToBytes(ErdasImagineFile file) {
    var (width, height) = _Validate(file);
    var spill = file.SpillFileName != null;
    var spillLayout = spill ? _SpillLayoutOf(file, width, height) : default;

    using var output = new MemoryStream();
    output.Write(HfaDocument.Signature);
    output.WriteByte(0);
    _Word(output, 20);

    // Ehfa_File: version, free list, root entry (patched below), entry header length, dictionary.
    _Word(output, 1);
    _Word(output, 0);
    _Word(output, 0);
    _Short(output, _ENTRY_BYTES);
    _Word(output, 38);
    output.Write(Encoding.ASCII.GetBytes(_DICTIONARY));
    output.WriteByte(0);

    var root = new Node("root", "root", null);
    root.Children.Add(new("IMGFormatInfo", "ImgFormatInfo831", new Fields().Int(spill ? 0 : _RasterBytes(file.Layers))));

    var mapInfo = file.MapInfo ?? _MapInfoOf(file.GeoTransform, width, height);
    for (var index = 0; index < file.Layers.Count; ++index) {
      var layer = file.Layers[index];
      var name = layer.Name.Length > 0 ? layer.Name : $"Layer_{index + 1}";
      var node = new Node(name, "Eimg_Layer", new Fields()
        .Int(width).Int(height)
        .Short(layer.Thematic ? 0 : 1)
        .Short((int)layer.DataType)
        .Int(spill ? spillLayout.BlockSize : layer.BlockWidth)
        .Int(spill ? spillLayout.BlockSize : layer.BlockHeight));
      root.Children.Add(node);

      var blockWidth = spill ? spillLayout.BlockSize : layer.BlockWidth;
      var blockHeight = spill ? spillLayout.BlockSize : layer.BlockHeight;
      if (spill)
        node.Children.Add(new("ExternalRasterDMS", "ImgExternalRaster", new Fields()
          .String(Path.GetFileName(file.SpillFileName!))
          .Int(spillLayout.MapsAt & 0xFFFFFFFF).Int(spillLayout.MapsAt >> 32)
          .Int(spillLayout.DataAt & 0xFFFFFFFF).Int(spillLayout.DataAt >> 32)
          .Int(file.Layers.Count).Int(index)));
      else
        node.Children.Add(_RasterDms(output, layer, width, height, file.Compressed));

      var layerDictionary = $"{{{blockWidth * blockHeight}:{_DataCode(layer.DataType)}data,}}RasterDMS,.";
      var dictionaryAt = _Blob(output, Encoding.ASCII.GetBytes(layerDictionary + "\0"));
      node.Children.Add(new("Ehfa_Layer", "Ehfa_Layer", new Fields().Short(0).Int(dictionaryAt)));

      if (layer.NoData is { } noData)
        node.Children.Add(new("Eimg_NonInitializedValue", "Eimg_NonInitializedValue", new Fields()
          .Pointer(1, f => f.Int(1).Int(1).Short(_PIXEL_TYPE_F64).Short(0).Double(noData))));

      if (_DescriptorTable(output, layer) is { } table)
        node.Children.Add(table);

      if (layer.Statistics is { } s)
        node.Children.Add(new("Statistics", "Esta_Statistics", new Fields()
          .Double(s.Minimum).Double(s.Maximum).Double(s.Mean).Double(s.Median).Double(s.Mode).Double(s.StandardDeviation)));

      if (mapInfo != null)
        node.Children.Add(new("Map_Info", "Eprj_MapInfo", new Fields()
          .String(mapInfo.ProjectionName)
          .Pointer(1, f => f.Double(mapInfo.UpperLeftCenterX).Double(mapInfo.UpperLeftCenterY))
          .Pointer(1, f => f.Double(mapInfo.LowerRightCenterX).Double(mapInfo.LowerRightCenterY))
          .Pointer(1, f => f.Double(mapInfo.PixelWidth).Double(mapInfo.PixelHeight))
          .String(mapInfo.Units)));

      if (file.Projection is { } p) {
        var projection = new Node("Projection", "Eprj_ProParameters", new Fields()
          .Short(p.ProjectionType).Int(p.ProjectionNumber)
          .String(p.ExeName).String(p.Name)
          .Int(p.Zone)
          .Doubles(p.Parameters)
          .Pointer(1, f => f.String(p.SpheroidName).Double(p.SemiMajorAxis).Double(p.SemiMinorAxis).Double(p.EccentricitySquared).Double(p.Radius)));
        if (file.Datum is { } d)
          projection.Children.Add(new("Datum", "Eprj_Datum", new Fields().String(d.Name).Short(d.Type).Doubles(d.Parameters).String(d.GridName)));
        node.Children.Add(projection);
      }

      if (!string.IsNullOrEmpty(file.PeCoordinateSystem)) {
        // The MIF object is a PE_COORDSYS record whose string pointer GDAL writes relative to the object.
        var mif = new Fields().String(file.PeCoordinateSystem).Build(0);
        node.Children.Add(new("ProjectionX", "Eprj_MapProjection842", new Fields()
          .String("PE_COORDSYS")
          .String("{0:pcstring,}Emif_String,{1:x{0:pcstring,}Emif_String,coordSys,}PE_COORDSYS,.")
          .Pointer(mif.Length, f => f.Raw(mif))
          .String("PE")));
      }
    }

    if (file.Metadata.Count > 0) {
      var table = new Node("GDAL_MetaData", "Edsc_Table", new Fields().Int(1));
      var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
      foreach (var (key, value) in file.Metadata.Reverse()) {
        if (key.Length == 0 || !seen.Add(key))
          continue;

        var text = Encoding.Latin1.GetBytes(value + "\0");
        var at = _Blob(output, text);
        table.Children.Insert(0, new(key, "Edsc_Column", new Fields().Int(1).Int(at).Short(_DATA_TYPE_STRING).Int(text.Length)));
      }

      root.Children.Add(table);
    }

    // The node tree, in pre-order: each entry header followed by its data.
    var positions = new Dictionary<Node, long>();
    var cursor = output.Position;
    _Place(root, positions, ref cursor);
    _WriteNode(output, root, null, positions);

    var bytes = output.ToArray();
    BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(28), checked((uint)positions[root]));
    return bytes;
  }

  /// <summary>Writes the spill file a <see cref="ErdasImagineFile.SpillFileName"/> asks for beside <paramref name="target"/>.</summary>
  public static void WriteCompanions(ErdasImagineFile file, FileInfo target) {
    ArgumentNullException.ThrowIfNull(file);
    ArgumentNullException.ThrowIfNull(target);
    if (file.SpillFileName == null)
      return;

    var directory = target.DirectoryName ?? Directory.GetCurrentDirectory();
    File.WriteAllBytes(Path.Combine(directory, Path.GetFileName(file.SpillFileName)), SpillBytes(file));
  }

  /// <summary>The spill (<c>.ige</c>) file: GDAL's header, one all-valid block map per layer, then the blocks of all layers interleaved block by block.</summary>
  public static byte[] SpillBytes(ErdasImagineFile file) {
    var (width, height) = _Validate(file);
    if (file.SpillFileName == null)
      throw new ArgumentException("The file keeps its pixels in itself; set SpillFileName to write them to a spill file.", nameof(file));

    var layout = _SpillLayoutOf(file, width, height);
    var count = file.Layers.Count;
    var blocks = layout.BlocksPerRow * layout.BlocksPerColumn;
    var result = new byte[checked(layout.DataAt + (long)layout.BlockBytes * blocks * count)];
    var span = result.AsSpan();
    HfaDocument.SpillSignature.CopyTo(span);
    span[26] = 1;
    BinaryPrimitives.WriteInt32LittleEndian(span[27..], count);
    BinaryPrimitives.WriteInt32LittleEndian(span[31..], width);
    BinaryPrimitives.WriteInt32LittleEndian(span[35..], height);
    BinaryPrimitives.WriteInt32LittleEndian(span[39..], layout.BlockSize);
    BinaryPrimitives.WriteInt32LittleEndian(span[43..], layout.BlockSize);
    span[47] = 3;

    var bytesPerRow = (layout.BlocksPerRow + 7) / 8;
    var remainder = layout.BlocksPerRow % 8;
    for (var i = 0; i < count; ++i) {
      var map = span[(int)(_SPILL_MAPS_AT + (long)i * (20 + layout.MapBytes))..];
      BinaryPrimitives.WriteInt32LittleEndian(map, 1);
      BinaryPrimitives.WriteInt32LittleEndian(map[8..], layout.BlocksPerColumn);
      BinaryPrimitives.WriteInt32LittleEndian(map[12..], layout.BlocksPerRow);
      BinaryPrimitives.WriteInt32LittleEndian(map[16..], 0x30000);
      map.Slice(20, layout.MapBytes).Fill(0xFF);
      if (remainder != 0)
        for (var b = bytesPerRow - 1; b < layout.MapBytes; b += bytesPerRow)
          map[20 + b] = (byte)((1 << remainder) - 1);
    }

    for (var block = 0; block < blocks; ++block)
      for (var i = 0; i < count; ++i) {
        var layer = file.Layers[i];
        var elements = _BlockElements(layer, width, height, layout.BlockSize, layout.BlockSize, block % layout.BlocksPerRow, block / layout.BlocksPerRow);
        _Pack(elements, layer.DataType).CopyTo(span[(int)(layout.DataAt + ((long)block * count + i) * layout.BlockBytes)..]);
      }

    return result;
  }

  // ==============================================================================================
  // From a RawImage
  // ==============================================================================================

  public static ErdasImagineFile FromRawImage(RawImage image) {
    ArgumentNullException.ThrowIfNull(image);
    if (image.Width <= 0 || image.Height <= 0)
      throw new ArgumentException($"A {image.Width}x{image.Height} picture has no pixels to write.", nameof(image));

    var meta = ErdasImagineFile._FromTextEntries(image.Metadata);
    List<ErdasImagineLayer> layers = image.IsIndexed && image.Format != PixelFormat.Indexed16
      ? [_IndexedLayer(image.EnsureFormat(PixelFormat.Indexed8))]
      : _Layers(image);

    if (meta.NoData is { } noData)
      layers = layers.Select(l => _With(l, noData)).ToList();

    return new() {
      Width = image.Width,
      Height = image.Height,
      Layers = layers,
      MapInfo = meta.Map,
      GeoTransform = meta.Map != null ? ErdasImagineReader.GeoTransformOf(meta.Map) : meta.GeoTransform,
      Projection = meta.Projection,
      Datum = meta.Datum,
      PeCoordinateSystem = meta.Pe,
      Metadata = meta.Items,
    };
  }

  private static ErdasImagineLayer _With(ErdasImagineLayer layer, double noData) => new() {
    Name = layer.Name,
    Width = layer.Width,
    Height = layer.Height,
    DataType = layer.DataType,
    Thematic = layer.Thematic,
    Samples = layer.Samples,
    ColorTable = layer.ColorTable,
    NoData = noData,
  };

  private static ErdasImagineLayer _IndexedLayer(RawImage image) {
    var pixels = image.Width * image.Height;
    var indices = image.PixelData[..pixels];
    var entries = Math.Max(image.PaletteCount, pixels == 0 ? 0 : indices.Max() + 1);
    var type = entries switch {
      <= 2 => ErdasImagineDataType.U1,
      <= 4 => ErdasImagineDataType.U2,
      <= 16 => ErdasImagineDataType.U4,
      _ => ErdasImagineDataType.U8,
    };

    var red = new double[entries];
    var green = new double[entries];
    var blue = new double[entries];
    var opacity = new double[entries];
    var palette = image.Palette ?? [];
    for (var i = 0; i < entries; ++i) {
      if (i * 3 + 2 < palette.Length && i < image.PaletteCount) {
        red[i] = palette[i * 3] / 255.0;
        green[i] = palette[i * 3 + 1] / 255.0;
        blue[i] = palette[i * 3 + 2] / 255.0;
      }

      opacity[i] = image.AlphaTable != null && i < image.AlphaTable.Length ? image.AlphaTable[i] / 255.0 : 1.0;
    }

    return new() {
      Name = "Layer_1",
      Width = image.Width,
      Height = image.Height,
      DataType = type,
      Thematic = true,
      Samples = indices,
      ColorTable = new(red, green, blue, opacity),
    };
  }

  private static List<ErdasImagineLayer> _Layers(RawImage image) {
    var (format, type, channels) = image.Format switch {
      PixelFormat.Gray8 => (PixelFormat.Gray8, ErdasImagineDataType.U8, 1),
      PixelFormat.GrayAlpha16 => (PixelFormat.GrayAlpha16, ErdasImagineDataType.U8, 2),
      PixelFormat.Gray16 or PixelFormat.Gray10 => (PixelFormat.Gray16, ErdasImagineDataType.U16, 1),
      PixelFormat.GrayAlpha32 => (PixelFormat.GrayAlpha32, ErdasImagineDataType.U16, 2),
      PixelFormat.GrayF32 or PixelFormat.GrayF16 => (PixelFormat.GrayF32, ErdasImagineDataType.F32, 1),
      PixelFormat.GrayAlphaF32 or PixelFormat.GrayAlphaF16 => (PixelFormat.GrayAlphaF32, ErdasImagineDataType.F32, 2),
      PixelFormat.Rgb24 or PixelFormat.Bgr24 => (PixelFormat.Rgb24, ErdasImagineDataType.U8, 3),
      PixelFormat.Rgba32 or PixelFormat.Bgra32 or PixelFormat.Argb32 => (PixelFormat.Rgba32, ErdasImagineDataType.U8, 4),
      PixelFormat.Rgb48 => (PixelFormat.Rgb48, ErdasImagineDataType.U16, 3),
      PixelFormat.Rgba64 => (PixelFormat.Rgba64, ErdasImagineDataType.U16, 4),
      PixelFormat.RgbF32 or PixelFormat.RgbF16 => (PixelFormat.RgbF32, ErdasImagineDataType.F32, 3),
      PixelFormat.RgbaF32 or PixelFormat.RgbaF16 => (PixelFormat.RgbaF32, ErdasImagineDataType.F32, 4),
      _ when image.HasAlpha => (PixelFormat.Rgba32, ErdasImagineDataType.U8, 4),
      _ => (PixelFormat.Rgb24, ErdasImagineDataType.U8, 3),
    };

    var data = image.EnsureFormat(format).PixelData;
    var pixels = image.Width * image.Height;
    var size = HfaSamples.ElementSize(type);
    var layers = new List<ErdasImagineLayer>(channels);
    for (var c = 0; c < channels; ++c) {
      var samples = new byte[pixels * size];
      for (var i = 0; i < pixels; ++i) {
        var at = (i * channels + c) * size;
        switch (size) {
          case 1:
            samples[i] = data[at];
            break;
          case 2:
            // RawImage keeps 16-bit samples big-endian; HFA keeps them little-endian.
            samples[i * 2] = data[at + 1];
            samples[i * 2 + 1] = data[at];
            break;
          default:
            data.AsSpan(at, 4).CopyTo(samples.AsSpan(i * 4));
            break;
        }
      }

      var alpha = c == channels - 1 && channels is 2 or 4;
      layers.Add(new() {
        Name = alpha ? "Alpha" : $"Layer_{c + 1}",
        Width = image.Width,
        Height = image.Height,
        DataType = type,
        Samples = samples,
      });
    }

    return layers;
  }

  // ==============================================================================================
  // Layers
  // ==============================================================================================

  private static (int Width, int Height) _Validate(ErdasImagineFile file) {
    ArgumentNullException.ThrowIfNull(file);
    if (file.Layers.Count == 0)
      throw new ArgumentException("An HFA raster needs at least one layer.", nameof(file));

    var width = file.Width > 0 ? file.Width : file.Layers[0].Width;
    var height = file.Height > 0 ? file.Height : file.Layers[0].Height;
    if (width <= 0 || height <= 0)
      throw new ArgumentException($"A {width}x{height} raster has no pixels to write.", nameof(file));

    foreach (var layer in file.Layers) {
      if (layer.Width != width || layer.Height != height)
        throw new ArgumentException($"Layer {layer.Name} is {layer.Width}x{layer.Height} in a {width}x{height} raster; every layer has to be the raster's size.", nameof(file));
      if (!Enum.IsDefined(layer.DataType))
        throw new ArgumentException($"Layer {layer.Name} has pixel type {(int)layer.DataType}, which the format does not define.", nameof(file));
      if (layer.BlockWidth is <= 0 or > _MAX_BLOCK || layer.BlockHeight is <= 0 or > _MAX_BLOCK)
        throw new ArgumentException($"Layer {layer.Name} has {layer.BlockWidth}x{layer.BlockHeight} blocks; a side has to be 1 to {_MAX_BLOCK}.", nameof(file));

      var needed = (long)width * height * HfaSamples.ElementSize(layer.DataType);
      if (layer.Samples.Length != needed)
        throw new ArgumentException($"Layer {layer.Name} has {layer.Samples.Length} bytes of samples; a {width}x{height} {HfaSamples.NameOf(layer.DataType)} layer has {needed}.", nameof(file));
    }

    return (width, height);
  }

  private static char _DataCode(ErdasImagineDataType type) => type switch {
    ErdasImagineDataType.U1 => '1',
    ErdasImagineDataType.U2 => '2',
    ErdasImagineDataType.U4 => '4',
    ErdasImagineDataType.U8 => 'c',
    ErdasImagineDataType.S8 => 'C',
    ErdasImagineDataType.U16 => 's',
    ErdasImagineDataType.S16 => 'S',

    // GDAL notes that IMAGINE wants L for either 32-bit integer.
    ErdasImagineDataType.U32 or ErdasImagineDataType.S32 => 'L',
    ErdasImagineDataType.F32 => 'f',
    ErdasImagineDataType.F64 => 'd',
    ErdasImagineDataType.C64 => 'm',
    _ => 'M',
  };

  private static int _BlockBytes(ErdasImagineDataType type, int blockWidth, int blockHeight)
    => checked((int)(((long)blockWidth * blockHeight * HfaSamples.BitsOf(type) + 7) / 8));

  private static long _RasterBytes(IReadOnlyList<ErdasImagineLayer> layers) {
    var total = 0L;
    foreach (var layer in layers) {
      var blocks = (long)_Blocks(layer.Width, layer.BlockWidth) * _Blocks(layer.Height, layer.BlockHeight);
      total += blocks * _BlockBytes(layer.DataType, layer.BlockWidth, layer.BlockHeight);
    }

    return Math.Min(total, uint.MaxValue);
  }

  private static int _Blocks(int size, int block) => (size + block - 1) / block;

  /// <summary>One block's unpacked samples; the part past the raster's edge stays zero.</summary>
  private static byte[] _BlockElements(ErdasImagineLayer layer, int width, int height, int blockWidth, int blockHeight, int column, int row) {
    var size = HfaSamples.ElementSize(layer.DataType);
    var elements = new byte[blockWidth * blockHeight * size];
    var x0 = column * blockWidth;
    var y0 = row * blockHeight;
    var span = Math.Min(blockWidth, width - x0) * size;
    for (var y = 0; y < blockHeight && y0 + y < height; ++y)
      layer.Samples.AsSpan(((y0 + y) * width + x0) * size, span).CopyTo(elements.AsSpan(y * blockWidth * size));

    return elements;
  }

  /// <summary>Raw block data: sub-byte samples packed low bits first, everything else as it is.</summary>
  private static byte[] _Pack(byte[] elements, ErdasImagineDataType type) {
    var bits = HfaSamples.BitsOf(type);
    if (bits >= 8)
      return elements;

    var packed = new byte[(elements.Length * bits + 7) / 8];
    var mask = (1 << bits) - 1;
    for (var i = 0; i < elements.Length; ++i) {
      var bit = i * bits;
      packed[bit >> 3] |= (byte)((elements[i] & mask) << (bit & 7));
    }

    return packed;
  }

  /// <summary>The block list (<c>Edms_State</c>), with every block's bytes written ahead of the node tree.</summary>
  private static Node _RasterDms(Stream output, ErdasImagineLayer layer, int width, int height, bool compressed) {
    var blocksPerRow = _Blocks(width, layer.BlockWidth);
    var blocks = blocksPerRow * _Blocks(height, layer.BlockHeight);
    var pixels = layer.BlockWidth * layer.BlockHeight;
    var infos = new (long Offset, int Size, bool Compressed)[blocks];
    for (var block = 0; block < blocks; ++block) {
      var elements = _BlockElements(layer, width, height, layer.BlockWidth, layer.BlockHeight, block % blocksPerRow, block / blocksPerRow);
      var packed = compressed ? HfaRunLength.Encode(elements, pixels, layer.DataType) : null;
      var data = packed ?? _Pack(elements, layer.DataType);
      infos[block] = (_Blob(output, data), data.Length, packed != null);
    }

    return new("RasterDMS", "Edms_State", new Fields()
      .Int(blocks)
      .Int(pixels)
      .Int((long)pixels * blocks)
      .Short(compressed ? 1 : 0)
      .Pointer(blocks, f => {
        foreach (var (offset, size, packed) in infos)
          f.Short(0).Int(offset).Int(size).Short(1).Short(packed ? 1 : 0);
      })
      .Pointer(0, null)
      .Int(0));
  }

  /// <summary>The colour table and histogram (<c>Descriptor_Table</c>), as GDAL's <c>SetPCT</c> writes them.</summary>
  private static Node? _DescriptorTable(Stream output, ErdasImagineLayer layer) {
    var table = layer.ColorTable;
    var histogram = layer.Histogram;
    if (table == null && histogram == null)
      return null;

    var rows = Math.Max(table?.Count ?? 0, histogram?.Length ?? 0);
    var node = new Node("Descriptor_Table", "Edsc_Table", new Fields().Int(rows));
    node.Children.Add(new("#Bin_Function#", "Edsc_BinFunction", new Fields()
      .Int(rows).Short(0).Double(0).Double(rows - 1).Pointer(0, null)));

    void Column(string name, double[] values) {
      var bytes = new byte[values.Length * 8];
      for (var i = 0; i < values.Length; ++i)
        BinaryPrimitives.WriteDoubleLittleEndian(bytes.AsSpan(i * 8), values[i]);

      node.Children.Add(new(name, "Edsc_Column", new Fields().Int(values.Length).Int(_Blob(output, bytes)).Short(_DATA_TYPE_REAL).Int(0)));
    }

    if (histogram != null)
      Column("Histogram", histogram);

    if (table != null) {
      Column("Red", table.Red);
      Column("Green", table.Green);
      Column("Blue", table.Blue);
      Column("Opacity", table.Opacity);
    }

    return node;
  }

  /// <summary>GDAL's inverse of <see cref="ErdasImagineReader.GeoTransformOf"/>, for a north-up transform; a rotated one has no <c>Map_Info</c>.</summary>
  private static ErdasImagineMapInfo? _MapInfoOf(double[]? transform, int width, int height) {
    if (transform is not { Length: 6 } || transform[2] != 0 || transform[4] != 0)
      return null;

    var upperLeftX = transform[0] + transform[1] * 0.5;
    var upperLeftY = transform[3] + transform[5] * 0.5;
    return new("Unknown",
      upperLeftX, upperLeftY,
      upperLeftX + (width - 1) * transform[1], upperLeftY + (height - 1) * transform[5],
      transform[1], Math.Abs(transform[5]),
      "meters");
  }

  // ==============================================================================================
  // Spill layout
  // ==============================================================================================

  private readonly record struct SpillLayout(int BlockSize, int BlocksPerRow, int BlocksPerColumn, int BlockBytes, int MapBytes, long MapsAt, long DataAt);

  /// <summary>GDAL's spill stack: square blocks and one pixel type for all layers, which share one block geometry.</summary>
  private static SpillLayout _SpillLayoutOf(ErdasImagineFile file, int width, int height) {
    var first = file.Layers[0];
    var size = first.BlockWidth;
    foreach (var layer in file.Layers) {
      if (layer.BlockWidth != size || layer.BlockHeight != size)
        throw new ArgumentException($"A spill file stacks square blocks of one size; layer {layer.Name} has {layer.BlockWidth}x{layer.BlockHeight} where layer {first.Name} has {size}x{size}.", nameof(file));
      if (layer.DataType != first.DataType)
        throw new ArgumentException($"A spill file stacks layers of one pixel type; layer {layer.Name} is {HfaSamples.NameOf(layer.DataType)} where layer {first.Name} is {HfaSamples.NameOf(first.DataType)}.", nameof(file));
    }

    var blocksPerRow = _Blocks(width, size);
    var blocksPerColumn = _Blocks(height, size);
    var mapBytes = (blocksPerRow + 7) / 8 * blocksPerColumn;
    var dataAt = _SPILL_MAPS_AT + (long)file.Layers.Count * (20 + mapBytes);
    return new(size, blocksPerRow, blocksPerColumn, _BlockBytes(first.DataType, size, size), mapBytes, _SPILL_MAPS_AT, dataAt);
  }

  // ==============================================================================================
  // The node tree
  // ==============================================================================================

  private sealed class Node(string name, string type, Fields? data) {
    public string Name { get; } = name;
    public string Type { get; } = type;
    public Fields? Data { get; } = data;
    public List<Node> Children { get; } = [];
  }

  private static void _Place(Node node, Dictionary<Node, long> positions, ref long cursor) {
    positions[node] = cursor;
    cursor += _ENTRY_BYTES + (node.Data?.Length ?? 0);
    foreach (var child in node.Children)
      _Place(child, positions, ref cursor);
  }

  private static void _WriteNode(Stream output, Node node, Node? parent, Dictionary<Node, long> positions) {
    var siblings = parent?.Children;
    var index = siblings?.IndexOf(node) ?? 0;
    var at = positions[node];
    var data = node.Data?.Build(at + _ENTRY_BYTES) ?? [];

    Span<byte> entry = stackalloc byte[_ENTRY_BYTES];
    entry.Clear();
    _Pointer(entry, 0, siblings != null && index + 1 < siblings.Count ? positions[siblings[index + 1]] : 0);
    _Pointer(entry, 4, siblings != null && index > 0 ? positions[siblings[index - 1]] : 0);
    _Pointer(entry, 8, parent != null ? positions[parent] : 0);
    _Pointer(entry, 12, node.Children.Count > 0 ? positions[node.Children[0]] : 0);
    _Pointer(entry, 16, data.Length > 0 ? at + _ENTRY_BYTES : 0);
    BinaryPrimitives.WriteInt32LittleEndian(entry[20..], data.Length);
    _Name(entry.Slice(24, 64), node.Name);
    _Name(entry.Slice(88, 32), node.Type);

    output.Write(entry);
    output.Write(data);
    foreach (var child in node.Children)
      _WriteNode(output, child, node, positions);
  }

  private static void _Pointer(Span<byte> entry, int at, long value) => BinaryPrimitives.WriteUInt32LittleEndian(entry[at..], checked((uint)value));

  private static void _Name(Span<byte> field, string name) {
    var bytes = Encoding.Latin1.GetBytes(name);
    bytes.AsSpan(0, Math.Min(bytes.Length, field.Length - 1)).CopyTo(field);
  }

  private static long _Blob(Stream output, ReadOnlySpan<byte> data) {
    var at = output.Position;
    if (at > uint.MaxValue - (long)data.Length)
      throw new InvalidOperationException("The raster does not fit in the 4 GiB an HFA file can address; write it with a spill file.");

    output.Write(data);
    return at;
  }

  private static void _Word(Stream output, uint value) {
    Span<byte> buffer = stackalloc byte[4];
    BinaryPrimitives.WriteUInt32LittleEndian(buffer, value);
    output.Write(buffer);
  }

  private static void _Short(Stream output, int value) {
    Span<byte> buffer = stackalloc byte[2];
    BinaryPrimitives.WriteInt16LittleEndian(buffer, (short)value);
    output.Write(buffer);
  }

  /// <summary>One record's bytes, in dictionary field order; pointer offsets are kept relative and made absolute once the record's place is known.</summary>
  private sealed class Fields {
    private readonly List<byte> _bytes = [];
    private readonly List<int> _fixups = [];

    public int Length => this._bytes.Count;

    public Fields Int(long value) {
      Span<byte> buffer = stackalloc byte[4];
      BinaryPrimitives.WriteUInt32LittleEndian(buffer, unchecked((uint)value));
      return this.Raw(buffer);
    }

    public Fields Short(int value) {
      Span<byte> buffer = stackalloc byte[2];
      BinaryPrimitives.WriteInt16LittleEndian(buffer, unchecked((short)value));
      return this.Raw(buffer);
    }

    public Fields Double(double value) {
      Span<byte> buffer = stackalloc byte[8];
      BinaryPrimitives.WriteDoubleLittleEndian(buffer, value);
      return this.Raw(buffer);
    }

    public Fields Raw(ReadOnlySpan<byte> bytes) {
      foreach (var b in bytes)
        this._bytes.Add(b);
      return this;
    }

    /// <summary>A pointer field: count, offset of the data that follows (zero when there is none), then the data.</summary>
    public Fields Pointer(int count, Action<Fields>? content) {
      this.Int(count);
      if (count == 0 || content == null)
        return this.Int(0);

      this._fixups.Add(this._bytes.Count);
      this.Int(this._bytes.Count + 4);
      content(this);
      return this;
    }

    public Fields String(string text) {
      var bytes = Encoding.Latin1.GetBytes(text);
      return this.Pointer(bytes.Length + 1, f => f.Raw(bytes).Raw([0]));
    }

    public Fields Doubles(double[] values) => this.Pointer(values.Length, f => {
      foreach (var value in values)
        f.Double(value);
    });

    public byte[] Build(long position) {
      var result = this._bytes.ToArray();
      foreach (var at in this._fixups) {
        var relative = BinaryPrimitives.ReadUInt32LittleEndian(result.AsSpan(at));
        BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(at), checked((uint)(relative + position)));
      }

      return result;
    }
  }
}
