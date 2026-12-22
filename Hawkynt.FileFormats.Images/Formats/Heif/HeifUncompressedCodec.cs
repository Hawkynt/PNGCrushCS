using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text;
using FileFormat.Core;

namespace FileFormat.Heif;

/// <summary>
/// Uncompressed HEIF image items: ISO/IEC 23001-17 <c>unci</c> with its <c>uncC</c>, <c>cmpd</c>,
/// <c>cmpC</c> and <c>icef</c> properties.
/// </summary>
/// <remarks>
/// Converted from libheif (LGPL-3.0, <c>libheif/codecs/uncompressed/</c>): the box syntax of
/// <c>unc_boxes.cc</c>, the profile table behind <c>fill_uncC_and_cmpd_from_profile</c> and the
/// sample walk of the component, pixel, mixed, row and tile-component decoders, including where a
/// row, a pixel and a tile start counting their alignment padding. The decoders here cover the same
/// ground libheif's do without blocks: unsigned components of one to sixteen bits, any of those
/// five interleave modes, 4:4:4, 4:2:2 and 4:2:0 sampling, per-component, pixel, row and tile
/// alignment, tiling inside the item, and Amd 2 generic compression with deflate, zlib and brotli at
/// item, tile, row or pixel granularity.
/// <para/>
/// What is refused by name: blocks (<c>block_size</c> and its flags), multi-Y interleave and 4:1:1
/// sampling (the <c>2vuy</c>-like profiles), signed, float and complex components, components deeper
/// than sixteen bits, little-endian components wider than a byte, and palette, filter-array,
/// depth-only and CMYK component sets — none of which has a lossless way into an RGB raster.
/// </remarks>
internal static class HeifUncompressedCodec {

  internal const string ItemType = "unci";
  internal const string UncC = "uncC";
  internal const string Cmpd = "cmpd";
  internal const string CmpC = "cmpC";
  internal const string Icef = "icef";

  // ISO/IEC 23001-17 Table 1 component types.
  private const int _MONOCHROME = 0;
  private const int _Y = 1;
  private const int _CB = 2;
  private const int _CR = 3;
  private const int _RED = 4;
  private const int _GREEN = 5;
  private const int _BLUE = 6;
  private const int _ALPHA = 7;
  private const int _PADDED = 12;

  // Table 3 sampling and Table 4 interleave.
  private const int _SAMPLING_444 = 0;
  private const int _SAMPLING_422 = 1;
  private const int _SAMPLING_420 = 2;
  private const int _INTERLEAVE_COMPONENT = 0;
  private const int _INTERLEAVE_PIXEL = 1;
  private const int _INTERLEAVE_MIXED = 2;
  private const int _INTERLEAVE_ROW = 3;
  private const int _INTERLEAVE_TILE_COMPONENT = 4;

  /// <summary>Decodes an <c>unci</c> item's payload to Rgb24.</summary>
  internal static RawImage Decode(
    byte[] payload,
    int width,
    int height,
    byte[]? uncC,
    byte[]? cmpd,
    byte[]? cmpC,
    byte[]? icef,
    RawImageColorInfo? colour
  ) {
    if (uncC == null)
      throw new InvalidDataException("HEIF: the unci item has no uncC property.");
    if (width <= 0 || height <= 0)
      throw new InvalidDataException("HEIF: the unci item has no ispe property giving its size.");

    var layout = ParseLayout(uncC, cmpd);
    _Validate(layout, width, height);

    var tilesWide = (int)layout.TileColumns;
    var tilesHigh = (int)layout.TileRows;
    var tileWidth = width / tilesWide;
    var tileHeight = height / tilesHigh;
    var sizes = _TileDataSizes(layout, tileWidth, tileHeight);
    var tileCount = (long)tilesWide * tilesHigh;
    var tileBytes = 0L;
    foreach (var size in sizes)
      tileBytes = checked(tileBytes + size);
    var totalBytes = checked(tileBytes * tileCount);
    if (totalBytes > int.MaxValue)
      throw new InvalidDataException($"HEIF: the unci item needs {totalBytes} bytes of samples, more than one array holds.");

    var data = cmpC == null
      ? payload
      : _Decompress(payload, cmpC, icef, (int)totalBytes);

    if (data.Length < totalBytes)
      throw new InvalidDataException($"HEIF: the unci item holds {data.Length} bytes but its layout needs {totalBytes}.");

    // Every sample takes at least one bit, so the planes cannot outgrow the payload that was
    // just checked to be there.
    var planes = new ushort[layout.Components.Length][];
    var planeWidths = new int[layout.Components.Length];
    var planeHeights = new int[layout.Components.Length];
    for (var c = 0; c < layout.Components.Length; ++c) {
      var (sx, sy) = _Subsampling(layout, c);
      planeWidths[c] = width >> sx;
      planeHeights[c] = height >> sy;
      planes[c] = new ushort[checked(planeWidths[c] * planeHeights[c])];
    }

    var decoder = new TileDecoder(layout, planes, planeWidths, tileWidth, tileHeight);
    for (var ty = 0; ty < tilesHigh; ++ty)
      for (var tx = 0; tx < tilesWide; ++tx) {
        var index = ty * tilesWide + tx;
        if (layout.Interleave == _INTERLEAVE_TILE_COMPONENT) {
          var componentBase = 0L;
          for (var c = 0; c < layout.Components.Length; ++c) {
            var start = componentBase + sizes[c] * index;
            decoder.DecodeComponentTile(data, (int)start, (int)sizes[c], c, tx, ty);
            componentBase += sizes[c] * tileCount;
          }
        } else
          decoder.DecodeTile(data, (int)(tileBytes * index), (int)tileBytes, tx, ty);
      }

    return _ToRgb24(layout, planes, planeWidths, width, height, colour);
  }

