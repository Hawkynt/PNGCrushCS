using System;
using System.Buffers.Binary;
using System.IO;
using System.IO.Compression;
using FileFormat.Codecs.Lerc;
using FileFormat.Codecs.Zstd;
using FileFormat.Core;
using FileFormat.Jbig;
using FileFormat.Jpeg2000;
using FileFormat.JpegXl;
using FileFormat.JpegXl.Codec;
using FileFormat.WebP;

namespace FileFormat.Tiff;

/// <summary>TIFF compressions whose strips are whole pictures in another format, decoded and encoded with that format's own codec.</summary>
/// <remarks>
/// What each stores, as libtiff (<c>tif_jbig.c</c>, <c>tif_webp.c</c>, <c>tif_jxl.c</c>, <c>tif_lerc.c</c>)
/// and, for JPEG 2000, OpenSlide and tifffile read it:
/// <list type="bullet">
/// <item>JBIG (34661): a complete single-plane JBIG bi-level image entity, its bits the strip's rows.</item>
/// <item>WebP (50001): a WebP file of the strip, RGB or RGBA; alpha the stream omits comes out opaque.</item>
/// <item>JPEG XL (50002, and 52546 as DNG 1.7 numbers it): a JPEG XL codestream of the strip, one per
/// plane when planes are separate.</item>
/// <item>JPEG 2000 (34712, and Aperio's 33003 for YCbCr and 33005 for RGB): a JPEG 2000 codestream.</item>
/// <item>LERC (34887): an Esri LERC2 blob, optionally deflated or Zstandard-compressed as the
/// LercParameters tag (50674) says.</item>
/// </list>
/// Samples come back in the machine's order with nothing left to undo.
/// </remarks>
internal static class TiffImageCodecs {

  internal const ushort CompressionJbig = 34661, CompressionWebP = 50001, CompressionJpegXl = 50002,
    CompressionJpegXlDng = 52546, CompressionJpeg2000 = 34712, CompressionAperioJpeg2000YCbCr = 33003,
    CompressionAperioJpeg2000Rgb = 33005, CompressionLerc = 34887;

  internal const ushort TagLercParameters = 50674;

  private const int _LercAddNone = 0, _LercAddDeflate = 1, _LercAddZstd = 2;

  public static bool Handles(ushort compression) => compression is CompressionJbig or CompressionWebP or CompressionJpegXl
    or CompressionJpegXlDng or CompressionJpeg2000 or CompressionAperioJpeg2000YCbCr or CompressionAperioJpeg2000Rgb
    or CompressionLerc;

  /// <summary>Decodes one strip or tile into rows of <paramref name="width"/> pixels of <paramref name="samples"/> samples.</summary>
  public static byte[] Decode(ushort compression, byte[] raw, int width, int rows, int samples, int bitsPerSample, TiffDirectory directory) {
    try {
      return _Decode(compression, raw, width, rows, samples, bitsPerSample, directory);
    } catch (Exception e) when (e is InvalidOperationException or ArgumentException or IndexOutOfRangeException or OverflowException or NotSupportedException or EndOfStreamException) {
      // The borrowed codecs were written for whole files and do not all report damage the same way.
      throw new InvalidDataException($"A TIFF strip or tile of compression {compression} is damaged: {e.Message}", e);
    }
  }

  private static byte[] _Decode(ushort compression, byte[] raw, int width, int rows, int samples, int bitsPerSample, TiffDirectory directory) {
    var output = new byte[((long)width * samples * bitsPerSample + 7) / 8 * rows];
    switch (compression) {
      case CompressionJbig:
        _DecodeJbig(raw, width, rows, samples, bitsPerSample, output);
        break;
      case CompressionWebP:
        _DecodeWebP(raw, width, rows, samples, bitsPerSample, output);
        break;
      case CompressionJpegXl:
      case CompressionJpegXlDng:
        _DecodeJpegXl(raw, width, rows, samples, bitsPerSample, output);
        break;
      case CompressionLerc:
        _DecodeLerc(raw, width, rows, samples, bitsPerSample, directory, output);
        break;
      default:
        _DecodeJpeg2000(raw, width, rows, samples, bitsPerSample, compression == CompressionAperioJpeg2000YCbCr, output);
        break;
    }

    return output;
  }

