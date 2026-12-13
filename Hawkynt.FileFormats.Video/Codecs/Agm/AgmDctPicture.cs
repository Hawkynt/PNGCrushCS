using System;
using System.Buffers.Binary;
using System.IO;
using FileFormat.Codecs.Dv;
using FileFormat.Codecs.Mpeg4;
using FileFormat.Core;

namespace FileFormat.Codecs;

internal sealed class AgmDctPicture {
  private static ReadOnlySpan<byte> _Luma => [
    16, 11, 10, 16, 24, 40, 51, 61,
    12, 12, 14, 19, 26, 58, 60, 55,
    14, 13, 16, 24, 40, 57, 69, 56,
    14, 17, 22, 29, 51, 87, 80, 62,
    18, 22, 37, 56, 68, 109, 103, 77,
    24, 35, 55, 64, 81, 104, 113, 92,
    49, 64, 78, 87, 103, 121, 120, 101,
    72, 92, 95, 98, 112, 100, 103, 99,
  ];

  private static ReadOnlySpan<byte> _Chroma => [
    17, 18, 24, 47, 99, 99, 99, 99,
    18, 21, 26, 66, 99, 99, 99, 99,
    24, 26, 56, 99, 99, 99, 99, 99,
    47, 66, 99, 99, 99, 99, 99, 99,
    99, 99, 99, 99, 99, 99, 99, 99,
    99, 99, 99, 99, 99, 99, 99, 99,
    99, 99, 99, 99, 99, 99, 99, 99,
    99, 99, 99, 99, 99, 99, 99, 99,
  ];

  private readonly int _width;
  private readonly int _height;
  private readonly byte[][] _planes;

  private AgmDctPicture(int width, int height) {
    this._width = width;
    this._height = height;
    this._planes = [new byte[width * height], new byte[width * height / 4], new byte[width * height / 4]];
  }

  internal static AgmDctPicture Decode(ReadOnlySpan<byte> data, int visibleWidth, int visibleHeight, bool plus, bool key, AgmDctPicture? previous) {
    if (data.Length < 24)
      throw new InvalidDataException("Truncated AGM DCT header.");
    var width = BinaryPrimitives.ReadInt32LittleEndian(data);
    var height = BinaryPrimitives.ReadInt32LittleEndian(data[4..]);
    var compression = BinaryPrimitives.ReadInt32LittleEndian(data[8..]);
    if (width == int.MinValue || height == int.MinValue || compression is < 0 or > 100)
      throw new InvalidDataException("Invalid AGM DCT header.");
    var motion = width < 0 && !key;
    var coefficientMajor = height < 0;
    width = Math.Abs(width);
    height = Math.Abs(height);
    AgmVideoDecoder._ValidateSize(width, height);
    if (width < visibleWidth || height < visibleHeight || ((width | height) & 7) != 0)
      throw new InvalidDataException("AGM coded dimensions must contain the visible picture and align to eight.");
    if (!key && (previous == null || previous._width != width || previous._height != height))
      throw new InvalidDataException("AGM DCT inter picture has no matching reference.");

    var ySize = BinaryPrimitives.ReadInt32LittleEndian(data[12..]);
    var vSize = BinaryPrimitives.ReadInt32LittleEndian(data[16..]);
    var uSize = BinaryPrimitives.ReadInt32LittleEndian(data[20..]);
    data = data[24..];
    if (ySize < 0 || vSize < 0 || uSize < 0 || (long)ySize + vSize + uSize > data.Length)
      throw new InvalidDataException("Invalid AGM DCT plane lengths.");

    int[]? vectors = null;
    if (motion) {
      // The motion stream ends on the next byte boundary, even if the last symbol is aligned.
      var motionSize = data.Length - ySize - vSize - uSize;
      var bits = new AgmBits(data[..motionSize]);
      var count = ((width + 15) / 16) * ((height + 15) / 16);
      vectors = new int[count * 2];
      for (var axis = 0; axis < 2; ++axis)
        for (var i = 0; i < count;) {
          var skip = 0;
          var mapped = false;
          vectors[axis * count + i] = AgmEntropy.Coefficient(ref bits, true, ref skip, ref mapped);
          i += 1 + skip;
        }
      if (bits.BytesThroughNextBoundary > motionSize)
        throw new InvalidDataException("Truncated AGM motion stream.");
      data = data[bits.BytesThroughNextBoundary..];
    }

    var result = new AgmDctPicture(width, height);
    if (!key && !motion)
      for (var plane = 0; plane < 3; ++plane)
        previous!._planes[plane].CopyTo(result._planes[plane], 0);

    var q = (2 * compression - 100) / 100d;
    result._DecodePlane(data[..ySize], 0, q, plus, key, coefficientMajor, vectors, previous);
    data = data[ySize..];
    result._DecodePlane(data[..vSize], 2, q, plus, key, coefficientMajor, vectors, previous);
    data = data[vSize..];
    result._DecodePlane(data[..uSize], 1, q, plus, key, coefficientMajor, vectors, previous);
    return result;
  }