  /// <summary>Reads <c>uncC</c> (and <c>cmpd</c>, or the profile's implied one) into one layout.</summary>
  internal static Layout ParseLayout(byte[] uncC, byte[]? cmpd) {
    if (uncC.Length < 8)
      throw new InvalidDataException("HEIF: the uncC property is truncated.");

    var version = uncC[0];
    var profile = Encoding.ASCII.GetString(uncC, 4, 4);
    var at = 8;

    if (version == 1)
      return _ProfileLayout(profile, cmpd);
    if (version != 0)
      throw new NotSupportedException($"HEIF: uncC version {version} is not defined by ISO/IEC 23001-17.");

    var count = _U32(uncC, ref at);
    if (count == 0 || count > (uint)(uncC.Length - at) / 5)
      throw new InvalidDataException($"HEIF: uncC declares {count} components, which its payload cannot hold.");

    var components = new Component[count];
    for (var i = 0; i < count; ++i) {
      var index = _U16(uncC, ref at);
      var depth = uncC[at++] + 1;
      var format = uncC[at++];
      var align = uncC[at++];
      components[i] = new(index, depth, format, align);
    }

    if (uncC.Length - at < 24)
      throw new InvalidDataException("HEIF: the uncC property is truncated after its component list.");

    var sampling = uncC[at++];
    var interleave = uncC[at++];
    var blockSize = uncC[at++];
    var flags = uncC[at++];
    var pixelSize = _U32(uncC, ref at);
    var rowAlign = _U32(uncC, ref at);
    var tileAlign = _U32(uncC, ref at);
    var tileColumnsMinusOne = _U32(uncC, ref at);
    var tileRowsMinusOne = _U32(uncC, ref at);
    if (tileColumnsMinusOne == uint.MaxValue || tileRowsMinusOne == uint.MaxValue)
      throw new InvalidDataException("HEIF: uncC declares 2^32 tiles in one direction.");

    var types = cmpd == null
      ? throw new InvalidDataException("HEIF: a version-0 uncC needs a cmpd property to say what its components are.")
      : _ParseComponentTypes(cmpd);

    return new(
      profile, components, types, sampling, interleave, blockSize, flags,
      pixelSize, rowAlign, tileAlign, tileColumnsMinusOne + 1, tileRowsMinusOne + 1);
  }

  private static int[] _ParseComponentTypes(byte[] cmpd) {
    var at = 0;
    var count = _U32(cmpd, ref at);
    if (count > (uint)(cmpd.Length - at) / 2)
      throw new InvalidDataException($"HEIF: cmpd declares {count} components, which its payload cannot hold.");

    var types = new int[count];
    for (var i = 0; i < count; ++i) {
      types[i] = _U16(cmpd, ref at);
      if (types[i] < 0x8000)
        continue;

      // A user-defined type names itself by a null-terminated URI.
      while (at < cmpd.Length && cmpd[at] != 0)
        ++at;
      if (at >= cmpd.Length)
        throw new InvalidDataException("HEIF: a cmpd component-type URI runs off the end of the box.");
      ++at;
    }

    return types;
  }

