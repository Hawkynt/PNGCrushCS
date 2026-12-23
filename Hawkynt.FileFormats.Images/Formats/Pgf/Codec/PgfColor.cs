using System;
using System.Buffers.Binary;

namespace FileFormat.Pgf.Codec;

/// <summary>
/// Converts between libpgf's interleaved bitmap layout and its coded channels: the reversible
/// colour transform Y = (B + 2G + R) / 4, U = R - G, V = B - G for the colour modes, and an offset
/// that centres every other channel on zero.
/// </summary>
/// <remarks>Converted from libpgf's <c>CPGFImage::RgbToYuv</c>, <c>GetBitmap</c> and <c>Downsample</c> (LGPL-2.1-or-later).</remarks>
internal static class PgfColor {

  private const int _OFFSET4 = 8;
  private const int _OFFSET6 = 32;
  private const int _OFFSET8 = 128;

  /// <summary>Bytes a row of the interleaved bitmap takes.</summary>
  public static int Pitch(int width, int bitsPerPixel) => (int)(((long)width * bitsPerPixel + 7) / 8);

  private static byte _Clamp4(int v) => (v & ~0xF) != 0 ? (byte)(v < 0 ? 0 : 15) : (byte)v;
  private static int _Clamp6(int v) => (v & ~0x3F) != 0 ? (v < 0 ? 0 : 63) : v;
  private static byte _Clamp8(int v) => (v & ~0xFF) != 0 ? (byte)(v < 0 ? 0 : 255) : (byte)v;
  private static ushort _Clamp16(int v) => (v & ~0xFFFF) != 0 ? (ushort)(v < 0 ? 0 : 65535) : (ushort)v;
  private static uint _Clamp31(int v) => v < 0 ? 0u : (uint)v;

