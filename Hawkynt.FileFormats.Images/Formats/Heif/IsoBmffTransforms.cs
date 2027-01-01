using System;
using System.Buffers.Binary;
using System.IO;

namespace FileFormat.Heif;

/// <summary>The clean aperture of a <c>clap</c> box (ISO/IEC 14496-12 12.1.4): size and offset as fractions.</summary>
internal readonly record struct CleanAperture(
  uint WidthN,
  uint WidthD,
  uint HeightN,
  uint HeightD,
  int HorizOffN,
  uint HorizOffD,
  int VertOffN,
  uint VertOffD
) {

  /// <summary>The bytes a <c>clap</c> box holds.</summary>
  internal const int PayloadSize = 32;

  /// <summary>Reads the 32 bytes of a <c>clap</c> box.</summary>
  internal static CleanAperture Read(byte[] data) => new(
    BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(0)),
    BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(4)),
    BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(8)),
    BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(12)),
    BinaryPrimitives.ReadInt32BigEndian(data.AsSpan(16)),
    BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(20)),
    BinaryPrimitives.ReadInt32BigEndian(data.AsSpan(24)),
    BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(28))
  );
}

/// <summary>
/// The transformative properties of HEIF and AVIF pictures (ISO/IEC 23008-12 6.5): cropping to a clean
/// aperture, rotation and mirroring, for interleaved pixels of any size. They are applied in that order,
/// which MIAF (ISO/IEC 23000-22) prescribes.
/// </summary>
internal static class IsoBmffTransforms {

  /// <summary>Applies the payloads of a picture's <c>clap</c>, <c>irot</c> and <c>imir</c> boxes, those it has.</summary>
  internal static (byte[] Pixels, int Width, int Height) Apply(
    byte[] pixels,
    int width,
    int height,
    int bytesPerPixel,
    byte[]? clap,
    byte[]? irot,
    byte[]? imir
  ) {
    if (clap is { Length: >= CleanAperture.PayloadSize }
        && TryResolveCleanAperture(CleanAperture.Read(clap), width, height, out var x, out var y, out var cropWidth, out var cropHeight)) {
      pixels = Crop(pixels, width, x, y, cropWidth, cropHeight, bytesPerPixel);
      (width, height) = (cropWidth, cropHeight);
    }

    if (irot is { Length: > 0 })
      pixels = Rotate(pixels, width, height, bytesPerPixel, irot[0], out width, out height);
    if (imir is { Length: > 0 })
      pixels = Mirror(pixels, width, height, bytesPerPixel, (byte)(imir[0] & 1));

    return (pixels, width, height);
  }

  /// <summary>The size a picture has once <see cref="Apply"/> has transformed it.</summary>
  internal static (int Width, int Height) Resize(int width, int height, byte[]? clap, byte[]? irot) {
    if (clap is { Length: >= CleanAperture.PayloadSize }
        && TryResolveCleanAperture(CleanAperture.Read(clap), width, height, out _, out _, out var cropWidth, out var cropHeight))
      (width, height) = (cropWidth, cropHeight);

    return irot is { Length: > 0 } && (irot[0] & 1) != 0 ? (height, width) : (width, height);
  }

  internal static bool TryResolveCleanAperture(
    CleanAperture clap,
    int codedWidth,
    int codedHeight,
    out int cropX,
    out int cropY,
    out int cropWidth,
    out int cropHeight
  ) {
    cropX = cropY = cropWidth = cropHeight = 0;

    if (clap.WidthD == 0 || clap.HeightD == 0 || clap.HorizOffD == 0 || clap.VertOffD == 0)
      return false;
    if (codedWidth <= 0 || codedHeight <= 0)
      return false;

    var cleanWidth = (2L * clap.WidthN + clap.WidthD) / (2L * clap.WidthD);
    var cleanHeight = (2L * clap.HeightN + clap.HeightD) / (2L * clap.HeightD);

    if (cleanWidth <= 0 || cleanHeight <= 0 || cleanWidth > codedWidth || cleanHeight > codedHeight)
      return false;
    if (cleanWidth * cleanHeight * 3 > int.MaxValue)
      return false;

    if (cleanWidth == codedWidth && cleanHeight == codedHeight)
      return false;

    var left = _FloorDiv(
      (codedWidth - cleanWidth) * clap.HorizOffD + 2L * clap.HorizOffN,
      2L * clap.HorizOffD);
    var top = _FloorDiv(
      (codedHeight - cleanHeight) * clap.VertOffD + 2L * clap.VertOffN,
      2L * clap.VertOffD);

    if (left < 0 || top < 0 || left + cleanWidth > codedWidth || top + cleanHeight > codedHeight)
      return false;

    cropX = checked((int)left);
    cropY = checked((int)top);
    cropWidth = checked((int)cleanWidth);
    cropHeight = checked((int)cleanHeight);
    return true;
  }