  /// <summary>ISO/IEC 23001-17 Table 5, as libheif spells it out; the multi-Y and block profiles are refused.</summary>
  private static Layout _ProfileLayout(string profile, byte[]? cmpd) {
    (int[] Types, int Sampling, int Interleave) definition = profile switch {
      "rgb3" => ([_RED, _GREEN, _BLUE], _SAMPLING_444, _INTERLEAVE_PIXEL),
      "rgba" => ([_RED, _GREEN, _BLUE, _ALPHA], _SAMPLING_444, _INTERLEAVE_PIXEL),
      "abgr" => ([_ALPHA, _BLUE, _GREEN, _RED], _SAMPLING_444, _INTERLEAVE_PIXEL),
      "v308" => ([_CR, _Y, _CB], _SAMPLING_444, _INTERLEAVE_PIXEL),
      "v408" => ([_CB, _Y, _CR, _ALPHA], _SAMPLING_444, _INTERLEAVE_PIXEL),
      "i420" => ([_Y, _CB, _CR], _SAMPLING_420, _INTERLEAVE_COMPONENT),
      "nv12" => ([_Y, _CB, _CR], _SAMPLING_420, _INTERLEAVE_MIXED),
      "nv21" => ([_Y, _CR, _CB], _SAMPLING_420, _INTERLEAVE_MIXED),
      "yu22" => ([_Y, _CB, _CR], _SAMPLING_422, _INTERLEAVE_COMPONENT),
      "yv22" => ([_Y, _CR, _CB], _SAMPLING_422, _INTERLEAVE_COMPONENT),
      "yv20" => ([_Y, _CR, _CB], _SAMPLING_420, _INTERLEAVE_COMPONENT),
      "2vuy" or "yuv2" or "yvyu" or "vyuy" or "yuv1" or "y210" or "v210" or "v410" => throw new NotSupportedException(
        $"HEIF: uncC profile '{profile}' uses multi-Y or block packing, which this reader does not implement."),
      _ => throw new InvalidDataException($"HEIF: '{profile}' is not an ISO/IEC 23001-17 uncC profile."),
    };

    var components = new Component[definition.Types.Length];
    for (var i = 0; i < components.Length; ++i)
      components[i] = new(i, 8, 0, 0);

    var types = cmpd != null ? _ParseComponentTypes(cmpd) : definition.Types;
    return new(profile, components, types, definition.Sampling, definition.Interleave, 0, 0, 0, 0, 0, 1, 1);
  }

  private static void _Validate(Layout layout, int width, int height) {
    foreach (var component in layout.Components) {
      if (component.Index >= layout.Types.Length)
        throw new InvalidDataException(
          $"HEIF: uncC names component {component.Index}, but cmpd lists only {layout.Types.Length}.");
      if (component.Format != 0)
        throw new NotSupportedException(
          $"HEIF: unci component format {component.Format} ({_FormatName(component.Format)}) is not implemented; "
          + "only unsigned integer components are.");
      if (component.Depth > 16)
        throw new NotSupportedException($"HEIF: unci components of {component.Depth} bits are not implemented.");
      if (component.Align > 2)
        throw new NotSupportedException($"HEIF: an unci component aligned to {component.Align} bytes is not implemented.");
      if (component.Align != 0 && component.Align * 8 < component.Depth)
        throw new InvalidDataException(
          $"HEIF: a {component.Depth}-bit unci component cannot be aligned to {component.Align} byte(s).");
    }

    if (layout.BlockSize != 0 || (layout.Flags & 0x70) != 0)
      throw new NotSupportedException("HEIF: unci block packing (block_size and its flags) is not implemented.");
    if ((layout.Flags & 0x80) != 0)
      foreach (var component in layout.Components)
        if (component.Depth > 8)
          throw new NotSupportedException("HEIF: little-endian unci components wider than a byte are not implemented.");

    if (layout.Sampling is not (_SAMPLING_444 or _SAMPLING_422 or _SAMPLING_420))
      throw new NotSupportedException($"HEIF: unci sampling type {layout.Sampling} (4:1:1) is not implemented.");
    if (layout.Interleave > _INTERLEAVE_TILE_COMPONENT)
      throw new NotSupportedException($"HEIF: unci interleave type {layout.Interleave} (multi-Y) is not implemented.");
    if (layout.Interleave != _INTERLEAVE_PIXEL && layout.PixelSize != 0)
      throw new InvalidDataException("HEIF: uncC pixel_size must be zero for every interleave but pixel interleave.");
    if (layout.Sampling != _SAMPLING_444 && layout.Interleave is _INTERLEAVE_PIXEL or _INTERLEAVE_ROW)
      throw new InvalidDataException("HEIF: subsampled unci chroma cannot be pixel- or row-interleaved.");
    if (layout.Interleave == _INTERLEAVE_MIXED && layout.Sampling == _SAMPLING_444)
      throw new InvalidDataException("HEIF: mixed unci interleave needs subsampled chroma.");

    if (layout.TileColumns > (uint)width || layout.TileRows > (uint)height
        || width % layout.TileColumns != 0 || height % layout.TileRows != 0)
      throw new InvalidDataException(
        $"HEIF: a {width}x{height} unci image cannot be split into {layout.TileColumns}x{layout.TileRows} equal tiles.");

    var tileWidth = width / (int)layout.TileColumns;
    var tileHeight = height / (int)layout.TileRows;
    if (layout.Sampling != _SAMPLING_444 && tileWidth % 2 != 0)
      throw new InvalidDataException("HEIF: subsampled unci chroma needs tiles of even width.");
    if (layout.Sampling == _SAMPLING_420 && tileHeight % 2 != 0)
      throw new InvalidDataException("HEIF: 4:2:0 unci chroma needs tiles of even height.");
  }