  private void _DecodePlane(ReadOnlySpan<byte> data, int plane, double q, bool plus, bool key, bool coefficientMajor, int[]? vectors, AgmDctPicture? previous) {
    var stride = plane == 0 ? this._width : this._width / 2;
    var height = plane == 0 ? this._height : this._height / 2;
    var blocksWide = stride / 8;
    var blocksHigh = height / 8;
    var matrix = plane == 0 ? _Luma : _Chroma;
    Span<int> quant = stackalloc int[64];
    var scan = Mpeg4Quantisation.ZigZag;
    for (var i = 0; i < 64; ++i) {
      var pos = scan[i];
      var basis = matrix[(pos & 7) * 8 + (pos >> 3)];
      var value = vectors != null
        ? q >= 0 ? 16 * (1 - q) : 16 - 32 * q
        : q >= 0 ? basis * (1 - q) : 255 - (255 - basis) * (1 + q);
      quant[i] = Math.Max(1, (int)value) * (((pos / 8) & 1) == 0 ? 1 : -1);
    }

    var bits = new AgmBits(data);
    var dc = 0;
    var skip = 0;
    // Block-major needs only one block; coefficient-major interleaves a whole row of blocks.
    var row = new int[(coefficientMajor ? blocksWide : 1) * 64];
    var map = new bool[coefficientMajor ? blocksWide : 1];
    var output = this._planes[plane];
    for (var y = 0; y < blocksHigh; ++y) {
      if (coefficientMajor) {
        Array.Clear(row);
        Array.Clear(map);
        for (var i = 0; i < 64; ++i)
          for (var x = 0; x < blocksWide; ++x) {
            var value = AgmEntropy.Coefficient(ref bits, true, ref skip, ref map[x]);
            if (key && i == 0) {
              dc = unchecked(dc + value);
              value = dc;
            }
            row[x * 64 + scan[i]] = unchecked((short)(value * quant[i]));
          }
      }

      for (var x = 0; x < blocksWide; ++x) {
        var index = coefficientMajor ? x : 0;
        var block = row.AsSpan(index * 64, 64);
        if (!coefficientMajor) {
          block.Clear();
          map[0] = false;
          for (var i = 0; i < 64; ++i) {
            var value = AgmEntropy.Coefficient(ref bits, false, ref skip, ref map[0]);
            if (key && i == 0) {
              dc = unchecked(dc + value);
              value = dc;
            }
            block[scan[i]] = unchecked((short)(value * quant[i]));
          }
        }

        var targetY = (blocksHigh - 1 - y) * 8;
        var targetX = x * 8;
        var add = !key;
        if (vectors != null) {
          var shift = plane == 0 ? 1 : 0;
          // The reference indexes motion rows using the complete macroblock width.
          var mvWidth = this._width / 16;
          var mvCount = vectors.Length / 2;
          var mv = (y >> shift) * mvWidth + (x >> shift);
          var dx = vectors[mv];
          add = dx >= -32;
          if (add) {
            var divisor = plane == 0 ? 1 : 2;
            var srcX = targetX + dx / divisor;
            var srcY = targetY - vectors[mvCount + mv] / divisor;
            if (srcX < 0 || srcY < 0 || srcX + 8 > stride || srcY + 8 > height)
              throw new InvalidDataException("AGM motion vector points outside its reference plane.");
            for (var line = 0; line < 8; ++line)
              previous!._planes[plane].AsSpan((srcY + line) * stride + srcX, 8)
                .CopyTo(output.AsSpan((targetY + line) * stride + targetX, 8));
          }
        }

        if (!key && !map[index])
          continue;
        if (key && !plus)
          block[0] = unchecked((short)(block[0] + 1024));
        DvInverseDct.Transform(block);
        for (var line = 0; line < 8; ++line)
          for (var col = 0; col < 8; ++col) {
            var value = block[line * 8 + col];
            if (add && vectors != null)
              value = unchecked((short)((value + 1) & ~3));
            var target = (targetY + line) * stride + targetX + col;
            output[target] = (byte)Math.Clamp(value + (add ? output[target] : 0), 0, 255);
          }
      }
    }
  }

  internal RawImage Crop(int width, int height) {
    var cw = (width + 1) / 2;
    var ch = (height + 1) / 2;
    var data = new byte[width * height + 2 * cw * ch];
    var offset = 0;
    for (var plane = 0; plane < 3; ++plane) {
      var w = plane == 0 ? width : cw;
      var h = plane == 0 ? height : ch;
      var stride = plane == 0 ? this._width : this._width / 2;
      var rows = plane == 0 ? this._height : this._height / 2;
      for (var y = 0; y < h; ++y) {
        this._planes[plane].AsSpan((rows - h + y) * stride + stride - w, w).CopyTo(data.AsSpan(offset, w));
        offset += w;
      }
    }
    return new() { Width = width, Height = height, Format = PixelFormat.Yuv420P8, PixelData = data };
  }
}