  /// <summary>Renders the decoded channels into the interleaved bitmap libpgf's GetBitmap fills at the header's depth.</summary>
  public static byte[] Export(PgfImageMode mode, int width, int height, int channelCount, int bitsPerPixel, int[][] channels,
    int chromaWidth, bool downsample, int usedBits, byte versionFlags) {
    var pitch = Pitch(width, bitsPerPixel);
    var output = new byte[(long)pitch * height];
    var y = channels[0];
    switch (mode) {
      case PgfImageMode.Bitmap: {
        var bytes = (width + 7) / 8;
        if ((versionFlags & PgfFile.Version7) != 0) {
          for (var i = 0; i < height; ++i)
            for (var x = 0; x < width; ++x)
              if ((y[i * width + x] & 1) != 0)
                output[i * pitch + (x >> 3)] |= (byte)(0x80 >> (x & 7));
        } else {
          // Before version 7 a coefficient held eight pixels, a byte each; before version 5 the
          // rows were also packed at that byte width instead of at the channel width.
          var stride = (versionFlags & PgfFile.Version5) != 0 ? width : bytes;
          for (var i = 0; i < height; ++i)
            for (var j = 0; j < bytes; ++j)
              output[i * pitch + j] = _Clamp8(y[i * stride + j] + _OFFSET8);
        }

        break;
      }
      case PgfImageMode.GrayScale or PgfImageMode.IndexedColor or PgfImageMode.HslColor or PgfImageMode.HsbColor:
        for (var p = 0; p < width * height; ++p)
          for (var c = 0; c < channelCount; ++c)
            output[p * channelCount + c] = _Clamp8(channels[c][p] + _OFFSET8);

        break;
      case PgfImageMode.Gray16: {
        var shift = 16 - usedBits;
        var offset = 1 << (usedBits - 1);
        for (var p = 0; p < width * height; ++p)
          BinaryPrimitives.WriteUInt16LittleEndian(output.AsSpan(p * 2), _Clamp16((y[p] + offset) << shift));

        break;
      }
      case PgfImageMode.Gray32: {
        var shift = 31 - usedBits;
        var offset = 1 << (usedBits - 1);
        for (var p = 0; p < width * height; ++p)
          BinaryPrimitives.WriteUInt32LittleEndian(output.AsSpan(p * 4), _Clamp31((y[p] + offset) << shift));

        break;
      }
      case PgfImageMode.RgbColor or PgfImageMode.Rgba or PgfImageMode.CmykColor or PgfImageMode.LabColor: {
        var u = channels[1];
        var v = channels[2];
        var a = channelCount > 3 ? channels[3] : null;
        var stride = bitsPerPixel / 8;
        for (var i = 0; i < height; ++i) {
          var row = i * pitch;
          var chromaRow = downsample ? (i >> 1) * chromaWidth : i * width;
          for (var j = 0; j < width; ++j) {
            var at = row + j * stride;
            var yPos = i * width + j;
            var uPos = chromaRow + (downsample ? j >> 1 : j);
            if (mode == PgfImageMode.LabColor) {
              output[at] = _Clamp8(y[yPos] + _OFFSET8);
              output[at + 1] = _Clamp8(u[uPos] + _OFFSET8);
              output[at + 2] = _Clamp8(v[uPos] + _OFFSET8);
              continue;
            }

            var g = _Clamp8(y[yPos] + _OFFSET8 - ((u[uPos] + v[uPos]) >> 2));
            output[at + 1] = g;
            output[at + 2] = _Clamp8(u[uPos] + g);
            output[at] = _Clamp8(v[uPos] + g);
            if (a != null)
              output[at + 3] = _Clamp8(a[uPos] + _OFFSET8);
          }
        }

        break;
      }
      case PgfImageMode.Rgb48 or PgfImageMode.Cmyk64 or PgfImageMode.Lab48: {
        var u = channels[1];
        var v = channels[2];
        var a = channelCount > 3 ? channels[3] : null;
        var shift = 16 - usedBits;
        var offset = 1 << (usedBits - 1);
        var stride = bitsPerPixel / 8;
        for (var i = 0; i < height; ++i) {
          var row = i * pitch;
          var chromaRow = downsample ? (i >> 1) * chromaWidth : i * width;
          for (var j = 0; j < width; ++j) {
            var at = row + j * stride;
            var yPos = i * width + j;
            var uPos = chromaRow + (downsample ? j >> 1 : j);
            var span = output.AsSpan(at);
            if (mode == PgfImageMode.Lab48) {
              BinaryPrimitives.WriteUInt16LittleEndian(span, _Clamp16((y[yPos] + offset) << shift));
              BinaryPrimitives.WriteUInt16LittleEndian(span[2..], _Clamp16((u[uPos] + offset) << shift));
              BinaryPrimitives.WriteUInt16LittleEndian(span[4..], _Clamp16((v[uPos] + offset) << shift));
              continue;
            }

            var g = y[yPos] + offset - ((u[uPos] + v[uPos]) >> 2);
            BinaryPrimitives.WriteUInt16LittleEndian(span[2..], _Clamp16(g << shift));
            BinaryPrimitives.WriteUInt16LittleEndian(span[4..], _Clamp16((u[uPos] + g) << shift));
            BinaryPrimitives.WriteUInt16LittleEndian(span, _Clamp16((v[uPos] + g) << shift));
            if (a != null)
              BinaryPrimitives.WriteUInt16LittleEndian(span[6..], _Clamp16((a[uPos] + offset) << shift));
          }
        }

        break;
      }
      case PgfImageMode.Rgb12: {
        var u = channels[1];
        var v = channels[2];
        for (var i = 0; i < height; ++i) {
          var cnt = i * pitch;
          for (var j = 0; j < width; ++j) {
            var p = i * width + j;
            var g = _Clamp4(y[p] + _OFFSET4 - ((u[p] + v[p]) >> 2));
            if (j % 2 == 0) {
              output[cnt] = (byte)(_Clamp4(v[p] + g) | (g << 4));
              ++cnt;
              output[cnt] = _Clamp4(u[p] + g);
            } else {
              output[cnt] |= (byte)(_Clamp4(v[p] + g) << 4);
              ++cnt;
              output[cnt] = (byte)(g | (_Clamp4(u[p] + g) << 4));
              ++cnt;
            }
          }
        }

        break;
      }
      case PgfImageMode.Rgb16: {
        var u = channels[1];
        var v = channels[2];
        for (var p = 0; p < width * height; ++p) {
          var row = p / width;
          var g = _Clamp6(y[p] + _OFFSET6 - ((u[p] + v[p]) >> 2));
          var word = (g << 5) | ((_Clamp6(u[p] + g) >> 1) << 11) | (_Clamp6(v[p] + g) >> 1);
          BinaryPrimitives.WriteUInt16LittleEndian(output.AsSpan(row * pitch + (p - row * width) * 2), (ushort)word);
        }

        break;
      }
      default:
        throw new NotSupportedException($"PGF image mode {mode} is not supported.");
    }

    return output;
  }