  private static string _FormatName(int format) => format switch {
    1 => "IEEE float",
    2 => "complex",
    3 => "signed integer",
    _ => "undefined",
  };

  private static bool _IsChroma(Layout layout, int component) => layout.Types[layout.Components[component].Index] is _CB or _CR;

  private static (int X, int Y) _Subsampling(Layout layout, int component) {
    if (!_IsChroma(layout, component))
      return (0, 0);
    return layout.Sampling switch {
      _SAMPLING_422 => (1, 0),
      _SAMPLING_420 => (1, 1),
      _ => (0, 0),
    };
  }

  private static long _ComponentBits(Component component)
    => component.Align == 0 ? component.Depth : 8L * component.Align;

  private static long _AlignUp(long value, uint alignment) {
    if (alignment == 0)
      return value;
    var residual = value % alignment;
    return residual == 0 ? value : value + alignment - residual;
  }

  /// <summary>The bytes one tile takes, per component for tile-component interleave and in one piece otherwise.</summary>
  private static long[] _TileDataSizes(Layout layout, int tileWidth, int tileHeight) {
    var components = layout.Components;
    switch (layout.Interleave) {
      case _INTERLEAVE_TILE_COMPONENT: {
        var sizes = new long[components.Length];
        for (var c = 0; c < components.Length; ++c) {
          var (sx, sy) = _Subsampling(layout, c);
          var rowBytes = _AlignUp((_ComponentBits(components[c]) * (tileWidth >> sx) + 7) / 8, layout.RowAlign);
          sizes[c] = _AlignUp(rowBytes * (tileHeight >> sy), layout.TileAlign);
        }
        return sizes;
      }

      case _INTERLEAVE_COMPONENT: {
        var total = 0L;
        for (var c = 0; c < components.Length; ++c) {
          var (sx, sy) = _Subsampling(layout, c);
          var rowBytes = _AlignUp((_ComponentBits(components[c]) * (tileWidth >> sx) + 7) / 8, layout.RowAlign);
          total += rowBytes * (tileHeight >> sy);
        }
        return [_AlignUp(total, layout.TileAlign)];
      }

      case _INTERLEAVE_PIXEL: {
        var bitsPerPixel = 0L;
        var byteAligned = false;
        foreach (var component in components) {
          byteAligned |= component.Align != 0;
          bitsPerPixel += _ComponentBits(component);
        }
        if (layout.PixelSize != 0)
          bitsPerPixel = _AlignUp((bitsPerPixel + 7) / 8, layout.PixelSize) * 8;

        var pad = byteAligned ? (8 - bitsPerPixel % 8) % 8 : 0;
        var rowBits = bitsPerPixel * tileWidth + pad * (tileWidth - 1);
        var rowBytes = _AlignUp((rowBits + 7) / 8, layout.RowAlign);
        return [_AlignUp(rowBytes * tileHeight, layout.TileAlign)];
      }

      case _INTERLEAVE_MIXED: {
        var total = 0L;
        var chromaCounted = false;
        var chroma = new List<int>(2);
        for (var c = 0; c < components.Length; ++c)
          if (_IsChroma(layout, c))
            chroma.Add(c);
        if (chroma.Count != 2)
          throw new InvalidDataException("HEIF: mixed unci interleave needs exactly one Cb and one Cr component.");

        for (var c = 0; c < components.Length; ++c) {
          var (sx, sy) = _Subsampling(layout, c);
          long rowBits;
          if (_IsChroma(layout, c)) {
            if (chromaCounted)
              continue;
            chromaCounted = true;

            long EndOfPair(long position) {
              foreach (var index in chroma) {
                var component = components[index];
                if (component.Align != 0)
                  position = ((position + 7) & ~7L) + component.Align * 8L;
                else
                  position += component.Depth;
              }
              return position;
            }

            var first = EndOfPair(0);
            var second = EndOfPair(first);
            rowBits = first + (second - first) * ((tileWidth >> sx) - 1);
          } else
            rowBits = _ComponentBits(components[c]) * (tileWidth >> sx);

          total += _AlignUp((rowBits + 7) / 8, layout.RowAlign) * (tileHeight >> sy);
        }
        return [_AlignUp(total, layout.TileAlign)];
      }

      case _INTERLEAVE_ROW: {
        var rowBits = 0L;
        foreach (var component in components) {
          if (component.Align != 0)
            rowBits = (rowBits + 7) & ~7L;
          var bits = _ComponentBits(component) * tileWidth;
          if (layout.RowAlign != 0)
            bits = _AlignUp((bits + 7) / 8, layout.RowAlign) * 8;
          rowBits = (rowBits + bits + 7) & ~7L;
        }
        var rowBytes = _AlignUp((rowBits + 7) / 8, layout.RowAlign);
        return [_AlignUp(rowBytes * tileHeight, layout.TileAlign)];
      }

      default:
        throw new NotSupportedException($"HEIF: unci interleave type {layout.Interleave} is not implemented.");
    }
  }

