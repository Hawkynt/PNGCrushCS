using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using FileFormat.Jpeg;

namespace FileFormat.JpegXt;

/// <summary>
/// Writes lossless JPEG XT files (ISO/IEC 18477-8 coding within the integer profile): a legacy
/// baseline JPEG every decoder shows, and a residual codestream that restores the exact samples.
/// </summary>
/// <remarks>
/// <para>
/// The legacy picture is the sample's top eight bits (integers) or a tone-mapped rendering
/// (half floats), coded at quality 90 without chroma subsampling by the JPEG package's encoder.
/// The writer then reconstructs it exactly as a JPEG XT decoder must, takes the difference to the
/// original modulo the output range, and codes that difference with the DCT bypassed, the
/// identity residual transformation and a quantiser of one — the combination whose residual always
/// fits sixteen bits, so no picture is refused for being hard to predict.
/// </para>
/// <para>
/// Sixteen-bit integers use the default base lookup (the identity stretched from eight to sixteen
/// bits); half floats carry a TONE table that inverts the tone curve. Alpha, when present, is a
/// second lossless layer of the same kind (ALFA with ARES, ISO/IEC 18477-9).
/// </para>
/// </remarks>
public static class JpegXtWriter {

  private const int _BaseQuality = 90;

  public static byte[] ToBytes(JpegXtFile file) {
    ArgumentNullException.ThrowIfNull(file);
    if (file.Channels is not (1 or 3))
      throw new ArgumentException("JPEG XT writing needs one or three channels.", nameof(file));
    if (file.Width is <= 0 or > 65535 || file.Height is <= 0 or > 65535)
      throw new ArgumentException("JPEG XT dimensions must be 1 to 65535.", nameof(file));
    if (file.IsHalfFloat ? file.Bits != 16 : file.Bits is not (8 or 16))
      throw new ArgumentException("JPEG XT writing takes 8- or 16-bit integers or half floats.", nameof(file));
    if (file.Samples.Length != file.Width * file.Height * file.Channels)
      throw new ArgumentException("JPEG XT sample count does not match the dimensions.", nameof(file));

    var image = _CodeLayer(file.Samples, file.Width, file.Height, file.Channels, file.Bits, file.IsHalfFloat);
    _Layer? alpha = null;
    if (file.Alpha != null) {
      if (file.AlphaBits is not (8 or 16) || file.Alpha.Length != file.Width * file.Height)
        throw new ArgumentException("JPEG XT alpha must be 8 or 16 bits, one sample per pixel.", nameof(file));
      alpha = _CodeLayer(file.Alpha, file.Width, file.Height, 1, file.AlphaBits, false);
    }

    var boxes = new List<(uint Type, byte[] Payload)> {
      (JpegXtBoxes.FileType, _FileType(alpha != null)),
    };
    if (image.Tone != null)
      boxes.Add((JpegXtBoxes.Tone, image.Tone));
    if (alpha != null)
      boxes.Add((JpegXtBoxes.AlphaSpec, _Spec(alpha, isAlpha: true)));
    boxes.Add((JpegXtBoxes.Spec, _Spec(image, isAlpha: false)));
    boxes.Add((JpegXtBoxes.Residual, image.Residual));
    if (alpha != null) {
      boxes.Add((JpegXtBoxes.Alpha, alpha.Legacy));
      boxes.Add((JpegXtBoxes.AlphaResidual, alpha.Residual));
    }

    var checksum = new byte[4];
    BinaryPrimitives.WriteUInt32BigEndian(checksum, (uint)image.Checksum);
    boxes.Add((JpegXtBoxes.Checksum, checksum));

    return _Splice(image.Legacy, boxes);
  }

  private sealed record _Layer(byte[] Legacy, byte[] Residual, byte[]? Tone, int ResidualBits, bool HalfFloat, int Channels, int Checksum);

