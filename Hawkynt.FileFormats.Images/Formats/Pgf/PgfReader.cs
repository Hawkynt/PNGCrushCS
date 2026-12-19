using System;
using System.Buffers.Binary;
using System.IO;
using FileFormat.Core;
using FileFormat.Pgf.Codec;

namespace FileFormat.Pgf;

/// <summary>Reads PGF files of every version libpgf writes, lossless or lossy, with or without ROI tiling.</summary>
public static class PgfReader {

  /// <summary>Most levels libpgf transforms.</summary>
  private const int _MAX_LEVEL = 30;

  /// <summary>Most samples (channels times pixels) this reader decodes in memory.</summary>
  private const long _MAX_SAMPLES = 1L << 28;

  public static PgfFile FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    if (!file.Exists)
      throw new FileNotFoundException("PGF file not found.", file.FullName);

    return FromSpan(File.ReadAllBytes(file.FullName));
  }

  public static PgfFile FromStream(Stream stream) => FromSpan(StreamBytes.ReadAll(stream));

  public static PgfFile FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return FromSpan(data);
  }

  public static PgfFile FromSpan(ReadOnlySpan<byte> span) {
    var data = span.ToArray();
    if (data.Length < 8 || !span.StartsWith("PGF"u8))
      throw new InvalidDataException("Not a PGF file: the \"PGF\" signature is missing.");

    var version = data[3];
    var position = 4;
    uint headerSize;
    if ((version & PgfFile.Version6) != 0) {
      headerSize = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(position));
      position += 4;
    } else {
      headerSize = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(position));
      position += 2;
    }

    // Fields a short header leaves out keep libpgf's defaults: zero, and an unknown mode.
    Span<byte> header = stackalloc byte[PgfFile.HeaderSize];
    header.Clear();
    header[12] = 255;
    var headerLength = (int)Math.Min(headerSize, PgfFile.HeaderSize);
    if (position + headerLength > data.Length)
      throw new InvalidDataException("PGF header is truncated.");

    data.AsSpan(position, headerLength).CopyTo(header);
    position += headerLength;

    var width = BinaryPrimitives.ReadUInt32LittleEndian(header);
    var height = BinaryPrimitives.ReadUInt32LittleEndian(header[4..]);
    int levels = header[8], quality = header[9], bpp = header[10], channels = header[11], rawMode = header[12], usedBits = header[13];
    var codecVersion = BinaryPrimitives.ReadUInt16LittleEndian(header[14..]);

    byte[]? palette = null;
    byte[]? userData = null;
    if (version > 0) {
      if (headerSize > PgfFile.HeaderSize) {
        var rest = (long)headerSize - PgfFile.HeaderSize;
        if (position + rest > data.Length)
          throw new InvalidDataException("PGF post-header is truncated.");

        if (rawMode == (int)PgfImageMode.IndexedColor) {
          if (rest < PgfFile.ColorTableSize)
            throw new InvalidDataException("PGF indexed image lacks its colour table.");

          palette = new byte[768];
          for (var i = 0; i < 256; ++i) {
            palette[i * 3] = data[position + i * 4 + 2];
            palette[i * 3 + 1] = data[position + i * 4 + 1];
            palette[i * 3 + 2] = data[position + i * 4];
          }

          position += PgfFile.ColorTableSize;
          rest -= PgfFile.ColorTableSize;
        }

        if (rest > 0) {
          userData = data.AsSpan(position, (int)rest).ToArray();
          position += (int)rest;
        }
      }

      if (levels > _MAX_LEVEL)
        throw new InvalidDataException($"PGF names {levels} wavelet levels; at most {_MAX_LEVEL} exist.");

      // The level lengths only estimate the stream size; decoding does not need them.
      position += levels * 4;
      if (position > data.Length)
        throw new InvalidDataException("PGF level lengths are truncated.");
    }

    if (levels > _MAX_LEVEL)
      throw new InvalidDataException($"PGF names {levels} wavelet levels; at most {_MAX_LEVEL} exist.");

    var mode = _CompleteHeader(rawMode, ref bpp, ref channels, ref usedBits);
    if (width is 0 or >= uint.MaxValue || height is 0 or >= uint.MaxValue || width > int.MaxValue || height > int.MaxValue)
      throw new InvalidDataException($"PGF image size {width}x{height} is invalid.");

    if (quality > 31 || usedBits > 31)
      throw new InvalidDataException("PGF quality or channel depth is out of range.");

    var w = (int)width;
    var h = (int)height;
    if ((long)w * h * channels > _MAX_SAMPLES)
      throw new InvalidDataException($"PGF image {w}x{h} with {channels} channels is too large to decode.");

    var downsample = quality > 3 && mode is PgfImageMode.RgbColor or PgfImageMode.Rgba or PgfImageMode.Rgb48
      or PgfImageMode.CmykColor or PgfImageMode.Cmyk64 or PgfImageMode.LabColor or PgfImageMode.Lab48;
    var quant = downsample ? quality - 1 : quality;
    var chromaWidth = downsample ? (w + 1) >> 1 : w;
    var chromaHeight = downsample ? (h + 1) >> 1 : h;
    var payload = data.Length - position;
    var planes = new int[channels][];

    if (levels == 0) {
      // Very small pictures are stored untransformed, one native-width value a sample.
      var size = (version & PgfFile.Pgf32) != 0 ? 4 : 2;
      long needed = 0;
      for (var c = 0; c < channels; ++c)
        needed += (c == 0 ? (long)w * h : (long)chromaWidth * chromaHeight) * size;

      if (needed > payload)
        throw new InvalidDataException("PGF raw channel data is truncated.");

      for (var c = 0; c < channels; ++c) {
        var count = c == 0 ? w * h : chromaWidth * chromaHeight;
        var plane = planes[c] = new int[count];
        for (var i = 0; i < count; ++i, position += size)
          plane[i] = size == 4 ? BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(position)) : BinaryPrimitives.ReadInt16LittleEndian(data.AsSpan(position));
      }
    } else {
      var roi = (version & PgfFile.RegionOfInterest) != 0;
      var wavelets = new PgfWavelet[channels];
      long coefficients = 0;
      for (var c = 0; c < channels; ++c) {
        wavelets[c] = c == 0 ? new(w, h, levels) : new(chromaWidth, chromaHeight, levels);
        coefficients += wavelets[c].CodedCoefficients;
      }

      // Every macro block holds at most 16384 coefficients and takes at least its two- or four-byte header.
      var blockBytes = roi ? 4 : 2;
      if (coefficients > (long)(payload / blockBytes) * PgfMacroBlockDecoder.BufferSize)
        throw new InvalidDataException("PGF data is too short for the image it describes.");

      var decoder = new PgfMacroBlockDecoder(data, position, roi);
      try {
        for (var level = levels; level > 0; --level) {
          for (var c = 0; c < channels; ++c) {
            var wavelet = wavelets[c];
            if (roi)
              _ReadTiles(decoder, wavelet, level, levels, quant);
            else {
              if (level == levels)
                _Place(decoder, wavelet[level, PgfOrientation.LL], quant, 0, 0, -1, -1);

              if ((version & PgfFile.Version5) != 0) {
                _Place(decoder, wavelet[level, PgfOrientation.HL], quant, 0, 0, -1, -1);
                _Place(decoder, wavelet[level, PgfOrientation.LH], quant, 0, 0, -1, -1);
              } else
                _DecodeInterleaved(decoder, wavelet, level, quant);

              _Place(decoder, wavelet[level, PgfOrientation.HH], quant, 0, 0, -1, -1);
            }
          }

          for (var c = 0; c < channels; ++c)
            planes[c] = wavelets[c].Inverse(level);
        }
      } catch (IndexOutOfRangeException ex) {
        throw new InvalidDataException("PGF macro block data is corrupt.", ex);
      }
    }

    var pixels = PgfColor.Export(mode, w, h, channels, bpp, planes, chromaWidth, downsample, usedBits, version);
    return new() {
      Width = w,
      Height = h,
      Mode = mode,
      Levels = levels,
      Quality = quality,
      UsedBitsPerChannel = usedBits,
      VersionFlags = version,
      CodecVersion = codecVersion,
      Palette = palette,
      UserData = userData,
      PixelData = pixels,
    };
  }

  /// <summary>Fills in what a header leaves at zero and refuses combinations libpgf cannot render.</summary>
  private static PgfImageMode _CompleteHeader(int rawMode, ref int bpp, ref int channels, ref int usedBits) {
    if (rawMode == 255)
      rawMode = bpp switch {
        1 => (int)PgfImageMode.Bitmap,
        8 => (int)PgfImageMode.GrayScale,
        12 => (int)PgfImageMode.Rgb12,
        16 => (int)PgfImageMode.Rgb16,
        32 => (int)PgfImageMode.Rgba,
        48 => (int)PgfImageMode.Rgb48,
        _ => (int)PgfImageMode.RgbColor,
      };

    var mode = (PgfImageMode)rawMode;
    if (!Enum.IsDefined(mode))
      throw new InvalidDataException($"PGF image mode {rawMode} is not supported.");

    var expected = PgfFile.BitsPerPixelOf(mode);
    if (bpp == 0)
      bpp = expected;

    if (mode == PgfImageMode.RgbColor && bpp == 32)
      mode = PgfImageMode.Rgba;

    if (bpp != PgfFile.BitsPerPixelOf(mode))
      throw new InvalidDataException($"PGF mode {mode} cannot have {bpp} bits a pixel.");

    if (channels == 0)
      channels = PgfFile.ChannelsOf(mode);

    if (channels != PgfFile.ChannelsOf(mode))
      throw new InvalidDataException($"PGF mode {mode} cannot have {channels} channels.");

    var bpc = Math.Min(31, bpp / channels);
    if (usedBits == 0 || usedBits > bpc)
      usedBits = bpc;

    // Below sixteen bits a channel the used-bits field is ignored.
    if (bpp / channels <= 8)
      usedBits = bpp / channels;

    return mode;
  }

  /// <summary>Reads one macro-block-ordered rectangle of <paramref name="band"/>, or all of it when the tile is -1.</summary>
  private static void _Place(PgfMacroBlockDecoder decoder, PgfSubband band, int quant, int left, int top, int width, int height) {
    var data = band.Allocate();
    quant = Math.Max(0, quant - band.QuantOffset);
    if (width < 0) {
      width = band.Width;
      height = band.Height;
    }

    // Partitioning scheme: squares of eight by eight, row by row, the ragged edges last.
    const int block = 8;
    var pitch = band.Width;
    var start = left + top * pitch;
    var fullRows = height / block * block;
    var fullCols = width / block * block;
    for (var by = 0; by < fullRows; by += block) {
      for (var bx = 0; bx < fullCols; bx += block)
        for (var y = 0; y < block; ++y)
          for (var x = 0; x < block; ++x)
            decoder.Next(data, start + (by + y) * pitch + bx + x, quant);

      for (var y = 0; y < block; ++y)
        for (var x = fullCols; x < width; ++x)
          decoder.Next(data, start + (by + y) * pitch + x, quant);
    }

    for (var bx = 0; bx < fullCols; bx += block)
      for (var y = fullRows; y < height; ++y)
        for (var x = 0; x < block; ++x)
          decoder.Next(data, start + y * pitch + bx + x, quant);

    for (var y = fullRows; y < height; ++y)
      for (var x = fullCols; x < width; ++x)
        decoder.Next(data, start + y * pitch + x, quant);
  }

  /// <summary>The ROI scheme: each tile of HL, LH and HH starts a macro block of its own.</summary>
  private static void _ReadTiles(PgfMacroBlockDecoder decoder, PgfWavelet wavelet, int level, int levels, int quant) {
    if (level == levels) {
      decoder.ReadBlock();
      _Place(decoder, wavelet[level, PgfOrientation.LL], quant, 0, 0, -1, -1);
    }

    var tiles = 1 << (levels - level);
    for (var ty = 0; ty < tiles; ++ty)
      for (var tx = 0; tx < tiles; ++tx) {
        decoder.ReadBlock();
        foreach (var orientation in (ReadOnlySpan<PgfOrientation>)[PgfOrientation.HL, PgfOrientation.LH, PgfOrientation.HH]) {
          var band = wavelet[level, orientation];
          var (x, y, w, h) = _TilePosition(band.Width, band.Height, tiles, tx, ty);
          _Place(decoder, band, quant, x, y, w, h);
        }
      }
  }

  /// <summary>Halves the band recursively: the left or upper half takes the odd extra row or column.</summary>
  private static (int X, int Y, int Width, int Height) _TilePosition(int width, int height, int tiles, int tileX, int tileY) {
    int x = 0, y = 0, w = width, h = height;
    int left = 0, right = tiles, top = 0, bottom = tiles;
    for (var n = tiles; n > 1; n >>= 1) {
      var m = left + ((right - left) >> 1);
      if (tileX >= m) {
        x += (w + 1) >> 1;
        w >>= 1;
        left = m;
      } else {
        w = (w + 1) >> 1;
        right = m;
      }

      m = top + ((bottom - top) >> 1);
      if (tileY >= m) {
        y += (h + 1) >> 1;
        h >>= 1;
        top = m;
      } else {
        h = (h + 1) >> 1;
        bottom = m;
      }
    }

    return (x, y, w, h);
  }

  /// <summary>The scheme before version 5: HL and LH coded together in interleaved squares of four.</summary>
  private static void _DecodeInterleaved(PgfMacroBlockDecoder decoder, PgfWavelet wavelet, int level, int quant) {
    var hl = wavelet[level, PgfOrientation.HL];
    var lh = wavelet[level, PgfOrientation.LH];
    var hlData = hl.Allocate();
    var lhData = lh.Allocate();
    quant = Math.Max(0, quant - level);
    const int block = 4;
    var hlWidth = hl.Width;
    var lhWidth = lh.Width;
    var rows = lh.Height / block * block;
    var cols = hlWidth / block * block;
    var wider = lhWidth > hlWidth;

    void Pair(int hlPos, int lhPos) {
      decoder.Next(hlData, hlPos, quant);
      decoder.Next(lhData, lhPos, quant);
    }

    for (var by = 0; by < rows; by += block) {
      for (var bx = 0; bx < cols; bx += block)
        for (var y = 0; y < block; ++y)
          for (var x = 0; x < block; ++x)
            Pair((by + y) * hlWidth + bx + x, (by + y) * lhWidth + bx + x);

      for (var y = 0; y < block; ++y) {
        for (var x = cols; x < hlWidth; ++x)
          Pair((by + y) * hlWidth + x, (by + y) * lhWidth + x);

        if (wider)
          decoder.Next(lhData, (by + y) * lhWidth + hlWidth, quant);
      }
    }

    for (var bx = 0; bx < cols; bx += block)
      for (var y = rows; y < lh.Height; ++y)
        for (var x = 0; x < block; ++x)
          Pair(y * hlWidth + bx + x, y * lhWidth + bx + x);

    for (var y = rows; y < lh.Height; ++y) {
      for (var x = cols; x < hlWidth; ++x)
        Pair(y * hlWidth + x, y * lhWidth + x);

      if (wider)
        decoder.Next(lhData, y * lhWidth + hlWidth, quant);
    }

    if (hl.Height > lh.Height)
      for (var x = 0; x < hlWidth; ++x)
        decoder.Next(hlData, lh.Height * hlWidth + x, quant);
  }
}
