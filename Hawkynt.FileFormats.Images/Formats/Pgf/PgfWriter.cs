using System;
using System.Buffers.Binary;
using System.IO;
using FileFormat.Pgf.Codec;

namespace FileFormat.Pgf;

/// <summary>
/// Writes PGF files as libpgf 7 does in its default 32-bit build without ROI tiling: the same
/// level count, quantization, chroma halving, block partitioning and bit-plane coding, so the
/// output matches libpgf's byte for byte.
/// </summary>
public static class PgfWriter {

  private const int _MAX_LEVEL = 30;

  public static byte[] ToBytes(PgfFile file) {
    var mode = file.Mode;
    var width = file.Width;
    var height = file.Height;
    if (width <= 0 || height <= 0)
      throw new InvalidDataException("A PGF image needs a positive size.");

    if (file.Quality is < 0 or > 31)
      throw new InvalidDataException("PGF quality runs from 0 (lossless) to 31.");

    var bpp = PgfFile.BitsPerPixelOf(mode);
    var channelCount = PgfFile.ChannelsOf(mode);
    var bpc = bpp / channelCount;
    var usedBits = bpc <= 8 ? bpc : file.UsedBitsPerChannel is > 0 and var used && used <= Math.Min(31, bpc) ? used : Math.Min(31, bpc);
    if (file.PixelData == null || file.PixelData.Length < (long)PgfColor.Pitch(width, bpp) * height)
      throw new InvalidDataException("PGF pixel data does not cover the image.");

    if (mode == PgfImageMode.IndexedColor && file.Palette is not { Length: 768 })
      throw new InvalidDataException("An indexed PGF needs a 256-entry RGB palette.");

    var levels = _ComputeLevels(width, height, file.Levels);
    var downsample = file.Quality > 3 && mode is PgfImageMode.RgbColor or PgfImageMode.Rgba or PgfImageMode.Rgb48
      or PgfImageMode.CmykColor or PgfImageMode.Cmyk64 or PgfImageMode.LabColor or PgfImageMode.Lab48;
    var quant = downsample ? file.Quality - 1 : file.Quality;

    var channels = PgfColor.Import(mode, width, height, channelCount, bpp, file.PixelData, usedBits);
    var sizes = new (int Width, int Height)[channelCount];
    for (var c = 0; c < channelCount; ++c)
      sizes[c] = c > 0 && downsample ? PgfColor.Downsample(channels[c], width, height) : (width, height);

    var userData = file.UserData ?? [];
    var headerSize = PgfFile.HeaderSize + (mode == PgfImageMode.IndexedColor ? PgfFile.ColorTableSize : 0) + userData.Length;
    using var output = new MemoryStream();
    Span<byte> pre = stackalloc byte[8];
    "PGF"u8.CopyTo(pre);
    pre[3] = PgfFile.CurrentVersion;
    BinaryPrimitives.WriteUInt32LittleEndian(pre[4..], (uint)headerSize);
    output.Write(pre);

    Span<byte> header = stackalloc byte[PgfFile.HeaderSize];
    BinaryPrimitives.WriteUInt32LittleEndian(header, (uint)width);
    BinaryPrimitives.WriteUInt32LittleEndian(header[4..], (uint)height);
    header[8] = (byte)levels;
    header[9] = (byte)file.Quality;
    header[10] = (byte)bpp;
    header[11] = (byte)channelCount;
    header[12] = (byte)mode;
    header[13] = (byte)usedBits;
    BinaryPrimitives.WriteUInt16LittleEndian(header[14..], PgfFile.CurrentCodecVersion);
    output.Write(header);

    if (mode == PgfImageMode.IndexedColor) {
      var palette = file.Palette!;
      for (var i = 0; i < 256; ++i)
        output.Write([palette[i * 3 + 2], palette[i * 3 + 1], palette[i * 3], 0]);
    }

    output.Write(userData);
    var levelLengthPosition = output.Position;
    output.Write(new byte[levels * 4]);

    if (levels == 0) {
      Span<byte> word = stackalloc byte[4];
      for (var c = 0; c < channelCount; ++c)
        for (var i = 0; i < sizes[c].Width * sizes[c].Height; ++i) {
          BinaryPrimitives.WriteInt32LittleEndian(word, channels[c][i]);
          output.Write(word);
        }

      return output.ToArray();
    }

    var wavelets = new PgfWavelet[channelCount];
    for (var c = 0; c < channelCount; ++c) {
      var wavelet = wavelets[c] = new(sizes[c].Width, sizes[c].Height, levels);
      wavelet[0, PgfOrientation.LL].Data = channels[c];
      for (var level = 0; level < levels; ++level)
        wavelet.Forward(level, quant);
    }

    var encoder = new PgfMacroBlockEncoder(output, levels);
    for (var level = levels; level > 0; --level) {
      foreach (var wavelet in wavelets) {
        if (level == levels)
          _Extract(encoder, wavelet[level, PgfOrientation.LL]);

        _Extract(encoder, wavelet[level, PgfOrientation.HL]);
        _Extract(encoder, wavelet[level, PgfOrientation.LH]);
        _Extract(encoder, wavelet[level, PgfOrientation.HH]);
      }

      encoder.EndLevel(level - 1);
    }

    encoder.Flush();
    var end = output.Position;
    output.Position = levelLengthPosition;
    Span<byte> length = stackalloc byte[4];
    foreach (var value in encoder.LevelLengths) {
      BinaryPrimitives.WriteUInt32LittleEndian(length, value);
      output.Write(length);
    }

    output.Position = end;
    return output.ToArray();
  }

  /// <summary>One level per halving while the smaller side exceeds 100 pixels, then fewer until five taps fit the smallest level twice.</summary>
  private static int _ComputeLevels(int width, int height, int requested) {
    const int maxThumbnailWidth = 20 * PgfWavelet.FilterSize;
    var m = Math.Min(width, height);
    var levels = requested;
    if (levels is < 1 or > _MAX_LEVEL) {
      levels = 1;
      for (var s = m; s > maxThumbnailWidth; s >>= 1)
        ++levels;
    }

    var size = (long)PgfWavelet.FilterSize << levels;
    while (m < size) {
      --levels;
      size >>= 1;
    }

    return Math.Clamp(levels, 0, _MAX_LEVEL);
  }

  /// <summary>Writes a whole band in the eight-by-eight partitioning order.</summary>
  private static void _Extract(PgfMacroBlockEncoder encoder, PgfSubband band) {
    var data = band.Data!;
    const int block = 8;
    var width = band.Width;
    var height = band.Height;
    var fullRows = height / block * block;
    var fullCols = width / block * block;
    for (var by = 0; by < fullRows; by += block) {
      for (var bx = 0; bx < fullCols; bx += block)
        for (var y = 0; y < block; ++y)
          for (var x = 0; x < block; ++x)
            encoder.Write(data[(by + y) * width + bx + x]);

      for (var y = 0; y < block; ++y)
        for (var x = fullCols; x < width; ++x)
          encoder.Write(data[(by + y) * width + x]);
    }

    for (var bx = 0; bx < fullCols; bx += block)
      for (var y = fullRows; y < height; ++y)
        for (var x = 0; x < block; ++x)
          encoder.Write(data[y * width + bx + x]);

    for (var y = fullRows; y < height; ++y)
      for (var x = fullCols; x < width; ++x)
        encoder.Write(data[y * width + x]);
  }
}