  /// <summary>Codes one layer: legacy JPEG, its exact reconstruction, and the residual that completes it.</summary>
  private static _Layer _CodeLayer(ushort[] samples, int width, int height, int channels, int bits, bool half) {
    var pixels = width * height;
    var residualBits = bits - 8;
    var outMax = (1 << bits) - 1;
    var outShift = (outMax + 1) >> 1;

    // Targets in the integer domain the decoder computes in.
    var target = new int[samples.Length];
    for (var i = 0; i < samples.Length; ++i)
      target[i] = half ? _InvertNegatives(samples[i]) : samples[i];

    // The legacy picture.
    var legacyChannels = channels == 1 ? 1 : 3;
    var rgb = new byte[pixels * legacyChannels];
    int[]? tone = null;
    if (half) {
      tone = new int[256];
      for (var v = 0; v < 256; ++v)
        tone[v] = _InvertNegatives(BitConverter.HalfToUInt16Bits((Half)_ToneInverse(v)));
    }

    for (var i = 0; i < pixels * legacyChannels; ++i)
      rgb[i] = half ? _ToneForward(samples[i]) : (byte)(samples[i] >> (bits - 8));

    var legacy = JpegWriter.LossyEncode(rgb, width, height, _BaseQuality, JpegMode.Baseline, JpegSubsampling.Chroma444,
      optimizeHuffman: true, isGrayscale: channels == 1);

    // Reconstruct it exactly as a decoder will, with the specification about to be written but no residual.
    var spec = JpegXtSpec.Parse(_SpecBody(residualBits, half, channels, tone != null), isAlpha: false);
    var namespaceTables = new JpegXtReconstructor.Namespace();
    if (tone != null)
      namespaceTables.Tones[0] = new(0, residualBits, tone);
    var frame = JpegXtCodestream.Decode(legacy, 0, [], computeChecksum: true);
    var prediction = JpegXtReconstructor.Reconstruct(frame, null, spec, namespaceTables, -1);

    // The residual, modulo the output range, centred on zero.
    var residual = new int[samples.Length];
    for (var i = 0; i < samples.Length; ++i) {
      var predicted = half ? _InvertNegatives(prediction.Samples[i]) : prediction.Samples[i];
      residual[i] = ((target[i] - predicted + outShift) & outMax) - outShift;
    }

    byte[]? toneBox = null;
    if (tone != null) {
      toneBox = new byte[1 + 256 * 2];
      toneBox[0] = (byte)residualBits;
      for (var v = 0; v < 256; ++v)
        BinaryPrimitives.WriteUInt16BigEndian(toneBox.AsSpan(1 + v * 2), (ushort)tone[v]);
    }

    return new(legacy, _ResidualCodestream(residual, width, height, channels, bits), toneBox, residualBits, half, channels, frame.Checksum);
  }

  /// <summary>A simple global tone curve for the legacy rendering of half floats: x/(1+x), then gamma 1/2.2.</summary>
  private static byte _ToneForward(ushort halfBits) {
    var x = (double)BitConverter.UInt16BitsToHalf(halfBits);
    if (!(x > 0))
      return 0;
    if (double.IsPositiveInfinity(x))
      return 255;
    var v = Math.Pow(x / (1 + x), 1 / 2.2) * 255 + 0.5;
    return (byte)Math.Clamp((int)v, 0, 255);
  }

  private static double _ToneInverse(int v) {
    var y = Math.Pow(Math.Min(v, 254.5) / 255.0, 2.2);
    return y / (1 - y);
  }

  private static int _InvertNegatives(int x) {
    var w = (short)x;
    return (ushort)(short)(((w >> 15) & 0x7FFF) ^ w);
  }

  private static byte[] _FileType(bool alpha) {
    var result = new byte[alpha ? 16 : 12];
    "jpxt"u8.CopyTo(result);
    "lsfp"u8.CopyTo(result.AsSpan(8));
    if (alpha)
      "acfp"u8.CopyTo(result.AsSpan(12));
    return result;
  }

  private static byte[] _Spec(_Layer layer, bool isAlpha) {
    var body = _SpecBody(layer.ResidualBits, layer.HalfFloat, layer.Channels, layer.Tone != null);
    if (!isAlpha)
      return body;

    // Regular alpha composition, black matte.
    var amul = new byte[8 + 10];
    BinaryPrimitives.WriteUInt32BigEndian(amul, (uint)amul.Length);
    "AMUL"u8.CopyTo(amul.AsSpan(4));
    amul[8] = 0x10;
    return [.. amul, .. body];
  }

  private static byte[] _SpecBody(int residualBits, bool half, int channels, bool tone) {
    var ms = new MemoryStream();
    void Sub(string type, params byte[] content) {
      Span<byte> header = stackalloc byte[8];
      BinaryPrimitives.WriteUInt32BigEndian(header, (uint)(8 + content.Length));
      for (var i = 0; i < 4; ++i)
        header[4 + i] = (byte)type[i];
      ms.Write(header);
      ms.Write(content);
    }

    Sub("RDCT", 0x30);
    if (channels == 3) {
      Sub("RTRF", 0x10);
      Sub("LTRF", 0x20);
    }
    Sub("LDCT", 0x00);
    if (tone)
      Sub("LPTS", 0x00, 0x00);
    Sub("OCON", (byte)((residualBits << 4) | 0x08 | (half ? 0x04 : 0)), 0, 0);
    return ms.ToArray();
  }