  private static void _DecodeJbig(byte[] raw, int width, int rows, int samples, int bitsPerSample, byte[] output) {
    if (samples != 1 || bitsPerSample != 1)
      throw new InvalidDataException($"JBIG codes one-bit pictures, not {samples} samples of {bitsPerSample} bits.");

    var image = JbigReader.FromSpan(raw);
    var rowBytes = (width + 7) / 8;
    var imageRowBytes = (image.Width + 7) / 8;
    var copy = Math.Min(rowBytes, imageRowBytes);
    for (var y = 0; y < Math.Min(rows, image.Height); ++y)
      image.PixelData.AsSpan(y * imageRowBytes, copy).CopyTo(output.AsSpan(y * rowBytes));
  }

  private static void _DecodeWebP(byte[] raw, int width, int rows, int samples, int bitsPerSample, byte[] output) {
    if (samples is not (3 or 4) || bitsPerSample != 8)
      throw new InvalidDataException($"WebP in TIFF codes eight-bit RGB or RGBA, not {samples} samples of {bitsPerSample} bits.");

    var image = RawImageConverter.Convert(WebPFile.ToRawImage(WebPReader.FromSpan(raw)), PixelFormat.Rgba32);
    _Copy(image.PixelData, image.Width, image.Height, 4, output, width, rows, samples);
  }

  private static void _DecodeJpegXl(byte[] raw, int width, int rows, int samples, int bitsPerSample, byte[] output) {
    JpegXlFile image;
    try {
      image = JpegXlReader.FromSpan(raw);
    } catch (NotSupportedException e) {
      throw new InvalidDataException($"A JPEG XL strip uses coding this does not read: {e.Message}", e);
    }

    var bits = image.BitsPerSample == 0 ? 8 : image.BitsPerSample;
    if (bits != bitsPerSample || image.ComponentCount != samples)
      throw new InvalidDataException($"A JPEG XL strip holds {image.ComponentCount} components of {bits} bits where the TIFF states {samples} of {bitsPerSample}.");

    var pixels = image.PixelData;
    if (bits == 16) {
      pixels = pixels[..];
      for (var i = 0; i + 1 < pixels.Length; i += 2)
        (pixels[i], pixels[i + 1]) = (pixels[i + 1], pixels[i]);
    }

    _Copy(pixels, image.Width, image.Height, samples * bits / 8, output, width, rows, samples * bits / 8);
  }

  private static void _DecodeJpeg2000(byte[] raw, int width, int rows, int samples, int bitsPerSample, bool ycbcr, byte[] output) {
    if (bitsPerSample != 8)
      throw new InvalidDataException($"JPEG 2000 in TIFF is read here at eight bits a sample, not {bitsPerSample}.");
    if (raw.Length < 2 || raw[0] != 0xFF || raw[1] != 0x4F)
      throw new InvalidDataException("A JPEG 2000 TIFF strip does not start with a JPEG 2000 codestream.");

    // The TIFF states the strip's or tile's size; a codestream claiming more than that is broken, and
    // decoding it at its own word allocated gigabytes for a tile of a few kilobytes.
    if (raw.Length >= 24 && raw[2] == 0xFF && raw[3] == 0x51) {
      var extentWidth = (long)BinaryPrimitives.ReadUInt32BigEndian(raw.AsSpan(8)) - BinaryPrimitives.ReadUInt32BigEndian(raw.AsSpan(16));
      var extentHeight = (long)BinaryPrimitives.ReadUInt32BigEndian(raw.AsSpan(12)) - BinaryPrimitives.ReadUInt32BigEndian(raw.AsSpan(20));
      if (extentWidth > width || extentHeight > rows)
        throw new InvalidDataException($"A JPEG 2000 strip or tile states {extentWidth} x {extentHeight} pixels where the TIFF holds {width} x {rows}.");
    }

    var image = Jpeg2000Reader.AllComponents(raw);
    if (image.ComponentCount != samples)
      throw new InvalidDataException($"A JPEG 2000 strip holds {image.ComponentCount} components where the TIFF states {samples}.");

    var pixels = image.PixelData;
    if (ycbcr && samples >= 3) {
      // Aperio's 33003 stores YCbCr without the codestream's own colour transform; full-range BT.601, as OpenSlide converts it.
      pixels = pixels[..];
      for (var i = 0; i + samples <= pixels.Length; i += samples) {
        double y = pixels[i], cb = pixels[i + 1] - 128.0, cr = pixels[i + 2] - 128.0;
        pixels[i] = _Clamp(y + 1.402 * cr);
        pixels[i + 1] = _Clamp(y - 0.344136 * cb - 0.714136 * cr);
        pixels[i + 2] = _Clamp(y + 1.772 * cb);
      }
    }

    _Copy(pixels, image.Width, image.Height, samples, output, width, rows, samples);
  }