  private static byte[] _Decompress(byte[] payload, byte[] cmpC, byte[]? icef, int expected) {
    if (cmpC.Length < 9)
      throw new InvalidDataException("HEIF: the cmpC property is truncated.");
    if (cmpC[0] != 0)
      throw new NotSupportedException($"HEIF: cmpC version {cmpC[0]} is not defined.");

    var method = Encoding.ASCII.GetString(cmpC, 4, 4);
    if (method is not ("defl" or "zlib" or "brot"))
      throw new NotSupportedException($"HEIF: unci generic compression '{method}' is not implemented.");

    var output = new MemoryStream();
    if (icef == null) {
      _Inflate(method, payload, 0, payload.Length, output, expected);
    } else {
      foreach (var (offset, size) in _ParseUnits(icef)) {
        if (offset > (ulong)payload.Length || size > (ulong)payload.Length - offset)
          throw new InvalidDataException("HEIF: an icef compressed unit lies outside the item.");
        _Inflate(method, payload, (int)offset, (int)size, output, expected);
      }
    }

    if (output.Length != expected)
      throw new InvalidDataException(
        $"HEIF: the compressed unci item inflates to {output.Length} bytes, but its layout needs {expected}.");

    return output.ToArray();
  }

  private static void _Inflate(string method, byte[] data, int offset, int length, MemoryStream output, int limit) {
    using var source = new MemoryStream(data, offset, length, false);
    using Stream inflater = method switch {
      "defl" => new DeflateStream(source, CompressionMode.Decompress),
      "zlib" => new ZLibStream(source, CompressionMode.Decompress),
      _ => new BrotliStream(source, CompressionMode.Decompress),
    };

    // Inflate in steps and stop the moment the output passes what the image can hold, so a small
    // unit cannot expand into an allocation the item never needed.
    var buffer = new byte[65536];
    try {
      int read;
      while ((read = inflater.Read(buffer, 0, buffer.Length)) > 0) {
        if (output.Length + read > limit)
          throw new InvalidDataException("HEIF: a compressed unci unit inflates to more data than the image holds.");
        output.Write(buffer, 0, read);
      }
    } catch (InvalidDataException) {
      throw;
    } catch (Exception e) when (e is IOException or InvalidOperationException) {
      throw new InvalidDataException($"HEIF: a '{method}' unci unit is corrupt: {e.Message}", e);
    }
  }

  private static IEnumerable<(ulong Offset, ulong Size)> _ParseUnits(byte[] icef) {
    if (icef.Length < 9)
      throw new InvalidDataException("HEIF: the icef property is truncated.");
    if (icef[0] != 0)
      throw new NotSupportedException($"HEIF: icef version {icef[0]} is not defined.");

    var codes = icef[4];
    var offsetCode = (codes >> 5) & 7;
    var sizeCode = (codes >> 2) & 7;
    if (offsetCode > 4 || sizeCode > 4)
      throw new InvalidDataException("HEIF: icef uses an undefined unit offset or size code.");

    ReadOnlySpan<int> offsetBytes = [0, 2, 3, 4, 8];
    ReadOnlySpan<int> sizeBytes = [1, 2, 3, 4, 8];
    var offsetWidth = offsetBytes[offsetCode];
    var sizeWidth = sizeBytes[sizeCode];

    var at = 5;
    var count = _U32(icef, ref at);
    if (count > (ulong)(icef.Length - at) / (ulong)(offsetWidth + sizeWidth))
      throw new InvalidDataException($"HEIF: icef declares {count} compressed units, which its payload cannot hold.");

    var units = new (ulong, ulong)[count];
    var implied = 0UL;
    for (var i = 0; i < count; ++i) {
      var offset = offsetWidth == 0 ? implied : _UIntN(icef, ref at, offsetWidth);
      var size = _UIntN(icef, ref at, sizeWidth);
      if (offsetWidth == 0)
        implied = size > ulong.MaxValue - implied ? throw new InvalidDataException("HEIF: icef unit offsets overflow.") : implied + size;
      units[i] = (offset, size);
    }

    return units;
  }

