using System;
using System.Buffers.Binary;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Runtime.InteropServices;
using FileFormat.Codecs.Lerc;
using FileFormat.Codecs.Qb3;
using FileFormat.Codecs.Zstd;
using FileFormat.Jpeg;
using FileFormat.Png;
using FileFormat.Tiff;

namespace FileFormat.MetaRaster;

/// <summary>Packs and unpacks the tiles of a raster.</summary>
/// <remarks>Unpacked tiles are little-endian samples, band by band within a pixel, row after row.</remarks>
internal static class MetaRasterTile {

  /// <summary>How much larger than its samples a packed tile may unpack.</summary>
  private const int _SLACK = 1440;

  private static ReadOnlySpan<byte> _BrunsliKey => [0x0a, 0x04, 0x42, 0xd2];

  // ------------------------------------------------------------------------------------------
  // Unpacking
  // ------------------------------------------------------------------------------------------

  /// <summary>Unpacks a tile.</summary>
  /// <param name="header">What the raster's header says.</param>
  /// <param name="data">The tile as stored.</param>
  /// <param name="band">The first band the tile holds.</param>
  /// <exception cref="InvalidDataException">The tile is damaged or does not fit the header.</exception>
  public static byte[] Decode(MetaRasterHeader header, byte[] data, int band) {
    if (header.IsZstd)
      data = _Unfilter(header, _TryUnpack(header, data, static (stream, limit) => _ReadZstd(stream, limit)));
    else if (header.IsDeflated)
      data = _TryUnpack(header, data, header.IsOn("RAWZ") ? static (stream, limit) => _ReadAll(new DeflateStream(stream, CompressionMode.Decompress), limit) : _Inflate);

    try {
      return _Unpack(header, data, band);
    } catch (Exception failure) when (failure is IndexOutOfRangeException or ArgumentException or NullReferenceException or OverflowException) {
      // What the codecs of pictures trip over, such as a JPEG that lacks one of its tables.
      throw new InvalidDataException($"A {header.Compression} tile of the raster is damaged.", failure);
    }
  }

  private static byte[] _Unpack(MetaRasterHeader header, byte[] data, int band)
    => header.Compression switch {
      MetaRasterCompression.Png or MetaRasterCompression.Ppng => _FromPng(header, data),
      MetaRasterCompression.Jpeg => _FromJpeg(header, data, header.PageBands),
      MetaRasterCompression.Jpng => _FromJpng(header, data),
      MetaRasterCompression.Tif => _FromTiff(header, data),
      MetaRasterCompression.Lerc => _FromLerc(header, data, band),
      MetaRasterCompression.Qb3 => Qb3Decoder.Decode(data, header.PageWidth, header.PageHeight, header.PageBands, header.SampleSize),
      _ => _FromSamples(header, data),
    };

  /// <summary>Unpacks what the whole tile is wrapped in. A tile that is not wrapped stays as it is.</summary>
  private static byte[] _TryUnpack(MetaRasterHeader header, byte[] data, Func<Stream, int, byte[]> unpack) {
    try {
      return unpack(new MemoryStream(data, false), header.PageBytes + _SLACK);
    } catch (InvalidDataException) {
      return data;
    }
  }

  private static byte[] _Inflate(Stream stream, int limit) {
    var first = stream.ReadByte();
    stream.Position = 0;
    return _ReadAll(first == 0x1f ? new GZipStream(stream, CompressionMode.Decompress) : new ZLibStream(stream, CompressionMode.Decompress), limit);
  }

  private static byte[] _ReadAll(Stream stream, int limit) {
    using (stream) {
      using var result = new MemoryStream();
      var buffer = new byte[1 << 14];
      while (stream.Read(buffer) is > 0 and var count) {
        result.Write(buffer, 0, count);
        if (result.Length > limit)
          throw new InvalidDataException("A tile of the raster unpacks to more than it can hold.");
      }

      return result.ToArray();
    }
  }

