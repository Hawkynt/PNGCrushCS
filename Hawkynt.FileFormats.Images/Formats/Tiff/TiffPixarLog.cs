using System;
using System.Buffers.Binary;
using System.IO;

namespace FileFormat.Tiff;

/// <summary>Pixar's PixarLog compression (32909): eleven-bit log-companded samples, differenced, then zlib.</summary>
/// <remarks>
/// Converted from libtiff's <c>tif_pixarlog.c</c> (Copyright 1996-1997 Sam Leffler, 1996 Pixar, under
/// the libtiff permissive licence; see THIRD-PARTY-NOTICE.PixarLog.txt).
/// <para/>
/// Each sample is an eleven-bit token: linear up to about 0.018 and logarithmic, a constant ratio of
/// about 1.004 a step, up to about 25, with token 1250 at exactly 1.0. A row's tokens are differenced
/// per channel, wrapped to eleven bits, stored as sixteen-bit words in the file's byte order and the
/// whole strip deflated as one zlib stream. Decoding runs the tables the other way into whatever the
/// file's BitsPerSample asks for, as libtiff's guess at the caller's data format does: eight-bit,
/// sixteen-bit or 32-bit floating point.
/// </remarks>
internal static class TiffPixarLog {

  internal const ushort Compression = 32909;

  private const int _TableSize = 2048, _One = 1250, _CodeMask = 0x7FF;
  private const double _Ratio = 1.004;

  private static readonly Tables _Tables = new();

  /// <summary>Decodes one strip or tile into <paramref name="bitsPerSample"/>-bit samples, little-endian.</summary>
  public static byte[] Decode(byte[] raw, int width, int rows, int stride, int bitsPerSample, bool bigEndian) {
    if (bitsPerSample is not (8 or 16 or 32))
      throw new InvalidDataException($"PixarLog to {bitsPerSample}-bit samples is not one this reads: eight, sixteen or 32-bit float.");

    var rowSamples = width * stride;
    var samples = rowSamples * rows;
    var words = TiffDeflateHelper.Decompress(raw, samples * 2);
    var tokens = new ushort[samples];
    for (var i = 0; i < samples; ++i)
      tokens[i] = bigEndian ? BinaryPrimitives.ReadUInt16BigEndian(words.AsSpan(i * 2)) : BinaryPrimitives.ReadUInt16LittleEndian(words.AsSpan(i * 2));

    var bytes = bitsPerSample / 8;
    var output = new byte[(long)samples * bytes];
    var accumulated = new int[stride];
    for (var row = 0; row < rows; ++row) {
      var start = row * rowSamples;
      for (var i = 0; i < rowSamples; ++i) {
        var channel = i % stride;
        var token = i < stride ? tokens[start + i] & _CodeMask : (accumulated[channel] + tokens[start + i]) & 0xFFFF;
        accumulated[channel] = token;
        var index = token & _CodeMask;
        var o = (start + i) * bytes;
        switch (bitsPerSample) {
          case 8:
            output[o] = _Tables.ToLinear8[index];
            break;
          case 16:
            BinaryPrimitives.WriteUInt16LittleEndian(output.AsSpan(o), _Tables.ToLinear16[index]);
            break;
          default:
            BinaryPrimitives.WriteSingleLittleEndian(output.AsSpan(o), _Tables.ToLinearF[index]);
            break;
        }
      }
    }

    return output;
  }

