using System;
using System.Collections.Generic;
using System.Text;

namespace FileFormat.Fuif.Codec;

/// <summary>
/// A lossless FUIF encoder simpler than the reference one: YCoCg for colour, then each channel on
/// its own with the predictor that fits it best and a single MANIAC context (no tree learning, no
/// squeeze, so no progressive previews). The output is ordinary FUIF that the reference decodes.
/// </summary>
/// <remarks>Bitstream layout converted from FUIF's encoding/encoding.cpp (Jon Sneyers; MIT).</remarks>
internal static class FuifEncoder {

  private static readonly int[] _Predictors = [2, 1, 3, 4, 5, 6];

  public static void WriteVarint(List<byte> output, int number) {
    Span<byte> buffer = stackalloc byte[5];
    var n = 0;
    var value = (uint)number;
    do {
      buffer[n++] = (byte)(value & 127);
      value >>= 7;
    } while (value != 0);

    for (var i = n - 1; i >= 0; --i)
      output.Add((byte)(buffer[i] | (i > 0 ? 128 : 0)));
  }

  /// <param name="planes">Channels in order grey, or R, G, B, then alpha; values 0..2^bitDepth-1.</param>
  public static byte[] Encode(short[][] planes, int width, int height, int bitDepth) {
    var image = new FuifImage(width, height, (1 << bitDepth) - 1, planes.Length, 0);
    for (var i = 0; i < planes.Length; ++i)
      image.Channels[i].Data = planes[i];

    if (planes.Length >= 3)
      FuifTransforms.ForwardYCoCg(image);

    foreach (var ch in image.Channels) {
      ch.ActualMinMax();
      ch.SetZero();
    }

    var output = new List<byte>();
    output.AddRange(Encoding.ASCII.GetBytes("FUIF"));
    WriteVarint(output, planes.Length + '0');
    WriteVarint(output, bitDepth + '&');
    WriteVarint(output, width - 1);
    WriteVarint(output, height - 1);
    WriteVarint(output, 0); // colour model: RGB, sRGB
    WriteVarint(output, 0); // no back-referencing properties

    var body = new List<byte>();
    WriteVarint(body, image.Transforms.Count);
    foreach (var t in image.Transforms)
      WriteVarint(body, t.Id);

    foreach (var ch in image.Channels)
      _EncodeChannel(body, ch);

    // Every preview truncation point is the end: without squeezing there are no previews.
    WriteVarint(output, body.Count);
    for (var s = 1; s < 5; ++s)
      WriteVarint(output, 0);

    output.AddRange(body);
    return [.. output];
  }

  private static void _EncodeChannel(List<byte> output, FuifChannel ch) {
    var predictor = _BestPredictor(ch);
    WriteVarint(output, (predictor << 1) | 1);
    if (ch.MinValue <= 0)
      WriteVarint(output, 1 - ch.MinValue);
    else {
      WriteVarint(output, 0);
      WriteVarint(output, ch.MinValue);
    }

    WriteVarint(output, ch.MaxValue - ch.MinValue);
    if (ch.MinValue == 0 && ch.MaxValue == 0)
      return;

    WriteVarint(output, 1); // quantization factor
    if (ch.MinValue == ch.MaxValue)
      return;

    var rac = new FuifRangeEncoder(output);
    FuifManiac.WriteSingleLeafTree(rac, FuifManiac.NonReferenceProperties);
    var ctx = new FuifSymbolChances(2048);
    var properties = new int[FuifManiac.NonReferenceProperties];
    for (var y = 0; y < ch.Height; ++y)
      for (var x = 0; x < ch.Width; ++x) {
        var guess = FuifManiac.Predict(properties, ch, x, y, predictor, 0);
        FuifSymbolCoder.Write(rac, FuifManiac.PixelTable, ctx, ch.MinValue - guess, ch.MaxValue - guess, ch.Data[y * ch.Width + x] - guess);
      }

    rac.Flush();
  }

  /// <summary>The predictor with the smallest total residual, which tracks the coded size closely enough.</summary>
  private static int _BestPredictor(FuifChannel ch) {
    if (ch.MinValue == ch.MaxValue)
      return 2;

    var properties = new int[FuifManiac.NonReferenceProperties];
    var best = 2;
    var bestCost = long.MaxValue;
    foreach (var predictor in _Predictors) {
      long cost = 0;
      for (var y = 0; y < ch.Height && cost < bestCost; ++y)
        for (var x = 0; x < ch.Width; ++x) {
          var residual = ch.Data[y * ch.Width + x] - FuifManiac.Predict(properties, ch, x, y, predictor, 0);
          cost += residual < 0 ? -residual : residual;
        }

      if (cost < bestCost) {
        bestCost = cost;
        best = predictor;
      }
    }

    return best;
  }
}