  private static byte[] _ReadZstd(Stream stream, int limit) {
    Span<byte> key = stackalloc byte[4];
    if (stream.ReadAtLeast(key, 4, false) < 4 || BinaryPrimitives.ReadUInt32LittleEndian(key) != ZstdCodec.FrameMagic)
      throw new InvalidDataException("The tile is not packed.");

    stream.Position = 0;
    var source = new ZstdDecompressor(stream, limit);
    using var result = new MemoryStream();
    var buffer = new byte[1 << 14];
    while (source.Read(buffer, 0, buffer.Length) is > 0 and var count) {
      result.Write(buffer, 0, count);
      if (result.Length > limit)
        throw new InvalidDataException("A tile of the raster unpacks to more than it can hold.");
    }

    return result.ToArray();
  }

  /// <summary>Puts bytes back that were sorted by their place in a pixel and stored as differences.</summary>
  private static byte[] _Unfilter(MetaRasterHeader header, byte[] data) {
    if (header.Compression is not (MetaRasterCompression.None or MetaRasterCompression.Zstd) || data.Length != header.PageBytes)
      return data;

    var planes = header.PageBands * header.SampleSize;
    var count = data.Length / planes;
    var result = new byte[data.Length];
    byte value = 0;
    for (int plane = 0, at = 0; plane < planes; ++plane)
      for (var i = 0; i < count; ++i)
        result[i * planes + plane] = value += data[at++];

    return result;
  }

  private static byte[] _FromSamples(MetaRasterHeader header, byte[] data) {
    if (data.Length != header.PageBytes)
      throw new InvalidDataException($"A tile of the raster has {data.Length} bytes of samples instead of {header.PageBytes}.");

    if (header.IsBigEndian)
      MetaRasterSamples.Swap(data, header.SampleSize);

    return data;
  }

  private static void _CheckSize(MetaRasterHeader header, string kind, int width, int height) {
    if (width != header.PageWidth || height != header.PageHeight)
      throw new InvalidDataException($"A {kind} tile of the raster is {width}x{height} instead of {header.PageWidth}x{header.PageHeight}.");
  }

  private static byte[] _FromPng(MetaRasterHeader header, byte[] data) {
    if (data.Length < 33 || !data.AsSpan().StartsWith((ReadOnlySpan<byte>)[0x89, (byte)'P', (byte)'N', (byte)'G']))
      throw new InvalidDataException("A tile of the raster is no PNG.");

    _CheckSize(header, "PNG", BinaryPrimitives.ReadInt32BigEndian(data.AsSpan(16)), BinaryPrimitives.ReadInt32BigEndian(data.AsSpan(20)));
    var (bits, bands) = (data[24], data[25] switch { 2 => 3, 4 => 2, 6 => 4, _ => 1 });
    if (bands != header.PageBands || (bits + 7) / 8 != header.SampleSize || MetaRasterSamples.IsFraction(header.SampleType))
      throw new InvalidDataException($"A PNG tile of the raster has {bands} band(s) of {bits} bits instead of {header.PageBands} of type {header.SampleType}.");

    var rows = PngReader.FromBytes(data).PixelData ?? throw new InvalidDataException("A PNG tile of the raster has no pixels.");
    var result = new byte[header.PageBytes];
    var stride = result.Length / header.PageHeight;
    for (var y = 0; y < rows.Length; ++y) {
      var target = result.AsSpan(y * stride, stride);
      if (bits >= 8)
        rows[y].AsSpan(0, stride).CopyTo(target);
      else
        for (var x = 0; x < stride; ++x)
          target[x] = (byte)(rows[y][x * bits >> 3] >> (8 - bits - (x * bits & 7)) & (1 << bits) - 1);
    }

    MetaRasterSamples.Swap(result, header.SampleSize);
    return result;
  }