  internal static byte[] Crop(
    byte[] source,
    int sourceWidth,
    int x,
    int y,
    int width,
    int height,
    int bytesPerPixel
  ) {
    var sourceStride = checked(sourceWidth * bytesPerPixel);
    var targetStride = checked(width * bytesPerPixel);
    var result = new byte[checked(targetStride * height)];

    for (var row = 0; row < height; ++row) {
      var sourceOffset = checked((y + row) * sourceStride + x * bytesPerPixel);
      source.AsSpan(sourceOffset, targetStride).CopyTo(result.AsSpan(row * targetStride, targetStride));
    }

    return result;
  }

  internal static byte[] Rotate(
    byte[] source,
    int width,
    int height,
    int bytesPerPixel,
    byte quarterTurnsCounterClockwise,
    out int resultWidth,
    out int resultHeight
  ) {
    var angle = quarterTurnsCounterClockwise & 3;
    if (angle == 0) {
      resultWidth = width;
      resultHeight = height;
      return source;
    }

    resultWidth = angle is 1 or 3 ? height : width;
    resultHeight = angle is 1 or 3 ? width : height;
    var result = new byte[checked(resultWidth * resultHeight * bytesPerPixel)];

    for (var y = 0; y < height; ++y)
      for (var x = 0; x < width; ++x) {
        int targetX;
        int targetY;
        switch (angle) {
          case 1:
            targetX = y;
            targetY = width - 1 - x;
            break;
          case 2:
            targetX = width - 1 - x;
            targetY = height - 1 - y;
            break;
          default:
            targetX = height - 1 - y;
            targetY = x;
            break;
        }

        var sourceOffset = checked((y * width + x) * bytesPerPixel);
        var targetOffset = checked((targetY * resultWidth + targetX) * bytesPerPixel);
        source.AsSpan(sourceOffset, bytesPerPixel).CopyTo(result.AsSpan(targetOffset, bytesPerPixel));
      }

    return result;
  }

  internal static byte[] Mirror(byte[] source, int width, int height, int bytesPerPixel, byte axis) {
    if (axis > 1)
      throw new InvalidDataException($"HEIF: imir axis {axis} is outside the defined range 0..1.");

    var result = new byte[source.Length];
    var stride = checked(width * bytesPerPixel);

    if (axis == 0) {
      // Horizontal axis: top-to-bottom mirroring.
      for (var y = 0; y < height; ++y)
        source.AsSpan(y * stride, stride).CopyTo(result.AsSpan((height - 1 - y) * stride, stride));
      return result;
    }

    // Vertical axis: left-to-right mirroring.
    for (var y = 0; y < height; ++y)
      for (var x = 0; x < width; ++x) {
        var sourceOffset = checked((y * width + x) * bytesPerPixel);
        var targetOffset = checked((y * width + (width - 1 - x)) * bytesPerPixel);
        source.AsSpan(sourceOffset, bytesPerPixel).CopyTo(result.AsSpan(targetOffset, bytesPerPixel));
      }

    return result;
  }

  private static long _FloorDiv(long numerator, long denominator) {
    var quotient = numerator / denominator;
    var remainder = numerator % denominator;
    if (remainder != 0 && numerator < 0)
      --quotient;
    return quotient;
  }
}