  private static RawImage _ToRgb24(
    Layout layout,
    ushort[][] planes,
    int[] planeWidths,
    int width,
    int height,
    RawImageColorInfo? colour
  ) {
    int Find(int type) {
      for (var c = 0; c < layout.Components.Length; ++c)
        if (layout.Types[layout.Components[c].Index] == type)
          return c;
      return -1;
    }

    var red = Find(_RED);
    var green = Find(_GREEN);
    var blue = Find(_BLUE);
    var luma = Find(_Y);
    var cb = Find(_CB);
    var cr = Find(_CR);
    var mono = Find(_MONOCHROME);

    var pixels = new byte[checked(width * height * 3)];
    if (red >= 0 && green >= 0 && blue >= 0) {
      var r = _To8(planes[red], layout.Components[red].Depth);
      var g = _To8(planes[green], layout.Components[green].Depth);
      var b = _To8(planes[blue], layout.Components[blue].Depth);
      for (var i = 0; i < width * height; ++i) {
        pixels[i * 3] = r[i];
        pixels[i * 3 + 1] = g[i];
        pixels[i * 3 + 2] = b[i];
      }
    } else if (luma >= 0 && cb >= 0 && cr >= 0) {
      var y = _To8(planes[luma], layout.Components[luma].Depth);
      var u = _To8(planes[cb], layout.Components[cb].Depth);
      var v = _To8(planes[cr], layout.Components[cr].Depth);
      var info = colour ?? RawImageColorInfo.FromCodePoints(2, 2, 6, true);
      var yuv = layout.Sampling switch {
        _SAMPLING_420 => RawImageFactory.FromYuv420P8(width, height, y, width, u, v, planeWidths[cb], colorInfo: info),
        _SAMPLING_422 => RawImageFactory.FromYuv422P8(width, height, y, width, u, v, planeWidths[cb], colorInfo: info),
        _ => RawImageFactory.FromYuv444P8(width, height, y, width, u, v, width, colorInfo: info),
      };
      return FastRawImageConverter.Convert(yuv, PixelFormat.Rgb24);
    } else if (mono >= 0 || luma >= 0) {
      var index = mono >= 0 ? mono : luma;
      var grey = _To8(planes[index], layout.Components[index].Depth);
      for (var i = 0; i < width * height; ++i)
        pixels[i * 3] = pixels[i * 3 + 1] = pixels[i * 3 + 2] = grey[i];
    } else {
      var described = new List<string>();
      foreach (var component in layout.Components)
        described.Add(layout.Types[component.Index] is var type && type == _PADDED ? "padded" : $"type {type}");
      throw new NotSupportedException(
        $"HEIF: unci components ({string.Join(", ", described)}) form no RGB, YCbCr or monochrome image.");
    }

    return new() { Width = width, Height = height, Format = PixelFormat.Rgb24, PixelData = pixels };
  }

  /// <summary>Brings samples of any depth to a byte: deeper ones keep their top bits, shallower ones stretch to full scale.</summary>
  private static byte[] _To8(ushort[] plane, int depth) {
    var result = new byte[plane.Length];
    var maximum = (1 << depth) - 1;
    for (var i = 0; i < plane.Length; ++i)
      result[i] = depth switch {
        8 => (byte)plane[i],
        > 8 => (byte)(plane[i] >> (depth - 8)),
        _ => (byte)((plane[i] * 255 + maximum / 2) / maximum),
      };
    return result;
  }

