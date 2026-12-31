using System;
using System.Buffers.Binary;
using FileFormat.Core;

namespace FileFormat.Codecs.Apv;

/// <summary>
/// Converts between 4:4:4:4 APV pictures and sixteen-bit RGBA, the one layout this package has no
/// planar YUV-with-alpha format for.
/// </summary>
/// <remarks>
/// The other chroma formats are handed out as planar YUV exactly as decoded and need nothing here.
/// For 4:4:4:4 the colour components go through the matrix the frame header names — ITU-T H.273
/// <c>matrix_coefficients</c> 1 (BT.709, also used for 2, unspecified), 5 and 6 (BT.601), 9 and 10
/// (BT.2020) or 0 (identity, the components are G, B and R) — in the range <c>full_range_flag</c>
/// states, and the fourth component is the alpha channel, widened to sixteen bits by bit replication.
/// This is a display step: the exact decoded samples are what <see cref="ApvPicture"/> holds.
/// </remarks>
internal static class ApvColour {

  internal static (double Kr, double Kb) Coefficients(int matrixCoefficients) => matrixCoefficients switch {
    5 or 6 => (0.299, 0.114),
    9 or 10 => (0.2627, 0.0593),
    _ => (0.2126, 0.0722),
  };

  /// <summary>
  /// The H.273 code points of a colour description, the inverse of <see cref="RawImageColorInfo.FromCodePoints"/>;
  /// 2, unspecified, for what is not stated or has no code point.
  /// </summary>
  internal static (int Primaries, int Transfer, int Matrix) CodePoints(RawImageColorInfo colour) => (
    colour.Primaries switch {
      RawColorPrimaries.Bt709 => 1,
      RawColorPrimaries.Bt470M => 4,
      RawColorPrimaries.Bt470Bg => 5,
      RawColorPrimaries.Smpte170M => 6,
      RawColorPrimaries.Smpte240M => 7,
      RawColorPrimaries.Film => 8,
      RawColorPrimaries.Bt2020 => 9,
      RawColorPrimaries.DciP3 => 11,
      RawColorPrimaries.DisplayP3 => 12,
      _ => 2,
    },
    colour.Transfer switch {
      RawTransferCharacteristic.Bt709 => 1,
      RawTransferCharacteristic.Gamma22 => 4,
      RawTransferCharacteristic.Gamma28 => 5,
      RawTransferCharacteristic.Smpte240M => 7,
      RawTransferCharacteristic.Linear => 8,
      RawTransferCharacteristic.Log100 => 9,
      RawTransferCharacteristic.Log316 => 10,
      RawTransferCharacteristic.Iec61966_2_4 => 11,
      RawTransferCharacteristic.Bt1361 => 12,
      RawTransferCharacteristic.Srgb => 13,
      RawTransferCharacteristic.Smpte2084 => 16,
      RawTransferCharacteristic.Smpte428 => 17,
      RawTransferCharacteristic.HybridLogGamma => 18,
      _ => 2,
    },
    colour.Matrix switch {
      RawMatrixCoefficients.Identity => 0,
      RawMatrixCoefficients.Bt709 => 1,
      RawMatrixCoefficients.Fcc => 4,
      RawMatrixCoefficients.Bt601 => 6,
      RawMatrixCoefficients.Smpte240M => 7,
      RawMatrixCoefficients.YCgCo => 8,
      RawMatrixCoefficients.Bt2020NonConstantLuminance => 9,
      RawMatrixCoefficients.Bt2020ConstantLuminance => 10,
      _ => 2,
    });

  /// <summary>Widens a sample of <paramref name="bitDepth"/> bits to sixteen by bit replication.</summary>
  internal static ushort Widen(int sample, int bitDepth)
    => (ushort)(bitDepth == 16 ? sample : (sample << (16 - bitDepth)) | (sample >> (2 * bitDepth - 16)));

