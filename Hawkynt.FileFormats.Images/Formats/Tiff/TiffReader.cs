using System;
using System.Collections.Generic;
using System.IO;
using BitMiracle.LibTiff.Classic;
using LibTiff = BitMiracle.LibTiff.Classic.Tiff;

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

    using var ms = new MemoryStream(data.ToArray());
    using var tiff = LibTiff.ClientOpen("input", "r", ms, new TiffStream());
    if (tiff == null)
      throw new InvalidDataException("Failed to open TIFF data.");

    // Read first IFD (directory 0)
    var (width, height, samplesPerPixel, bitsPerSample, colorMap, pixelData, colorMode) = _ReadCurrentDirectory(tiff);

    // Read additional directories as pages
    var pages = new List<TiffPage>();
    while (tiff.ReadDirectory()) {
      try {
        var (pw, ph, pspp, pbps, pcm, ppd, pcm2) = _ReadCurrentDirectory(tiff);
        pages.Add(new TiffPage {
          Width = pw,
          Height = ph,
          SamplesPerPixel = pspp,
          BitsPerSample = pbps,
          PixelData = ppd,
          ColorMap = pcm,
          ColorMode = pcm2,
        });
      } catch {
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
      Pages = pages,
      Metadata = TiffMetadataCodec.Read(data),
    };
  }

  public static TiffFile FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return FromSpan(data);
  }

  private static (int Width, int Height, int SamplesPerPixel, int BitsPerSample, byte[]? ColorMap, byte[] PixelData, TiffColorMode ColorMode) _ReadCurrentDirectory(LibTiff tiff) {
    var widthField = tiff.GetField(TiffTag.IMAGEWIDTH);
    var heightField = tiff.GetField(TiffTag.IMAGELENGTH);
    if (widthField == null || heightField == null)
      throw new InvalidDataException("TIFF missing required width/height tags.");

    var width = widthField[0].ToInt();
    var height = heightField[0].ToInt();

    var sppField = tiff.GetField(TiffTag.SAMPLESPERPIXEL);
    var samplesPerPixel = sppField?[0].ToInt() ?? 1;

    var bpsField = tiff.GetField(TiffTag.BITSPERSAMPLE);
    var bitsPerSample = bpsField?[0].ToInt() ?? 8;

    var photoField = tiff.GetField(TiffTag.PHOTOMETRIC);
    var photometric = photoField != null ? (Photometric)photoField[0].ToInt() : Photometric.RGB;

    byte[]? colorMap = null;
    if (photometric == Photometric.PALETTE) {
      var cmField = tiff.GetField(TiffTag.COLORMAP);
      if (cmField != null) {
        var redMap = cmField[0].ToUShortArray();
        var greenMap = cmField[1].ToUShortArray();
        var blueMap = cmField[2].ToUShortArray();
        var paletteSize = 1 << bitsPerSample;
        colorMap = new byte[paletteSize * 3];
        for (var i = 0; i < paletteSize && i < redMap.Length; ++i) {
          colorMap[i * 3] = (byte)(redMap[i] / 257);
          colorMap[i * 3 + 1] = (byte)(greenMap[i] / 257);
          colorMap[i * 3 + 2] = (byte)(blueMap[i] / 257);
        }
      }
    }

    byte[] pixelData;
    if (tiff.IsTiled())
      pixelData = _ReadTiledPixelData(tiff, width, height, samplesPerPixel, bitsPerSample);
    else
      pixelData = _ReadStrippedPixelData(tiff, width, height, samplesPerPixel, bitsPerSample);

    // A min-is-white picture stores nought for white, which is the opposite of everything
    // downstream. The tag was read and then ignored — the two photometric kinds fold into one colour
    // mode — so every fax, and every scan saved this way, came back as its own negative.
    if (photometric == Photometric.MINISWHITE && samplesPerPixel == 1 && bitsPerSample is 1 or 8)
      for (var i = 0; i < pixelData.Length; ++i)
        pixelData[i] = (byte)~pixelData[i];

    // Separated samples are ink, cyan, magenta, yellow and black, which nothing downstream knows;
    // read as they stand they came out as RGB and alpha, so a cyan page showed red. They are turned
    // into light here the way libtiff's RGBA interface does it, keeping a fifth sample as alpha.
    if (photometric == Photometric.SEPARATED && bitsPerSample == 8 && samplesPerPixel is 4 or 5
        && (tiff.GetField(TiffTag.INKSET)?[0].ToInt() ?? 1) == 1) {
      pixelData = _InkToRgb(pixelData, samplesPerPixel);
      samplesPerPixel -= 1;
      photometric = Photometric.RGB;
    }

    var colorMode = _DetectColorMode(photometric, samplesPerPixel, bitsPerSample);

    return (width, height, samplesPerPixel, bitsPerSample, colorMap, pixelData, colorMode);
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

  private static byte[] _ReadStrippedPixelData(LibTiff tiff, int width, int height, int samplesPerPixel, int bitsPerSample) {
    var bytesPerRow = (width * samplesPerPixel * bitsPerSample + 7) / 8;
    var pixelData = new byte[bytesPerRow * height];
    var scanline = new byte[tiff.ScanlineSize()];

    for (var row = 0; row < height; ++row) {
      // A row that will not decode leaves the buffer as it was, and the picture came back a blank
      // page reported as a success. A TIFF using a compression the library does not have — a
      // vendor's private one, say — is a file we cannot read, and saying so is the only honest
      // answer available.
      if (!tiff.ReadScanline(scanline, row))
        throw new InvalidDataException(
          $"This TIFF's rows will not decode at row {row}; its compression is {tiff.GetField(TiffTag.COMPRESSION)?[0].ToInt()}, which is not one this reads.");

      var copyLen = Math.Min(bytesPerRow, scanline.Length);
      scanline.AsSpan(0, copyLen).CopyTo(pixelData.AsSpan(row * bytesPerRow));
    }

    return pixelData;
  }

  private static byte[] _ReadTiledPixelData(LibTiff tiff, int width, int height, int samplesPerPixel, int bitsPerSample) {
    var bytesPerPixel = (samplesPerPixel * bitsPerSample + 7) / 8;
    var bytesPerRow = width * bytesPerPixel;
    var pixelData = new byte[bytesPerRow * height];

    var twField = tiff.GetField(TiffTag.TILEWIDTH);
    var thField = tiff.GetField(TiffTag.TILELENGTH);
    if (twField == null || thField == null)
      throw new InvalidDataException("Tiled TIFF missing tile dimension tags.");

    var tileWidth = twField[0].ToInt();
    var tileHeight = thField[0].ToInt();
    var tileBytesPerRow = tileWidth * bytesPerPixel;
    var tileSize = tiff.TileSize();
    var tileBuf = new byte[tileSize];

    var tileIndex = 0;
    for (var ty = 0; ty < height; ty += tileHeight)
    for (var tx = 0; tx < width; tx += tileWidth) {
      // As with the stripped path: a tile that will not decode leaves its bytes untouched, so the
      // page came back blank and successful rather than refused.
      if (tiff.ReadEncodedTile(tileIndex, tileBuf, 0, tileSize) < 0)
        throw new InvalidDataException(
          $"This TIFF's tiles will not decode at tile {tileIndex}; its compression is {tiff.GetField(TiffTag.COMPRESSION)?[0].ToInt()}, which is not one this reads.");

      var rowsInTile = Math.Min(tileHeight, height - ty);
      var colsInTile = Math.Min(tileWidth, width - tx);
      var bytesToCopy = colsInTile * bytesPerPixel;

      for (var r = 0; r < rowsInTile; ++r) {
        var srcOffset = r * tileBytesPerRow;
        var dstOffset = (ty + r) * bytesPerRow + tx * bytesPerPixel;
        if (srcOffset + bytesToCopy <= tileBuf.Length && dstOffset + bytesToCopy <= pixelData.Length)
          tileBuf.AsSpan(srcOffset, bytesToCopy).CopyTo(pixelData.AsSpan(dstOffset));
      }

      ++tileIndex;
    }

    return pixelData;
  }

  private static TiffColorMode _DetectColorMode(Photometric photometric, int samplesPerPixel, int bitsPerSample) {
    if (photometric == Photometric.PALETTE)
      return TiffColorMode.Palette;

    if (photometric == Photometric.MINISBLACK || photometric == Photometric.MINISWHITE) {
      if (bitsPerSample == 1)
        return TiffColorMode.BiLevel;
      return TiffColorMode.Grayscale;
    }

    if (photometric == Photometric.RGB)
      return TiffColorMode.Rgb;

    return TiffColorMode.Original;
  }
}