  private static byte[] _FromJpng(MetaRasterHeader header, byte[] data) {
    if (header.PageBands is not (2 or 4) || header.SampleType != MetaRasterSampleType.Byte)
      throw new InvalidDataException("Rasters of JPEG and PNG tiles have two or four bands of bytes.");

    if (data is not [0xff, 0xd8, ..])
      return _FromPng(header, data);

    var bands = header.PageBands;
    var colors = _FromJpeg(header, data, bands - 1);
    var result = new byte[header.PageBytes];
    for (int from = 0, to = 0; to < result.Length; from += bands - 1, to += bands) {
      colors.AsSpan(from, bands - 1).CopyTo(result.AsSpan(to));
      result[to + bands - 1] = 255;
    }

    return result;
  }

  private static byte[] _FromJpeg(MetaRasterHeader header, byte[] data, int bands) {
    if (data.AsSpan().StartsWith(_BrunsliKey))
      throw new NotSupportedException("The raster's JPEG tiles are packed with Brunsli, which is not supported.");
    if (data is not [0xff, 0xd8, ..])
      throw new InvalidDataException("A tile of the raster is no JPEG.");

    var image = JpegMarkerParser.ParseAllMarkers(data);
    var frame = image.Frame;
    _CheckSize(header, "JPEG", frame.Width, frame.Height);
    var isDeep = frame.Precision > 8;
    if (header.SampleType != (isDeep ? MetaRasterSampleType.UInt16 : MetaRasterSampleType.Byte))
      throw new InvalidDataException($"A JPEG tile of the raster has samples of {frame.Precision} bits, and the header states {header.SampleType}.");

    var isColor = _IsLumaAndChroma(image);
    var mask = image.MarkerSegments.FirstOrDefault(static s => s.Marker == JpegMarker.APP0 + 3 && s.Data.AsSpan().StartsWith(MetaRasterZeroMask.Key))?.Data;
    var content = mask == null ? default : mask.AsSpan(MetaRasterZeroMask.Key.Length);
    if (!isDeep) {
      var samples = bands == 3 && isColor && !frame.IsLossless
        ? JpegManagedDecoder.Decode(data).RgbPixelData!
        : Array.ConvertAll(_Interleave(JpegWidePlanes.Decode(data).Planes, bands, isColor, 255), static s => (byte)s);
      if (mask != null)
        MetaRasterZeroMask.Apply<byte>(samples, content, header.PageWidth, header.PageHeight, bands);

      return samples;
    }

    var deep = _Interleave(JpegWidePlanes.Decode(data).Planes, bands, isColor, (1 << frame.Precision) - 1);
    if (mask != null)
      MetaRasterZeroMask.Apply<ushort>(deep, content, header.PageWidth, header.PageHeight, bands);

    var result = MemoryMarshal.AsBytes(deep.AsSpan()).ToArray();
    if (!BitConverter.IsLittleEndian)
      MetaRasterSamples.Swap(result, 2);

    return result;
  }

  /// <summary>Whether three components are luma and chroma, told the way the library everybody uses tells it.</summary>
  private static bool _IsLumaAndChroma(JpegImage image) {
    if (image.Frame.Components.Length != 3)
      return false;

    if (image.MarkerSegments.Exists(static s => s.Marker == JpegMarker.APP0 && s.Data.AsSpan().StartsWith("JFIF"u8)))
      return true;

    if (image.MarkerSegments.FirstOrDefault(static s => s.Marker == JpegMarker.APP14 && s.Data.Length >= 12 && s.Data.AsSpan().StartsWith("Adobe"u8)) is { } adobe)
      return adobe.Data[11] != 0;

    return image.Frame.Components.Select(static c => (char)c.Id).ToArray() is not ['R', 'G', 'B'];
  }