  /// <summary>
  /// Codes the residual as an XT residual codestream: SOF B1, a quantiser of one, one interleaved
  /// sequential scan in which every coefficient including the first is coded like an AC one.
  /// </summary>
  private static byte[] _ResidualCodestream(int[] residual, int width, int height, int channels, int bits) {
    var blocksWide = (width + 7) / 8;
    var blocksHigh = (height + 7) / 8;

    // Blocks in scan order, padded by edge replication.
    var blocks = new int[blocksWide * blocksHigh * channels][];
    var at = 0;
    for (var by = 0; by < blocksHigh; ++by)
    for (var bx = 0; bx < blocksWide; ++bx)
    for (var c = 0; c < channels; ++c) {
      var block = new int[64];
      for (var k = 0; k < 64; ++k) {
        var natural = JpegZigZag.Order[k];
        var x = Math.Min(bx * 8 + (natural & 7), width - 1);
        var y = Math.Min(by * 8 + (natural >> 3), height - 1);
        block[k] = residual[(y * width + x) * channels + c];
      }
      blocks[at++] = block;
    }

    var frequencies = new long[256];
    foreach (var block in blocks)
      _Code(block, null, null, frequencies);
    var table = JpegHuffmanTable.FromFrequencies(frequencies, 255);

    var ms = new MemoryStream();
    ms.Write([0xFF, 0xD8]);

    // DQT: table 0, all steps one.
    ms.Write([0xFF, 0xDB, 0x00, 0x43, 0x00]);
    for (var i = 0; i < 64; ++i)
      ms.WriteByte(1);

    // SOF B1: residual sequential.
    var sofLength = 8 + 3 * channels;
    ms.Write([0xFF, 0xB1, (byte)(sofLength >> 8), (byte)sofLength, (byte)bits, (byte)(height >> 8), (byte)height, (byte)(width >> 8), (byte)width, (byte)channels]);
    for (var c = 0; c < channels; ++c)
      ms.Write([(byte)(c + 1), 0x11, 0x00]);

    // DHT: AC table 0.
    var count = 0;
    foreach (var b in table.Bits)
      count += b;
    var dhtLength = 2 + 1 + 16 + count;
    ms.Write([0xFF, 0xC4, (byte)(dhtLength >> 8), (byte)dhtLength, 0x10]);
    ms.Write(table.Bits);
    ms.Write(table.Values.AsSpan(0, count));

    var sosLength = 6 + 2 * channels;
    ms.Write([0xFF, 0xDA, (byte)(sosLength >> 8), (byte)sosLength, (byte)channels]);
    for (var c = 0; c < channels; ++c)
      ms.Write([(byte)(c + 1), 0x00]);
    ms.Write([0x00, 0x3F, 0x00]);

    var writer = new JpegBitWriter(ms);
    foreach (var block in blocks)
      _Code(block, writer, table, null);
    writer.FlushBits();

    ms.Write([0xFF, 0xD9]);
    return ms.ToArray();
  }

  /// <summary>Codes (or counts) one block in the XT residual mode.</summary>
  private static void _Code(int[] zigzag, JpegBitWriter? writer, JpegHuffmanTable? table, long[]? frequencies) {
    void Symbol(int symbol) {
      if (frequencies != null)
        ++frequencies[symbol];
      else
        writer!.WriteHuffmanCode(table!.EhufCo[symbol], table.EhufSi[symbol]);
    }

    var run = 0;
    for (var k = 0; k < 64; ++k) {
      var v = zigzag[k];
      if (v == 0) {
        ++run;
        continue;
      }

      while (run > 15) {
        Symbol(0xF0);
        run -= 16;
      }

      if (v == -0x8000) {
        // The value no sixteen-bit category holds: symbol 0x10 and the run in four raw bits.
        Symbol(0x10);
        writer?.WriteBits(run, 4);
      } else {
        var magnitude = Math.Abs(v);
        var size = 32 - int.LeadingZeroCount(magnitude);
        Symbol((run << 4) | size);
        writer?.WriteBits(v < 0 ? v - 1 : v, size);
      }

      run = 0;
    }

    if (run > 0)
      Symbol(0x00);
  }

  /// <summary>Inserts the boxes as APP11 segments right after the legacy codestream's APP0 (or SOI).</summary>
  private static byte[] _Splice(byte[] legacy, List<(uint Type, byte[] Payload)> boxes) {
    var insertAt = 2;
    if (legacy.Length > 6 && legacy[2] == 0xFF && legacy[3] == 0xE0)
      insertAt = 4 + ((legacy[4] << 8) | legacy[5]);

    var ms = new MemoryStream();
    ms.Write(legacy.AsSpan(0, insertAt));
    foreach (var (type, payload) in boxes)
      _WriteBox(ms, type, payload);
    ms.Write(legacy.AsSpan(insertAt));
    return ms.ToArray();
  }

  /// <summary>Writes one box as one or more APP11 segments, Z counting from one.</summary>
  private static void _WriteBox(MemoryStream ms, uint type, byte[] payload) {
    const int overhead = 2 + 2 + 2 + 4 + 4 + 4;
    const int maxChunk = 0xFFFF - overhead;
    var lbox = (uint)(payload.Length + 8);
    var z = 1u;
    var offset = 0;
    Span<byte> header = stackalloc byte[20];
    do {
      var chunk = Math.Min(maxChunk, payload.Length - offset);
      header[0] = 0xFF;
      header[1] = JpegXtBoxes.App11;
      BinaryPrimitives.WriteUInt16BigEndian(header[2..], (ushort)(overhead + chunk));
      header[4] = (byte)'J';
      header[5] = (byte)'P';
      BinaryPrimitives.WriteUInt16BigEndian(header[6..], 1);
      BinaryPrimitives.WriteUInt32BigEndian(header[8..], z++);
      BinaryPrimitives.WriteUInt32BigEndian(header[12..], lbox);
      BinaryPrimitives.WriteUInt32BigEndian(header[16..], type);
      ms.Write(header);
      ms.Write(payload.AsSpan(offset, chunk));
      offset += chunk;
    } while (offset < payload.Length);
  }
}
