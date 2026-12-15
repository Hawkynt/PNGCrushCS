using System;

namespace FileFormat.RainbowPainter;

/// <summary>Assembles Rainbow Painter picture bytes from a <see cref="RainbowPainterFile"/>.</summary>
public static class RainbowPainterWriter {

  public static byte[] ToBytes(RainbowPainterFile file) {
    var result = new byte[RainbowPainterFile.ExpectedFileSize];

    result[0] = (byte)(file.LoadAddress & 0xFF);
    result[1] = (byte)(file.LoadAddress >> 8);

    var bitmap = file.BitmapData ?? [];
    var matrix = file.VideoMatrix ?? [];
    var colors = file.ColorRam ?? [];

    bitmap.AsSpan(0, Math.Min(bitmap.Length, RainbowPainterFile.BitmapDataSize))
      .CopyTo(result.AsSpan(RainbowPainterFile.BitmapOffset));
    matrix.AsSpan(0, Math.Min(matrix.Length, RainbowPainterFile.VideoMatrixSize))
      .CopyTo(result.AsSpan(RainbowPainterFile.VideoMatrixOffset));
    colors.AsSpan(0, Math.Min(colors.Length, RainbowPainterFile.ColorRamSize))
      .CopyTo(result.AsSpan(RainbowPainterFile.ColorRamOffset));

    // The file has no byte for the background register; a colour other than black would be lost
    // without a trace and the picture read back differently.
    if (file.BackgroundColor != 0)
      throw new ArgumentException($"Rainbow Painter keeps no background colour, so it can only be black (0), not {file.BackgroundColor}.", nameof(file));

    return result;
  }
}