  /// <summary>Encodes one strip or tile of <paramref name="bitsPerSample"/>-bit little-endian samples, words written little-endian.</summary>
  public static byte[] Encode(ReadOnlySpan<byte> data, int width, int rows, int stride, int bitsPerSample) {
    if (bitsPerSample is not (8 or 16 or 32))
      throw new ArgumentException($"PixarLog codes eight-bit, sixteen-bit or 32-bit float samples, not {bitsPerSample}-bit ones.");

    var rowSamples = width * stride;
    var bytes = bitsPerSample / 8;
    var words = new byte[rowSamples * rows * 2];
    var previous = new int[stride];
    for (var row = 0; row < rows; ++row)
    for (var i = 0; i < rowSamples; ++i) {
      var at = (row * rowSamples + i) * bytes;
      int token = bitsPerSample switch {
        8 => _Tables.From8[data[at]],
        16 => _Tables.From14[BinaryPrimitives.ReadUInt16LittleEndian(data[at..]) >> 2],
        _ => _FromFloat(BinaryPrimitives.ReadSingleLittleEndian(data[at..])),
      };
      var channel = i % stride;
      var word = i < stride ? token : (token - previous[channel]) & _CodeMask;
      previous[channel] = token;
      BinaryPrimitives.WriteUInt16LittleEndian(words.AsSpan((row * rowSamples + i) * 2), (ushort)word);
    }

    return TiffDeflateHelper.Compress(words);
  }

  /// <summary>The token for a float sample (horizontalDifferenceF's CLAMP).</summary>
  private static int _FromFloat(float v) {
    if (!(v >= 0f))
      return 0;
    if (v < 2f)
      return _Tables.FromLT2[(int)(v * _Tables.FloatSize)];
    if (v > 24.2f)
      return 2047;
    return (ushort)(int)((double)_Tables.LogK1 * Math.Log((double)v * _Tables.LogK2) + 0.5);
  }

  /// <summary>PixarLogMakeTables, computed once.</summary>
  private sealed class Tables {
    internal readonly float[] ToLinearF = new float[_TableSize + 1];
    internal readonly ushort[] ToLinear16 = new ushort[_TableSize + 1];
    internal readonly byte[] ToLinear8 = new byte[_TableSize + 1];
    internal readonly ushort[] FromLT2;
    internal readonly ushort[] From14 = new ushort[16384];
    internal readonly ushort[] From8 = new ushort[256];
    internal readonly float LogK1, LogK2, FloatSize;

    internal Tables() {
      var c = Math.Log(_Ratio);
      var nlin = (int)(1.0 / c);
      c = 1.0 / nlin;
      var b = Math.Exp(-c * _One);
      var linstep = b * c * Math.Exp(1.0);

      this.LogK1 = (float)(1.0 / c);
      this.LogK2 = (float)(1.0 / b);
      var lt2size = (int)(2.0 / linstep) + 1;
      this.FromLT2 = new ushort[lt2size];

      var j = 0;
      for (var i = 0; i < nlin; ++i)
        this.ToLinearF[j++] = (float)(i * linstep);
      for (var i = nlin; i < _TableSize; ++i)
        this.ToLinearF[j++] = (float)(b * Math.Exp(c * i));
      this.ToLinearF[2048] = this.ToLinearF[2047];

      for (var i = 0; i <= _TableSize; ++i) {
        var v = (double)this.ToLinearF[i] * 65535.0 + 0.5;
        this.ToLinear16[i] = v > 65535.0 ? (ushort)65535 : (ushort)v;
        v = (double)this.ToLinearF[i] * 255.0 + 0.5;
        this.ToLinear8[i] = v > 255.0 ? (byte)255 : (byte)v;
      }

      j = 0;
      for (var i = 0; i < lt2size; ++i) {
        if (i * linstep * (i * linstep) > (double)this.ToLinearF[j] * this.ToLinearF[j + 1])
          ++j;
        this.FromLT2[i] = (ushort)j;
      }

      j = 0;
      for (var i = 0; i < 16384; ++i) {
        while (i / 16383.0 * (i / 16383.0) > (double)this.ToLinearF[j] * this.ToLinearF[j + 1])
          ++j;
        this.From14[i] = (ushort)j;
      }

      j = 0;
      for (var i = 0; i < 256; ++i) {
        while (i / 255.0 * (i / 255.0) > (double)this.ToLinearF[j] * this.ToLinearF[j + 1])
          ++j;
        this.From8[i] = (ushort)j;
      }

      this.FloatSize = lt2size / 2;
    }
  }
}