  /// <summary>Splits an interleaved bitmap into the channels the encoder codes.</summary>
  public static int[][] Import(PgfImageMode mode, int width, int height, int channelCount, int bitsPerPixel, ReadOnlySpan<byte> pixels, int usedBits) {
    var pitch = Pitch(width, bitsPerPixel);
    var size = width * height;
    var channels = new int[channelCount][];
    for (var c = 0; c < channelCount; ++c)
      channels[c] = new int[size];

    var y = channels[0];
    switch (mode) {
      case PgfImageMode.Bitmap:
        for (var i = 0; i < height; ++i)
          for (var x = 0; x < width; ++x)
            y[i * width + x] = (pixels[i * pitch + (x >> 3)] >> (7 - (x & 7))) & 1;

        break;
      case PgfImageMode.GrayScale or PgfImageMode.IndexedColor or PgfImageMode.HslColor or PgfImageMode.HsbColor or PgfImageMode.LabColor:
        for (var p = 0; p < size; ++p)
          for (var c = 0; c < channelCount; ++c)
            channels[c][p] = pixels[(p / width) * pitch + (p % width) * channelCount + c] - _OFFSET8;

        break;
      case PgfImageMode.Gray16 or PgfImageMode.Lab48: {
        var shift = 16 - usedBits;
        var offset = 1 << (usedBits - 1);
        for (var p = 0; p < size; ++p)
          for (var c = 0; c < channelCount; ++c)
            channels[c][p] = (BinaryPrimitives.ReadUInt16LittleEndian(pixels[((p / width) * pitch + ((p % width) * channelCount + c) * 2)..]) >> shift) - offset;

        break;
      }
      case PgfImageMode.Gray32: {
        var shift = 31 - usedBits;
        var offset = 1 << (usedBits - 1);
        for (var p = 0; p < size; ++p)
          y[p] = (int)(BinaryPrimitives.ReadUInt32LittleEndian(pixels[((p / width) * pitch + (p % width) * 4)..]) >> shift) - offset;

        break;
      }
      case PgfImageMode.RgbColor or PgfImageMode.Rgba or PgfImageMode.CmykColor: {
        var stride = bitsPerPixel / 8;
        for (var p = 0; p < size; ++p) {
          var at = (p / width) * pitch + (p % width) * stride;
          int b = pixels[at], g = pixels[at + 1], r = pixels[at + 2];
          y[p] = ((b + (g << 1) + r) >> 2) - _OFFSET8;
          channels[1][p] = r - g;
          channels[2][p] = b - g;
          if (channelCount > 3)
            channels[3][p] = pixels[at + 3] - _OFFSET8;
        }

        break;
      }
      case PgfImageMode.Rgb48 or PgfImageMode.Cmyk64: {
        var shift = 16 - usedBits;
        var offset = 1 << (usedBits - 1);
        var stride = bitsPerPixel / 8;
        for (var p = 0; p < size; ++p) {
          var span = pixels[((p / width) * pitch + (p % width) * stride)..];
          var b = BinaryPrimitives.ReadUInt16LittleEndian(span) >> shift;
          var g = BinaryPrimitives.ReadUInt16LittleEndian(span[2..]) >> shift;
          var r = BinaryPrimitives.ReadUInt16LittleEndian(span[4..]) >> shift;
          y[p] = ((b + (g << 1) + r) >> 2) - offset;
          channels[1][p] = r - g;
          channels[2][p] = b - g;
          if (channelCount > 3)
            channels[3][p] = (BinaryPrimitives.ReadUInt16LittleEndian(span[6..]) >> shift) - offset;
        }

        break;
      }
      case PgfImageMode.Rgb12:
        for (var i = 0; i < height; ++i) {
          var cnt = i * pitch;
          var rgb = 0;
          for (var x = 0; x < width; ++x) {
            int b, g, r;
            if (x % 2 == 0) {
              rgb = pixels[cnt];
              b = rgb & 0x0F;
              g = (rgb & 0xF0) >> 4;
              ++cnt;
              rgb = pixels[cnt];
              r = rgb & 0x0F;
            } else {
              b = (rgb & 0xF0) >> 4;
              ++cnt;
              rgb = pixels[cnt];
              g = rgb & 0x0F;
              r = (rgb & 0xF0) >> 4;
              ++cnt;
            }

            var p = i * width + x;
            y[p] = ((b + (g << 1) + r) >> 2) - _OFFSET4;
            channels[1][p] = r - g;
            channels[2][p] = b - g;
          }
        }

        break;
      case PgfImageMode.Rgb16:
        for (var p = 0; p < size; ++p) {
          var rgb = BinaryPrimitives.ReadUInt16LittleEndian(pixels[((p / width) * pitch + (p % width) * 2)..]);
          var r = (rgb & 0xF800) >> 10;
          var g = (rgb & 0x07E0) >> 5;
          var b = (rgb & 0x001F) << 1;
          y[p] = ((b + (g << 1) + r) >> 2) - _OFFSET6;
          channels[1][p] = r - g;
          channels[2][p] = b - g;
        }

        break;
      default:
        throw new NotSupportedException($"PGF image mode {mode} cannot be written.");
    }

    return channels;
  }

  /// <summary>Halves a channel in both directions in place, averaging each 2x2 block; returns its new size.</summary>
  public static (int Width, int Height) Downsample(int[] buffer, int width, int height) {
    var w2 = width / 2;
    var h2 = height / 2;
    var oddW = width % 2;
    var oddH = height % 2;
    int lo = 0, hi = width, sampled = 0;
    for (var i = 0; i < h2; ++i) {
      for (var j = 0; j < w2; ++j) {
        buffer[sampled++] = (buffer[lo] + buffer[lo + 1] + buffer[hi] + buffer[hi + 1]) >> 2;
        lo += 2;
        hi += 2;
      }

      if (oddW != 0) {
        buffer[sampled++] = (buffer[lo] + buffer[hi]) >> 1;
        ++lo;
        ++hi;
      }

      lo += width;
      hi += width;
    }

    if (oddH != 0) {
      for (var j = 0; j < w2; ++j) {
        buffer[sampled++] = (buffer[lo] + buffer[lo + 1]) >> 1;
        lo += 2;
      }

      if (oddW != 0)
        buffer[sampled] = buffer[lo];
    }

    return ((width + 1) / 2, (height + 1) / 2);
  }
}