  private static byte _Clamp(double value) => (byte)Math.Clamp(Math.Round(value), 0, 255);

  /// <summary>LERC as libtiff's LERCDecode reads it, alpha taken from the mask and masked floats made NaN.</summary>
  private static void _DecodeLerc(byte[] raw, int width, int rows, int samples, int bitsPerSample, TiffDirectory directory, byte[] output) {
    var parameters = directory.GetAll(TagLercParameters);
    var additional = parameters is { Length: >= 2 } ? (int)parameters[1] : _LercAddNone;
    var limit = (long)output.Length * 2 + (1 << 16);
    var blob = additional switch {
      _LercAddNone => raw,
      _LercAddDeflate => _Inflate(raw, limit),
      _LercAddZstd => _Unzstd(raw, limit),
      _ => throw new InvalidDataException($"LERC's additional compression {additional} is not one libtiff defines."),
    };

    var image = Lerc2Decoder.Decode(blob, limit);
    if (image.Width != width || image.Height != rows)
      throw new InvalidDataException($"A LERC blob of {image.Width} x {image.Height} sits in a {width} x {rows} strip or tile.");

    var sampleFormat = directory.Get(TiffImageDecoder.TagSampleFormat, 1);
    var bytes = bitsPerSample / 8;
    if (bytes == 0 || _LercTypeSize(image.DataType) != bytes)
      throw new InvalidDataException($"A LERC blob of data type {image.DataType} sits in a TIFF of {bitsPerSample}-bit samples.");

    var pixels = width * rows;
    var extra = directory.GetAll(TiffConstants.TagExtraSamples);
    var alphaFromMask = bitsPerSample == 8 && sampleFormat != 3 && extra is { Length: > 0 } && extra[^1] == TiffConstants.ExtraSampleUnassociatedAlpha
                        && image.Depth == samples - 1 && image.Bands == 1;

    if (alphaFromMask) {
      for (var p = 0; p < pixels; ++p) {
        image.Values.AsSpan(p * (samples - 1), samples - 1).CopyTo(output.AsSpan(p * samples));
        output[p * samples + samples - 1] = (byte)(image.Mask == null || image.Mask[p] != 0 ? 255 : 0);
      }

      return;
    }

    if (image.Depth * image.Bands != samples)
      throw new InvalidDataException($"A LERC blob holds {image.Depth * image.Bands} values a pixel where the TIFF states {samples}.");

    if (image.Bands == 1)
      image.Values.AsSpan(0, Math.Min(image.Values.Length, output.Length)).CopyTo(output);
    else
      // Several bands, each its own plane with its own mask: libtiff interleaves them.
      for (var b = 0; b < image.Bands; ++b)
      for (var p = 0; p < pixels; ++p)
        image.Values.AsSpan((b * pixels + p) * bytes, bytes)
          .CopyTo(output.AsSpan((p * samples + b) * bytes));

    if (sampleFormat != 3 || image.Mask == null)
      return;

    // An invalid pixel of a floating-point picture is NaN in every sample.
    var maskPlane = image.Mask.Length / pixels;
    for (var p = 0; p < pixels; ++p)
    for (var s = 0; s < samples; ++s) {
      var band = maskPlane > 1 ? s / image.Depth : 0;
      if (image.Mask[band * pixels + p] != 0)
        continue;

      var at = (p * samples + s) * bytes;
      // libtiff's quiet NaN, sign bit clear (.NET's float.NaN has it set).
      if (bytes == 4)
        BinaryPrimitives.WriteInt32LittleEndian(output.AsSpan(at), 0x7FC00000);
      else
        BinaryPrimitives.WriteInt64LittleEndian(output.AsSpan(at), 0x7FF8000000000000);
    }
  }

  private static int _LercTypeSize(int dataType) => dataType switch {
    0 or 1 => 1,
    2 or 3 => 2,
    4 or 5 or 6 => 4,
    7 => 8,
    _ => 0,
  };

  private static byte[] _Inflate(byte[] raw, long limit) {
    using var input = new MemoryStream(raw, writable: false);
    using var zlib = new ZLibStream(input, CompressionMode.Decompress);
    return _ReadCapped(zlib, limit, "deflated LERC blob");
  }

  private static byte[] _Unzstd(byte[] raw, long limit) {
    using var input = new MemoryStream(raw, writable: false);
    var zstd = new ZstdDecompressor(input, (int)Math.Min(limit, int.MaxValue));
    using var output = new MemoryStream();
    var buffer = new byte[65536];
    int read;
    while ((read = zstd.Read(buffer, 0, buffer.Length)) > 0)
      output.Write(buffer, 0, read);
    return output.ToArray();
  }