  /// <summary>Puts planes together, turning grey into colour or colour into grey where the raster has the other.</summary>
  private static ushort[] _Interleave(ushort[][] planes, int bands, bool isColor, int white) {
    if (planes.Length != bands && !(planes.Length == 1 && bands == 3) && !(planes.Length == 3 && bands == 1))
      throw new InvalidDataException($"A JPEG tile of the raster has {planes.Length} band(s) instead of {bands}.");

    var count = planes[0].Length;
    var result = new ushort[count * bands];
    ushort Limit(double value) => (ushort)Math.Clamp(Math.Round(value), 0, white);

    if (planes.Length == 3 && (bands == 1 || isColor)) {
      var middle = (white + 1) / 2;
      for (var i = 0; i < count; ++i) {
        var (first, second, third) = (planes[0][i], planes[1][i], planes[2][i]);
        if (bands == 1)
          result[i] = isColor ? first : Limit(first * 0.299 + second * 0.587 + third * 0.114);
        else {
          result[i * 3] = Limit(first + 1.402 * (third - middle));
          result[i * 3 + 1] = Limit(first - 0.344136286 * (second - middle) - 0.714136286 * (third - middle));
          result[i * 3 + 2] = Limit(first + 1.772 * (second - middle));
        }
      }

      return result;
    }

    for (var band = 0; band < bands; ++band) {
      var plane = planes[planes.Length == 1 ? 0 : band];
      for (int i = 0, at = band; i < count; ++i, at += bands)
        result[at] = plane[i];
    }

    return result;
  }

  private static byte[] _FromTiff(MetaRasterHeader header, byte[] data) {
    var tiff = TiffReader.FromBytes(data);
    _CheckSize(header, "TIFF", tiff.Width, tiff.Height);
    var format = header.SampleType switch {
      MetaRasterSampleType.Float32 or MetaRasterSampleType.Float64 => 3,
      MetaRasterSampleType.Int8 or MetaRasterSampleType.Int16 or MetaRasterSampleType.Int32 or MetaRasterSampleType.Int64 => 2,
      _ => 1,
    };
    if (tiff.SamplesPerPixel != header.PageBands || tiff.BitsPerSample != header.SampleSize * 8 || tiff.SampleFormat != format || tiff.PixelData.Length != header.PageBytes)
      throw new InvalidDataException($"A TIFF tile of the raster has {tiff.SamplesPerPixel} band(s) of {tiff.BitsPerSample} bits instead of {header.PageBands} of type {header.SampleType}.");

    var result = tiff.PixelData[..];
    if (tiff.IsBigEndian)
      MetaRasterSamples.Swap(result, header.SampleSize);

    return result;
  }

  private static byte[] _FromLerc(MetaRasterHeader header, byte[] data, int firstBand) {
    var (width, height, bands, size) = (header.PageWidth, header.PageHeight, header.PageBands, header.SampleSize);
    var result = new byte[header.PageBytes];
    if (data.AsSpan().StartsWith(Lerc1Decoder.Key)) {
      var rest = data.AsSpan();
      for (var band = 0; band < bands; ++band) {
        var image = Lerc1Decoder.Decode(rest, width, height);
        rest = rest[image.Size..];
        var gap = header.NoDataOf(firstBand + band) ?? 0;
        for (int i = 0, at = band * size; i < image.Values.Length; ++i, at += bands * size)
          MetaRasterSamples.Store(result.AsSpan(at), header.SampleType, image.IsValid[i] ? image.Values[i] : gap);
      }

      return result;
    }

    var decoded = Lerc2Decoder.Decode(data, header.PageBytes, 1);
    _CheckSize(header, "LERC", decoded.Width, decoded.Height);
    var type = (Lerc2DataType)decoded.DataType switch {
      Lerc2DataType.Char => MetaRasterSampleType.Int8,
      Lerc2DataType.Byte => MetaRasterSampleType.Byte,
      Lerc2DataType.Short => MetaRasterSampleType.Int16,
      Lerc2DataType.UShort => MetaRasterSampleType.UInt16,
      Lerc2DataType.Int => MetaRasterSampleType.Int32,
      Lerc2DataType.UInt => MetaRasterSampleType.UInt32,
      Lerc2DataType.Float => MetaRasterSampleType.Float32,
      _ => MetaRasterSampleType.Float64,
    };

    // GDAL stores signed bytes as unsigned ones.
    if (type is MetaRasterSampleType.Byte or MetaRasterSampleType.Int8 && header.SampleType is MetaRasterSampleType.Byte or MetaRasterSampleType.Int8)
      type = header.SampleType;
    if (decoded.Depth != bands || type != header.SampleType)
      throw new InvalidDataException($"A LERC tile of the raster has {decoded.Depth} band(s) of type {type} instead of {bands} of type {header.SampleType}.");

    decoded.Values.CopyTo(result, 0);
    if (decoded.Mask is { } mask && header.NoData.Count > 0)
      for (var i = 0; i < mask.Length; ++i)
        if (mask[i] == 0)
          for (var band = 0; band < bands; ++band)
            MetaRasterSamples.Store(result.AsSpan((i * bands + band) * size), header.SampleType, header.NoDataOf(firstBand + band)!.Value);

    return result;
  }

