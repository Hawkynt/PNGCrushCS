using System;
using System.IO;
using FileFormat.Jpeg;

namespace FileFormat.Codecs;

internal static class RadiusStudioCoding {
  internal const int MaximumPixels = 16_777_216;
  internal const int Alignment = 2048;

  internal static readonly JpegHuffmanTable LumaDc = _Table(JpegStandardTables.DcLuminanceBits, JpegStandardTables.DcLuminanceValues);
  internal static readonly JpegHuffmanTable LumaAc = _Table(JpegStandardTables.AcLuminanceBits, JpegStandardTables.AcLuminanceValues);
  internal static readonly JpegHuffmanTable ChromaDc = _Table(JpegStandardTables.DcChrominanceBits, JpegStandardTables.DcChrominanceValues);
  internal static readonly JpegHuffmanTable ChromaAc = _Table(JpegStandardTables.AcChrominanceBits, JpegStandardTables.AcChrominanceValues);

  private static JpegHuffmanTable _Table(byte[] bits, byte[] values) {
    var table = new JpegHuffmanTable { Bits = bits, Values = values };
    table.BuildTables();
    return table;
  }

  internal static void ValidateGeometry(int width, int height) {
    if (width <= 0 || height <= 0 || width > ushort.MaxValue || height > ushort.MaxValue
        || (long)width * height > MaximumPixels)
      throw new NotSupportedException($"PGVV picture geometry {width}x{height} is outside the supported allocation limits.");
  }

  internal static int[] Quantization(byte[] basis, int multiplier) {
    var result = new int[64];
    for (var i = 0; i < 64; ++i)
      result[i] = Math.Clamp((basis[JpegZigZag.Order[i]] * multiplier + 25) / 50, 1, 255);
    return result;
  }

  // JPEG codebooks are reused, but the field reader has no marker or byte-stuffing semantics.
  internal ref struct EntropyReader(ReadOnlySpan<byte> data) {
    private readonly ReadOnlySpan<byte> _data = data;
    private int _position;
    private int _remaining;
    private int _current;

    private int _Bit() {
      if (this._remaining == 0) {
        if (this._position == this._data.Length)
          throw new InvalidDataException("PGVV field entropy is truncated.");
        this._current = this._data[this._position++];
        this._remaining = 8;
      }
      return (this._current >> --this._remaining) & 1;
    }

    private int _Symbol(JpegHuffmanTable table) {
      var code = 0;
      var index = 0;
      for (var length = 1; length <= 16; ++length) {
        code = (code << 1) | this._Bit();
        var count = table.Bits[length - 1];
        var first = table.MaxCode[length] - count + 1;
        if (count != 0 && code >= first && code <= table.MaxCode[length])
          return table.Values[index + code - first];
        index += count;
      }
      throw new InvalidDataException("PGVV field contains an invalid Huffman code.");
    }

    private int _Amplitude(int count) {
      if (count == 0)
        return 0;
      var value = 0;
      for (var i = 0; i < count; ++i)
        value = (value << 1) | this._Bit();
      return JpegBitReader.Extend(value, count);
    }

    internal void ReadBlock(short[] coefficients, int[] quant, bool chroma, ref int predictor) {
      Array.Clear(coefficients);
      var dc = _Symbol(chroma ? ChromaDc : LumaDc);
      if (dc > 11)
        throw new InvalidDataException("PGVV DC category exceeds baseline JPEG.");
      predictor += _Amplitude(dc);
      _ValidateCoefficient(predictor, quant[0]);
      coefficients[0] = (short)predictor;
      var table = chroma ? ChromaAc : LumaAc;
      for (var k = 1; k < 64;) {
        var symbol = _Symbol(table);
        if (symbol == 0)
          break;
        if (symbol == 0xF0) {
          k += 16;
          if (k > 64)
            throw new InvalidDataException("PGVV zero run exceeds the coefficient block.");
          continue;
        }
        var size = symbol & 15;
        k += symbol >> 4;
        if (k >= 64 || size is 0 or > 10)
          throw new InvalidDataException("PGVV AC coefficient exceeds the baseline block.");
        var amplitude = _Amplitude(size);
        _ValidateCoefficient(amplitude, quant[k]);
        coefficients[k++] = (short)amplitude;
      }
    }

    private static void _ValidateCoefficient(int value, int quant) {
      // A centered 8-bit 8x8 DCT is bounded by 1024 before quantization rounding.
      // Leave headroom for rounding, but refuse predictors that grow without bound.
      if (Math.Abs((long)value * quant) > 2048)
        throw new InvalidDataException("PGVV dequantized coefficient is outside the supported 8-bit range.");
    }
  }
}
