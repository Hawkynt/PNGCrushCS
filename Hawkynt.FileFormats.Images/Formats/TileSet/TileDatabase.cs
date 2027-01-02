using System;
using System.Buffers.Binary;
using FileFormat.Core;

namespace FileFormat.TileSet;

/// <summary>What both kinds of tile sets check.</summary>
internal static class TileDatabase {

  private const int _APPLICATION_ID = 68;

  /// <summary>The application's number of an SQLite database, or <c>null</c> where the bytes are no start of one.</summary>
  public static uint? ApplicationIdOf(ReadOnlySpan<byte> header)
    => header.Length >= _APPLICATION_ID + sizeof(uint) && header.StartsWith("SQLite format 3\0"u8) ? BinaryPrimitives.ReadUInt32BigEndian(header[_APPLICATION_ID..]) : null;

  public static void CheckPicture(RawImage image) {
    ArgumentNullException.ThrowIfNull(image);
    if (image.Width <= 0 || image.Height <= 0 || !image.HasEnoughPixelData)
      throw new ArgumentException($"A picture of {image.Width} by {image.Height} pixels cannot be written, or its pixels are missing.", nameof(image));
    if ((long)image.Width * image.Height > TileLevel.MaximumPixels)
      throw new ArgumentException($"A picture of {image.Width} by {image.Height} pixels is more than is drawn of a level at once.", nameof(image));
  }

  public static void CheckArea(TileLevel level, long left, long top, int width, int height) {
    ArgumentNullException.ThrowIfNull(level);
    ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
    ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);
    if ((long)width * height > TileLevel.MaximumPixels || left < 0 || top < 0 || left > 1L << 52 || top > 1L << 52)
      throw new ArgumentOutOfRangeException(nameof(width), $"An area of {width} by {height} pixels at {left}, {top} cannot be drawn.");
  }
}