  // ------------------------------------------------------------------------------------------
  // Packing
  // ------------------------------------------------------------------------------------------

  /// <summary>Whether tiles of a kind can hold the samples of a raster.</summary>
  public static bool CanEncode(MetaRasterHeader header) => header.Compression switch {
    MetaRasterCompression.Png => header.PageBands <= 4 && header.SampleType is MetaRasterSampleType.Byte or MetaRasterSampleType.UInt16 or MetaRasterSampleType.Int16,
    MetaRasterCompression.Ppng => header is { PageBands: 1, SampleType: MetaRasterSampleType.Byte, Palette: not null },
    MetaRasterCompression.Jpeg => header is { PageBands: 1 or 3, SampleType: MetaRasterSampleType.Byte },
    MetaRasterCompression.Jpng => header is { PageBands: 2 or 4, SampleType: MetaRasterSampleType.Byte },
    MetaRasterCompression.Lerc => header.SampleType is not (MetaRasterSampleType.Int8 or MetaRasterSampleType.Int64 or MetaRasterSampleType.UInt64),
    MetaRasterCompression.Qb3 => false,
    _ => true,
  };

  /// <summary>Packs a tile.</summary>
  /// <param name="header">What the raster's header says.</param>
  /// <param name="samples">The samples of a full page.</param>
  public static byte[] Encode(MetaRasterHeader header, byte[] samples) => header.Compression switch {
    MetaRasterCompression.Png or MetaRasterCompression.Ppng => _ToPng(header, samples),
    MetaRasterCompression.Jpeg => _ToJpeg(header, samples, header.PageBands),
    MetaRasterCompression.Jpng => _ToJpng(header, samples),
    MetaRasterCompression.Deflate => _Deflate(_ToSamples(header, samples)),
    MetaRasterCompression.Tif => _ToTiff(header, samples),
    MetaRasterCompression.Lerc => _ToLerc(header, samples),
    MetaRasterCompression.Zstd => ZstdCodec.Compress(_Filter(header, samples)),
    MetaRasterCompression.None => _ToSamples(header, samples),
    _ => throw new NotSupportedException($"Tiles of {header.Compression} are only read."),
  };

  private static byte[] _ToSamples(MetaRasterHeader header, byte[] samples) {
    if (!header.IsBigEndian)
      return samples;

    var result = samples[..];
    MetaRasterSamples.Swap(result, header.SampleSize);
    return result;
  }

  private static byte[] _Deflate(byte[] data) {
    using var result = new MemoryStream();
    using (var stream = new ZLibStream(result, CompressionLevel.SmallestSize, true))
      stream.Write(data);

    return result.ToArray();
  }

  private static byte[] _Filter(MetaRasterHeader header, byte[] samples) {
    var planes = header.PageBands * header.SampleSize;
    var count = samples.Length / planes;
    var result = new byte[samples.Length];
    byte previous = 0;
    for (int plane = 0, at = 0; plane < planes; ++plane)
      for (var i = 0; i < count; ++i) {
        var value = samples[i * planes + plane];
        result[at++] = (byte)(value - previous);
        previous = value;
      }

    return result;
  }