  /// <summary>4:4:4:4 planes to sixteen-bit big-endian RGBA (<c>PixelFormat.Rgba64</c>).</summary>
  internal static byte[] ToRgba64(ApvPicture picture, int matrixCoefficients, bool fullRange) {
    var width = picture.Width;
    var height = picture.Height;
    var bitDepth = picture.BitDepth;
    var stride = picture.Stride(0);
    var maximum = (1 << bitDepth) - 1;
    var (kr, kb) = Coefficients(matrixCoefficients);
    var kg = 1 - kr - kb;
    var scale = 1 << (bitDepth - 8);
    var output = new byte[(long)width * height * 8];

    for (var y = 0; y < height; ++y)
      for (var x = 0; x < width; ++x) {
        var i = y * stride + x;
        int luma = picture.Planes[0][i], cb = picture.Planes[1][i], cr = picture.Planes[2][i];
        double r, g, b;
        if (matrixCoefficients == 0) {
          g = _Normalise(luma, fullRange, maximum, scale);
          b = _Normalise(cb, fullRange, maximum, scale);
          r = _Normalise(cr, fullRange, maximum, scale);
        } else {
          var yy = _Normalise(luma, fullRange, maximum, scale);
          var pb = fullRange ? (cb - (maximum + 1) / 2.0) / maximum : (cb - 128.0 * scale) / (224.0 * scale);
          var pr = fullRange ? (cr - (maximum + 1) / 2.0) / maximum : (cr - 128.0 * scale) / (224.0 * scale);
          r = yy + 2 * (1 - kr) * pr;
          b = yy + 2 * (1 - kb) * pb;
          g = (yy - kr * r - kb * b) / kg;
        }

        var at = ((long)y * width + x) * 8;
        BinaryPrimitives.WriteUInt16BigEndian(output.AsSpan((int)at), _To16(r));
        BinaryPrimitives.WriteUInt16BigEndian(output.AsSpan((int)at + 2), _To16(g));
        BinaryPrimitives.WriteUInt16BigEndian(output.AsSpan((int)at + 4), _To16(b));
        BinaryPrimitives.WriteUInt16BigEndian(output.AsSpan((int)at + 6), Widen(picture.Planes[3][i], bitDepth));
      }

    return output;
  }

  /// <summary>
  /// Sixteen-bit big-endian RGBA into the visible area of a 4:4:4:4 picture, through BT.709 in the
  /// limited range — what the encoder declares in the frame header whenever it converts.
  /// </summary>
  internal static void FromRgba64(ReadOnlySpan<byte> rgba, ApvPicture picture) {
    var bitDepth = picture.BitDepth;
    var stride = picture.Stride(0);
    var maximum = (1 << bitDepth) - 1;
    var (kr, kb) = Coefficients(1);
    var kg = 1 - kr - kb;
    var scale = 1 << (bitDepth - 8);

    for (var y = 0; y < picture.Height; ++y)
      for (var x = 0; x < picture.Width; ++x) {
        var at = (y * picture.Width + x) * 8;
        var r = BinaryPrimitives.ReadUInt16BigEndian(rgba[at..]) / 65535.0;
        var g = BinaryPrimitives.ReadUInt16BigEndian(rgba[(at + 2)..]) / 65535.0;
        var b = BinaryPrimitives.ReadUInt16BigEndian(rgba[(at + 4)..]) / 65535.0;
        var a = BinaryPrimitives.ReadUInt16BigEndian(rgba[(at + 6)..]);
        var luma = kr * r + kg * g + kb * b;
        var pb = (b - luma) / (2 * (1 - kb));
        var pr = (r - luma) / (2 * (1 - kr));
        var i = y * stride + x;
        picture.Planes[0][i] = (ushort)Math.Clamp((int)Math.Round((16 + 219 * luma) * scale), 0, maximum);
        picture.Planes[1][i] = (ushort)Math.Clamp((int)Math.Round((128 + 224 * pb) * scale), 0, maximum);
        picture.Planes[2][i] = (ushort)Math.Clamp((int)Math.Round((128 + 224 * pr) * scale), 0, maximum);
        picture.Planes[3][i] = (ushort)(a >> (16 - bitDepth));
      }
  }

  private static double _Normalise(int sample, bool fullRange, int maximum, int scale)
    => fullRange ? sample / (double)maximum : (sample - 16.0 * scale) / (219.0 * scale);

  private static ushort _To16(double value) => (ushort)Math.Clamp((int)Math.Round(value * 65535), 0, 65535);
}