  /// <summary>Writes an image as an <c>unci</c> payload with the properties that describe it.</summary>
  /// <remarks>
  /// The layout is the plainest one the standard has and the one every reader starts with: a
  /// version-0 <c>uncC</c> naming 8-bit red, green and blue (and alpha, when the image has it),
  /// component interleave, one tile, no padding, no compression.
  /// </remarks>
  internal static (byte[] Payload, byte[] Cmpd, byte[] UncC) Encode(RawImage image) {
    var hasAlpha = image.Format == PixelFormat.Rgba32;
    var source = image.EnsureAnyFormat(PixelFormat.Rgb24, PixelFormat.Rgba32);
    var channels = hasAlpha ? 4 : 3;
    var pixels = source.Width * source.Height;
    var payload = new byte[checked(pixels * channels)];
    for (var c = 0; c < channels; ++c)
      for (var i = 0; i < pixels; ++i)
        payload[c * pixels + i] = source.PixelData[i * channels + c];

    int[] types = hasAlpha ? [_RED, _GREEN, _BLUE, _ALPHA] : [_RED, _GREEN, _BLUE];
    var cmpd = new byte[4 + 2 * types.Length];
    BinaryPrimitives.WriteUInt32BigEndian(cmpd, (uint)types.Length);
    for (var i = 0; i < types.Length; ++i)
      BinaryPrimitives.WriteUInt16BigEndian(cmpd.AsSpan(4 + 2 * i), (ushort)types[i]);

    var uncC = new byte[4 + 4 + 4 + 5 * channels + 4 + 20];
    var at = 4; // version 0, flags 0
    at += 4;    // profile: none
    BinaryPrimitives.WriteUInt32BigEndian(uncC.AsSpan(at), (uint)channels);
    at += 4;
    for (var c = 0; c < channels; ++c) {
      BinaryPrimitives.WriteUInt16BigEndian(uncC.AsSpan(at), (ushort)c);
      uncC[at + 2] = 7;  // bit depth minus one
      uncC[at + 3] = 0;  // unsigned integer
      uncC[at + 4] = 0;  // no alignment
      at += 5;
    }
    uncC[at++] = _SAMPLING_444;
    uncC[at++] = _INTERLEAVE_COMPONENT;
    uncC[at++] = 0; // block size
    uncC[at++] = 0; // flags
    // pixel size, row and tile alignment, tile columns and rows minus one: all zero.
    return (payload, cmpd, uncC);
  }

