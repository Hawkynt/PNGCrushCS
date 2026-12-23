using System;
using System.Collections.Generic;
using System.IO;

namespace FileFormat.Tiff;

/// <summary>Reads TIFF files from bytes, streams, or file paths.</summary>
public static class TiffReader {

  public static TiffFile FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    if (!file.Exists)
      throw new FileNotFoundException("TIFF file not found.", file.FullName);

    return FromBytes(File.ReadAllBytes(file.FullName));
  }

  public static TiffFile FromStream(Stream stream) => FromBytes(StreamBytes.ReadAll(stream));

  public static TiffFile FromSpan(ReadOnlySpan<byte> data) {
    if (data.Length < 8)
      throw new InvalidDataException("Data too small for a valid TIFF file.");

    _RefuseImpossibleDirectories(data);

    var bytes = data.ToArray();
    var (bigEndian, bigTiff, offset) = TiffDirectory.ReadHeader(bytes);

    // The first directory is the picture; a file whose first directory will not decode is not one
    // this can read.
    var directory = TiffDirectory.Read(bytes, offset, bigEndian, bigTiff);
    var (width, height, samplesPerPixel, bitsPerSample, colorMap, pixelData, colorMode, sampleFormat) = _Decode(bytes, directory);

    // Further directories are pages. One that will not decode is skipped; one that cannot even be
    // read ends the chain, as does a directory met a second time.
    var pages = new List<TiffPage>();
    var seen = new HashSet<long> { offset };
    for (var next = directory.NextOffset; next > 0 && seen.Count < 65536 && seen.Add(next);) {
      TiffDirectory page;
      try {
        page = TiffDirectory.Read(bytes, next, bigEndian, bigTiff);
      } catch (InvalidDataException) {
        break;
      }

      next = page.NextOffset;
      try {
        var (pw, ph, pspp, pbps, pcm, ppd, pcm2, psf) = _Decode(bytes, page);
        pages.Add(new TiffPage {
          Width = pw,
          Height = ph,
          SamplesPerPixel = pspp,
          BitsPerSample = pbps,
          PixelData = ppd,
          ColorMap = pcm,
          ColorMode = pcm2,
          SampleFormat = psf,
        });
      } catch (Exception e) when (e is InvalidDataException or ArgumentException or IndexOutOfRangeException or OverflowException) {
        // Skip unreadable directories
      }
    }

    return new TiffFile {
      Width = width,
      Height = height,
      SamplesPerPixel = samplesPerPixel,
      BitsPerSample = bitsPerSample,
      PixelData = pixelData,
      ColorMap = colorMap,
      ColorMode = colorMode,
      SampleFormat = sampleFormat,
      Pages = pages,
      Metadata = TiffMetadataCodec.Read(data),
    };
  }

  /// <summary>Walks the directory chain before decoding anything and refuses sizes the file cannot hold.</summary>
  /// <remarks>
  /// A decoder sizes its strip tables from the image length while it reads a directory: a length
  /// near 2^31 once had two gigabytes allocated for a file of a few hundred bytes. The same floor as
  /// for the pixels applies, and a strip table cannot have more entries than the file has bytes.
  /// </remarks>
  private static void _RefuseImpossibleDirectories(ReadOnlySpan<byte> data) {
    bool little;
    if (data[0] == (byte)'I' && data[1] == (byte)'I')
      little = true;
    else if (data[0] == (byte)'M' && data[1] == (byte)'M')
      little = false;
    else
      return;

    var version = _U16(data, 2, little);
    var big = version == 43;
    if (!big && version != 42)
      return;
    if (big && data.Length < 16)
      return;

    var room = Math.Max((long)data.Length * 2048, 1L << 28);
    var at = big ? (long)_U64(data, 8, little) : _U32(data, 4, little);
    var seen = new HashSet<long>();
    while (at > 0 && seen.Count < 4096 && seen.Add(at)) {
      var countSize = big ? 8 : 2;
      if (at + countSize > data.Length)
        return;

      var entries = big ? (long)_U64(data, (int)at, little) : _U16(data, (int)at, little);
      var entrySize = big ? 20 : 12;
      var first = at + countSize;
      if (entries > (data.Length - first) / entrySize)
        return;

      long width = 0, height = 0, rowsPerStrip = 0;
      var tiled = false;
      for (var i = 0L; i < entries; ++i) {
        var e = (int)(first + i * entrySize);
        var tag = _U16(data, e, little);
        var type = _U16(data, e + 2, little);
        var value = e + (big ? 12 : 8);
        long v = type switch {
          3 => _U16(data, value, little),
          4 => _U32(data, value, little),
          16 when big => (long)Math.Min(_U64(data, value, little), long.MaxValue),
          _ => -1,
        };
        switch (tag) {
          case 256: width = v; break;
          case 257: height = v; break;
          case 278: rowsPerStrip = v; break;
          case 322 or 323: tiled = true; break;
        }
      }

      if (width > 0 && height > 0) {
        if (width > room || height > room || width * height > room)
          throw new InvalidDataException($"This TIFF states {width} x {height} pixels, more than its {data.Length} bytes can hold.");
        if (!tiled && rowsPerStrip > 0 && (height + rowsPerStrip - 1) / rowsPerStrip > data.Length)
          throw new InvalidDataException($"This TIFF states {(height + rowsPerStrip - 1) / rowsPerStrip} strips, more than its {data.Length} bytes can hold.");
      }

      var next = first + entries * entrySize;
      if (next + (big ? 8 : 4) > data.Length)
        return;

      at = big ? (long)Math.Min(_U64(data, (int)next, little), long.MaxValue) : _U32(data, (int)next, little);
    }
  }

  private static ushort _U16(ReadOnlySpan<byte> data, int at, bool little)
    => little ? System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(data[at..]) : System.Buffers.Binary.BinaryPrimitives.ReadUInt16BigEndian(data[at..]);

  private static uint _U32(ReadOnlySpan<byte> data, int at, bool little)
    => little ? System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(data[at..]) : System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(data[at..]);

  private static ulong _U64(ReadOnlySpan<byte> data, int at, bool little)
    => little ? System.Buffers.Binary.BinaryPrimitives.ReadUInt64LittleEndian(data[at..]) : System.Buffers.Binary.BinaryPrimitives.ReadUInt64BigEndian(data[at..]);

  public static TiffFile FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return FromSpan(data);
  }

  private static (int Width, int Height, int SamplesPerPixel, int BitsPerSample, byte[]? ColorMap, byte[] PixelData, TiffColorMode ColorMode, int SampleFormat) _Decode(byte[] data, TiffDirectory directory) {
    var picture = TiffImageDecoder.Decode(data, directory);
    var (width, height, samplesPerPixel, bitsPerSample, photometric, colorMap, pixelData, inkSet, sampleFormat) = picture;

    // A min-is-white picture stores nought for white, which is the opposite of everything
    // downstream. The tag was read and then ignored — the two photometric kinds fold into one colour
    // mode — so every fax, and every scan saved this way, came back as its own negative.
    if (photometric == TiffConstants.PhotometricMinIsWhite && samplesPerPixel == 1 && bitsPerSample is 1 or 8)
      for (var i = 0; i < pixelData.Length; ++i)
        pixelData[i] = (byte)~pixelData[i];

    // Separated samples are ink, cyan, magenta, yellow and black, which nothing downstream knows;
    // read as they stand they came out as RGB and alpha, so a cyan page showed red. They are turned
    // into light here the way libtiff's RGBA interface does it, keeping a fifth sample as alpha.
    if (photometric == TiffImageDecoder.PhotometricSeparated && bitsPerSample == 8 && samplesPerPixel is 4 or 5 && inkSet == 1) {
      pixelData = _InkToRgb(pixelData, samplesPerPixel);
      samplesPerPixel -= 1;
      photometric = TiffConstants.PhotometricRgb;
    }

    var colorMode = _DetectColorMode(photometric, samplesPerPixel, bitsPerSample);

    return (width, height, samplesPerPixel, bitsPerSample, colorMap, pixelData, colorMode, sampleFormat);
  }

  /// <summary>Cyan, magenta, yellow and black samples, with an optional fifth, as red, green and blue with that fifth kept.</summary>
  private static byte[] _InkToRgb(byte[] ink, int samplesPerPixel) {
    var pixels = ink.Length / samplesPerPixel;
    var outputSamples = samplesPerPixel - 1;
    var rgb = new byte[pixels * outputSamples];
    for (int i = 0, from = 0, to = 0; i < pixels; ++i, from += samplesPerPixel, to += outputSamples) {
      var white = 255 - ink[from + 3];
      rgb[to] = (byte)((255 - ink[from]) * white / 255);
      rgb[to + 1] = (byte)((255 - ink[from + 1]) * white / 255);
      rgb[to + 2] = (byte)((255 - ink[from + 2]) * white / 255);
      if (outputSamples == 4)
        rgb[to + 3] = ink[from + 4];
    }

    return rgb;
  }

  private static TiffColorMode _DetectColorMode(ushort photometric, int samplesPerPixel, int bitsPerSample) {
    if (photometric == TiffConstants.PhotometricPalette)
      return TiffColorMode.Palette;

    if (photometric is TiffConstants.PhotometricMinIsBlack or TiffConstants.PhotometricMinIsWhite) {
      if (bitsPerSample == 1)
        return TiffColorMode.BiLevel;
      return TiffColorMode.Grayscale;
    }

    if (photometric == TiffConstants.PhotometricRgb)
      return TiffColorMode.Rgb;

    return TiffColorMode.Original;
  }

  /// <summary>Turns a TIFF colormap's three 16-bit channels into 8-bit RGB triples the way libtiff does.</summary>
  /// <remarks>
  /// libtiff keeps the high byte of each entry rather than rounding, so an entry that is not a
  /// multiple of 257 lands on the lower of its two neighbours, and it takes a map whose entries all
  /// fit in a byte for one written by old software that stored 8-bit values, which it uses as they
  /// are. Narrowing differently gives a palette picture colours one step away from every other
  /// TIFF reader built on libtiff.
  /// </remarks>
  internal static byte[] NarrowColorMap(ushort[] red, ushort[] green, ushort[] blue, int paletteSize) {
    var count = Math.Min(paletteSize, Math.Min(red.Length, Math.Min(green.Length, blue.Length)));
    var shift = 0;
    for (var i = 0; i < count && shift == 0; ++i)
      if (red[i] > byte.MaxValue || green[i] > byte.MaxValue || blue[i] > byte.MaxValue)
        shift = 8;

    var colorMap = new byte[paletteSize * 3];
    for (var i = 0; i < count; ++i) {
      colorMap[i * 3] = (byte)(red[i] >> shift);
      colorMap[i * 3 + 1] = (byte)(green[i] >> shift);
      colorMap[i * 3 + 2] = (byte)(blue[i] >> shift);
    }

    return colorMap;
  }
}