  private static byte[] _ToPng(MetaRasterHeader header, byte[] samples) {
    var data = samples[..];
    MetaRasterSamples.Swap(data, header.SampleSize);
    var stride = data.Length / header.PageHeight;
    var palette = header.Compression == MetaRasterCompression.Ppng ? header.Palette : null;
    return PngWriter.ToBytes(new() {
      Width = header.PageWidth,
      Height = header.PageHeight,
      BitDepth = header.SampleSize * 8,
      ColorType = palette != null ? PngColorType.Palette : header.PageBands switch {
        1 => PngColorType.Grayscale,
        2 => PngColorType.GrayscaleAlpha,
        3 => PngColorType.RGB,
        _ => PngColorType.RGBA,
      },
      PixelData = [.. Enumerable.Range(0, header.PageHeight).Select(y => data.AsSpan(y * stride, stride).ToArray())],
      Palette = palette?.Where(static (_, i) => i % 4 != 3).ToArray(),
      PaletteCount = (palette?.Length ?? 0) / 4,
      Transparency = palette != null && palette.Where(static (v, i) => i % 4 == 3 && v != 255).Any() ? [.. palette.Where(static (_, i) => i % 4 == 3)] : null,
    });
  }

  private static byte[] _ToJpeg(MetaRasterHeader header, byte[] samples, int bands) {
    var (width, height) = (header.PageWidth, header.PageHeight);
    var jpeg = JpegWriter.LossyEncode(samples, width, height, Math.Max(1, header.Quality), JpegMode.Baseline, JpegSubsampling.Chroma420, true, bands == 1);
    var mask = MetaRasterZeroMask.Make(samples, width, height, bands);
    var at = 2;

    // The JFIF segment has to stay the first.
    if (jpeg is [_, _, 0xff, JpegMarker.APP0, var high, var low, ..])
      at += 2 + (high << 8 | low);

    return [.. jpeg[..at], 0xff, JpegMarker.APP0 + 3, (byte)(mask.Length + 2 >> 8), (byte)(mask.Length + 2), .. mask, .. jpeg[at..]];
  }

  private static byte[] _ToJpng(MetaRasterHeader header, byte[] samples) {
    var bands = header.PageBands;
    var colors = new byte[samples.Length / bands * (bands - 1)];
    for (int from = 0, to = 0; from < samples.Length; from += bands, to += bands - 1) {
      if (samples[from + bands - 1] != 255)
        return _ToPng(header, samples);

      samples.AsSpan(from, bands - 1).CopyTo(colors.AsSpan(to));
    }

    return _ToJpeg(header, colors, bands - 1);
  }

  private static byte[] _ToTiff(MetaRasterHeader header, byte[] samples) => TiffWriter.ToBytes(new() {
    Width = header.PageWidth,
    Height = header.PageHeight,
    SamplesPerPixel = header.PageBands,
    BitsPerSample = header.SampleSize * 8,
    PixelData = samples,
    SampleFormat = header.SampleType switch {
      MetaRasterSampleType.Float32 or MetaRasterSampleType.Float64 => 3,
      MetaRasterSampleType.Int8 or MetaRasterSampleType.Int16 or MetaRasterSampleType.Int32 or MetaRasterSampleType.Int64 => 2,
      _ => 1,
    },
  }, TiffCompression.Deflate, stripRowCount: header.PageHeight);

  private static byte[] _ToLerc(MetaRasterHeader header, byte[] samples) => Lerc2Encoder.Encode(samples, header.PageWidth, header.PageHeight, header.PageBands, (int)(header.SampleType switch {
    MetaRasterSampleType.Byte => Lerc2DataType.Byte,
    MetaRasterSampleType.UInt16 => Lerc2DataType.UShort,
    MetaRasterSampleType.Int16 => Lerc2DataType.Short,
    MetaRasterSampleType.UInt32 => Lerc2DataType.UInt,
    MetaRasterSampleType.Int32 => Lerc2DataType.Int,
    MetaRasterSampleType.Float32 => Lerc2DataType.Float,
    _ => Lerc2DataType.Double,
  }), null);
}