  private static uint _U32(byte[] data, ref int at) {
    if (at < 0 || at + 4 > data.Length)
      throw new InvalidDataException("HEIF: an unci property ends in a 32-bit field.");
    var value = BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(at));
    at += 4;
    return value;
  }

  private static int _U16(byte[] data, ref int at) {
    if (at < 0 || at + 2 > data.Length)
      throw new InvalidDataException("HEIF: an unci property ends in a 16-bit field.");
    var value = BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(at));
    at += 2;
    return value;
  }

  private static ulong _UIntN(byte[] data, ref int at, int bytes) {
    if (at < 0 || at + bytes > data.Length)
      throw new InvalidDataException("HEIF: an icef entry is truncated.");
    var value = 0UL;
    for (var i = 0; i < bytes; ++i)
      value = (value << 8) | data[at++];
    return value;
  }

  internal readonly record struct Component(int Index, int Depth, int Format, int Align);

  internal sealed record Layout(
    string Profile,
    Component[] Components,
    int[] Types,
    int Sampling,
    int Interleave,
    int BlockSize,
    int Flags,
    uint PixelSize,
    uint RowAlign,
    uint TileAlign,
    uint TileColumns,
    uint TileRows
  );

  /// <summary>Big-endian bit reader over one tile's bytes, with libheif's notion of a byte position.</summary>
  private ref struct BitCursor(ReadOnlySpan<byte> data) {
    private readonly ReadOnlySpan<byte> _data = data;
    private long _bit;

    /// <summary>The bytes started so far; a partly read byte counts as started.</summary>
    internal readonly long BytePosition => (this._bit + 7) >> 3;

    internal void SkipToByteBoundary() => this._bit = (this._bit + 7) & ~7L;

    internal void SkipBits(long bits) => this._bit += bits;

    internal void SkipBytes(long bytes) => this._bit += bytes * 8;

    internal int Read(int bits) {
      if (this._bit + bits > (long)this._data.Length * 8)
        throw new InvalidDataException("HEIF: an unci tile ends inside a sample.");

      var value = 0;
      for (var i = 0; i < bits; ++i) {
        var bit = this._bit++;
        value = (value << 1) | ((this._data[(int)(bit >> 3)] >> (7 - (int)(bit & 7))) & 1);
      }
      return value;
    }

    internal int ReadSample(Component component) {
      if (component.Align != 0) {
        this.SkipToByteBoundary();
        this.SkipBits(component.Align * 8 - component.Depth);
      }
      return this.Read(component.Depth);
    }

    internal void AlignFrom(long start, uint alignment) {
      if (alignment == 0)
        return;
      var residual = (this.BytePosition - start) % alignment;
      if (residual != 0)
        this.SkipBytes(alignment - residual);
    }
  }

  private sealed class TileDecoder(Layout layout, ushort[][] planes, int[] planeWidths, int tileWidth, int tileHeight) {

    internal void DecodeTile(byte[] data, int offset, int length, int tileX, int tileY) {
      var cursor = new BitCursor(data.AsSpan(offset, length));
      switch (layout.Interleave) {
        case _INTERLEAVE_COMPONENT:
          for (var c = 0; c < layout.Components.Length; ++c)
            this._ComponentRows(ref cursor, c, tileX, tileY);
          break;
        case _INTERLEAVE_PIXEL:
          this._Pixels(ref cursor, tileX, tileY);
          break;
        case _INTERLEAVE_MIXED:
          this._Mixed(ref cursor, tileX, tileY);
          break;
        case _INTERLEAVE_ROW:
          this._Rows(ref cursor, tileX, tileY);
          break;
      }
    }

    internal void DecodeComponentTile(byte[] data, int offset, int length, int component, int tileX, int tileY) {
      var cursor = new BitCursor(data.AsSpan(offset, length));
      this._ComponentRows(ref cursor, component, tileX, tileY);
    }

    private (int Width, int Height, int X0, int Y0) _Geometry(int component, int tileX, int tileY) {
      var (sx, sy) = _Subsampling(layout, component);
      var width = tileWidth >> sx;
      var height = tileHeight >> sy;
      return (width, height, tileX * width, tileY * height);
    }

    private void _ComponentRows(ref BitCursor cursor, int c, int tileX, int tileY) {
      var component = layout.Components[c];
      var (width, height, x0, y0) = this._Geometry(c, tileX, tileY);
      var plane = planes[c];
      var stride = planeWidths[c];
      for (var y = 0; y < height; ++y) {
        var rowStart = cursor.BytePosition;
        var target = (y0 + y) * stride + x0;
        for (var x = 0; x < width; ++x)
          plane[target + x] = (ushort)cursor.ReadSample(component);
        cursor.SkipToByteBoundary();
        cursor.AlignFrom(rowStart, layout.RowAlign);
      }
    }

    private void _Pixels(ref BitCursor cursor, int tileX, int tileY) {
      var components = layout.Components;
      var x0 = tileX * tileWidth;
      var y0 = tileY * tileHeight;
      for (var y = 0; y < tileHeight; ++y) {
        var rowStart = cursor.BytePosition;
        for (var x = 0; x < tileWidth; ++x) {
          var pixelStart = cursor.BytePosition;
          var target = (y0 + y) * planeWidths[0] + x0 + x;
          for (var c = 0; c < components.Length; ++c)
            planes[c][target] = (ushort)cursor.ReadSample(components[c]);

          if (layout.PixelSize != 0) {
            var used = cursor.BytePosition - pixelStart;
            if (used > layout.PixelSize)
              throw new InvalidDataException("HEIF: an unci pixel is larger than uncC's pixel_size.");
            cursor.SkipBytes(layout.PixelSize - used);
          }
        }
        cursor.SkipToByteBoundary();
        cursor.AlignFrom(rowStart, layout.RowAlign);
      }
    }

    private void _Mixed(ref BitCursor cursor, int tileX, int tileY) {
      var components = layout.Components;
      var chromaDone = false;
      var chroma = new List<int>(2);
      for (var c = 0; c < components.Length; ++c)
        if (_IsChroma(layout, c))
          chroma.Add(c);

      for (var c = 0; c < components.Length; ++c) {
        if (!_IsChroma(layout, c)) {
          this._ComponentRows(ref cursor, c, tileX, tileY);
          continue;
        }

        if (chromaDone)
          continue;
        chromaDone = true;

        var (width, height, x0, y0) = this._Geometry(c, tileX, tileY);
        for (var y = 0; y < height; ++y) {
          var rowStart = cursor.BytePosition;
          for (var x = 0; x < width; ++x)
            foreach (var index in chroma)
              planes[index][(y0 + y) * planeWidths[index] + x0 + x] = (ushort)cursor.ReadSample(components[index]);
          cursor.SkipToByteBoundary();
          cursor.AlignFrom(rowStart, layout.RowAlign);
        }
      }
    }

    private void _Rows(ref BitCursor cursor, int tileX, int tileY) {
      var components = layout.Components;
      var x0 = tileX * tileWidth;
      var y0 = tileY * tileHeight;
      for (var y = 0; y < tileHeight; ++y)
        for (var c = 0; c < components.Length; ++c) {
          var rowStart = cursor.BytePosition;
          var target = (y0 + y) * planeWidths[c] + x0;
          for (var x = 0; x < tileWidth; ++x)
            planes[c][target + x] = (ushort)cursor.ReadSample(components[c]);
          cursor.SkipToByteBoundary();
          cursor.AlignFrom(rowStart, layout.RowAlign);
        }
    }
  }
}
