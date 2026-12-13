using System;
using System.Buffers.Binary;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Codecs.Redcode;

/// <summary>Reconstructs the published sixteen-bit, four-neighbour RED green-average-subtraction embodiment.</summary>
/// <remarks>
/// US20190124302A1, figures 17–21 and the GAS Calculation and De-GAS sections describe the
/// arithmetic, not a REDCODE packet syntax. These methods take named, already decompressed planes;
/// their order here does not imply a codestream order. The result remains in the GAS input domain
/// until a caller supplies the appropriate inverse pre-emphasis curve. See redcode-raw.md.
/// </remarks>
internal static class RedcodeBayerReconstruction {

  private const int _CODE_RANGE = 1 << 16;

  /// <summary>Restores an RGGB mosaic, without assuming that its samples are linear.</summary>
  internal static ushort[] Reconstruct(
    int width, int height,
    ReadOnlySpan<ushort> redResidual, ReadOnlySpan<ushort> green1,
    ReadOnlySpan<ushort> green2Residual, ReadOnlySpan<ushort> blueResidual
  ) {
    var count = _ValidateGeometry(width, height);
    var cells = count / 4;
    if (redResidual.Length != cells || green1.Length != cells || green2Residual.Length != cells || blueResidual.Length != cells)
      throw new InvalidDataException($"Each REDCODE reconstruction plane must contain exactly {cells} samples.");

    var mosaic = new ushort[count];

    // Populate every reference green before predicting any of the other sites.
    for (var y = 0; y < height; y += 2)
      for (var x = 0; x < width; x += 2)
        mosaic[y * width + x + 1] = green1[(y / 2) * (width / 2) + x / 2];

    for (var y = 1; y < height; y += 2)
      for (var x = 0; x < width; x += 2) {
        var average = (
          _Sample(mosaic, width, height, x - 1, y - 1) +
          _Sample(mosaic, width, height, x + 1, y - 1) +
          _Sample(mosaic, width, height, x - 1, y + 1) +
          _Sample(mosaic, width, height, x + 1, y + 1)
        ) >> 2;
        mosaic[y * width + x] = _Restore(green2Residual[(y / 2) * (width / 2) + x / 2], average);
      }

    // R/B both predict from the restored green raster, never from another residual.
    for (var y = 0; y < height; ++y)
      for (var x = y & 1; x < width; x += 2) {
        var average = (
          _Sample(mosaic, width, height, x - 1, y) +
          _Sample(mosaic, width, height, x + 1, y) +
          _Sample(mosaic, width, height, x, y - 1) +
          _Sample(mosaic, width, height, x, y + 1)
        ) >> 2;
        var cell = (y / 2) * (width / 2) + x / 2;
        var residual = (y & 1) == 0 ? redResidual[cell] : blueResidual[cell];
        mosaic[y * width + x] = _Restore(residual, average);
      }

    return mosaic;
  }

  /// <summary>Applies an explicit inverse pre-emphasis lookup and preserves the linear CFA samples.</summary>
  internal static RawImage ToLinearCfa(
    int width, int height, ReadOnlySpan<ushort> mosaic, ReadOnlySpan<ushort> inverseCurve, int precision
  ) {
    if (precision is not (12 or 16))
      throw new NotSupportedException($"REDCODE linear CFA reconstruction does not support {precision}-bit output; use 12 or 16.");

    var count = _ValidateGeometry(width, height);
    if ((long)count * sizeof(ushort) > Array.MaxLength)
      throw new InvalidDataException("The linear CFA raster exceeds the managed byte array limit.");
    if (mosaic.Length != count)
      throw new InvalidDataException($"The REDCODE mosaic must contain exactly {count} samples.");
    if (inverseCurve.Length != _CODE_RANGE)
      throw new InvalidDataException("REDCODE linear reconstruction requires a complete 65536-entry inverse pre-emphasis curve.");

    var maximum = (1 << precision) - 1;
    foreach (var value in inverseCurve)
      if (value > maximum)
        throw new InvalidDataException($"An inverse pre-emphasis value exceeds the {precision}-bit linear sample range.");

    var output = new byte[count * sizeof(ushort)];
    for (var i = 0; i < count; ++i)
      BinaryPrimitives.WriteUInt16LittleEndian(output.AsSpan(i * sizeof(ushort), sizeof(ushort)), inverseCurve[mosaic[i]]);

    return new() {
      Width = width,
      Height = height,
      Format = PixelFormat.Cfa16,
      PixelData = output,
      CfaInfo = new(RawCfaPattern.Rggb, precision),
    };
  }

  private static int _ValidateGeometry(int width, int height) {
    if (width <= 0 || height <= 0 || (width & 1) != 0 || (height & 1) != 0)
      throw new InvalidDataException($"REDCODE Bayer reconstruction requires positive, even dimensions; got {width}x{height}.");

    var count = (long)width * height;
    if (count > Array.MaxLength)
      throw new InvalidDataException("The REDCODE Bayer raster exceeds the managed array length limit.");

    return (int)count;
  }

  private static ushort _Restore(ushort residual, int predictor)
    => (ushort)Math.Clamp(2 * residual + predictor - _CODE_RANGE, 0, ushort.MaxValue);

  private static int _Sample(ReadOnlySpan<ushort> mosaic, int width, int height, int x, int y)
    => mosaic[_Mirror(y, height) * width + _Mirror(x, width)];

  // Only immediate neighbours are requested. Reflection preserves the CFA parity, unlike clamping.
  private static int _Mirror(int coordinate, int length)
    => coordinate < 0 ? 1 : coordinate == length ? length - 2 : coordinate;
}