  private static byte[] _ReadCapped(Stream stream, long limit, string what) {
    using var output = new MemoryStream();
    var buffer = new byte[65536];
    int read;
    while ((read = stream.Read(buffer, 0, buffer.Length)) > 0) {
      output.Write(buffer, 0, read);
      if (output.Length > limit)
        throw new InvalidDataException($"A {what} unpacks to more than its strip can hold.");
    }

    return output.ToArray();
  }

  private static byte[] _ReverseBits(byte[] data) {
    for (var i = 0; i < data.Length; ++i) {
      var b = data[i];
      b = (byte)((b >> 4) | (b << 4));
      b = (byte)(((b & 0xCC) >> 2) | ((b & 0x33) << 2));
      data[i] = (byte)(((b & 0xAA) >> 1) | ((b & 0x55) << 1));
    }

    return data;
  }

  /// <summary>Copies a decoded picture into the strip, clipped to whichever is smaller.</summary>
  private static void _Copy(byte[] pixels, int imageWidth, int imageHeight, int imagePixelBytes, byte[] output, int width, int rows, int pixelBytes) {
    var columns = Math.Min(width, imageWidth);
    for (var y = 0; y < Math.Min(rows, imageHeight); ++y)
    for (var x = 0; x < columns; ++x)
      pixels.AsSpan((y * imageWidth + x) * imagePixelBytes, pixelBytes)
        .CopyTo(output.AsSpan((y * width + x) * pixelBytes));
  }

  /// <summary>Encodes one strip or tile as a lossless LERC2 blob with no further compression, every pixel valid.</summary>
  public static byte[] EncodeLerc(byte[] data, int width, int rows, int samples, int bitsPerSample, int sampleFormat) {
    var dataType = (bitsPerSample, sampleFormat) switch {
      (8, 2) => 0,
      (8, _) => 1,
      (16, 2) => 2,
      (16, 3) => throw new ArgumentException("LERC has no sixteen-bit float type."),
      (16, _) => 3,
      (32, 2) => 4,
      (32, 3) => 6,
      (32, _) => 5,
      (64, 3) => 7,
      _ => throw new ArgumentException($"LERC codes 8-, 16- and 32-bit integers and 32- and 64-bit floats, not {bitsPerSample}-bit samples of format {sampleFormat}."),
    };
    return Lerc2Encoder.Encode(data, width, rows, samples, dataType, null);
  }

  /// <summary>Encodes one strip or tile of little-endian samples.</summary>
  public static byte[] Encode(ushort compression, byte[] data, int width, int rows, int samples, int bitsPerSample) {
    switch (compression) {
      case CompressionJbig:
        if (samples != 1 || bitsPerSample != 1)
          throw new ArgumentException("JBIG codes one-bit pictures of one sample.");
        // libtiff stores the entity bit-reversed under FillOrder 1; see TiffImageDecoder.
        return _ReverseBits(JbigWriter.Assemble(data, width, rows));

      case CompressionWebP: {
        if (samples is not (3 or 4) || bitsPerSample != 8)
          throw new ArgumentException("WebP in TIFF codes eight-bit RGB or RGBA.");
        var image = new RawImage {
          Width = width, Height = rows, Format = samples == 4 ? PixelFormat.Rgba32 : PixelFormat.Rgb24, PixelData = data,
        };
        return WebPWriter.ToBytes(WebPFile.FromRawImage(image));
      }

      case CompressionJpegXl: {
        if (samples is < 1 or > 4 || bitsPerSample is not (8 or 16))
          throw new ArgumentException("JPEG XL in TIFF is written here for one to four samples of eight or sixteen bits.");
        var pixels = data;
        if (bitsPerSample == 16) {
          pixels = data[..];
          for (var i = 0; i + 1 < pixels.Length; i += 2)
            (pixels[i], pixels[i + 1]) = (pixels[i + 1], pixels[i]);
        }

        return JxlCodestreamEncoder.Encode(pixels, width, rows, samples, bitsPerSample);
      }

      case CompressionJpeg2000:
        if (samples is not (1 or 3) || bitsPerSample != 8)
          throw new ArgumentException("JPEG 2000 in TIFF is written here for eight-bit grey or RGB.");
        return Jpeg2000Writer.ToCodestreamBytes(new Jpeg2000File {
          Width = width, Height = rows, ComponentCount = samples, BitsPerComponent = 8, PixelData = data,
        });

      default:
        throw new ArgumentException($"Compression {compression} is not one this writes.");
    }
  }
}
