using System;
using System.Collections.Generic;
using System.IO;
using FileFormat.Png;

namespace FileFormat.Sng;

/// <summary>Writes Scriptable Network Graphics, so that both this library and <c>sng</c> read them.</summary>
public static class SngWriter {

  /// <summary>Writes the text of a picture.</summary>
  public static byte[] ToBytes(SngFile file) {
    var picture = file.Picture;
    if (picture.PixelData is not { } rows || rows.Length != picture.Height)
      throw new ArgumentException("The picture has no rows, or not as many as its height.", nameof(file));
    if (picture.ColorType == PngColorType.Palette && (picture.Palette == null || picture.PaletteCount < 1))
      throw new ArgumentException("The picture needs a palette.", nameof(file));

    var text = new SngText();
    text.Line("#SNG: Scriptable Network Graphics");
    _WriteHeader(text, picture);
    _WriteChunks(text, picture.ChunksBeforePlte, picture);
    if (picture.ColorType == PngColorType.Palette)
      _WritePalette(text, picture.Palette, picture.PaletteCount);

    if (picture.Transparency is { } transparency)
      _WriteChunks(text, [new("tRNS", transparency)], picture);

    _WriteChunks(text, picture.ChunksBetweenPlteAndIdat, picture);
    _WriteRows(text, picture, rows);
    _WriteChunks(text, picture.ChunksAfterIdat, picture);
    return text.ToArray();
  }

  private static void _WriteHeader(SngText text, PngFile picture) {
    text.Line("IHDR {");
    text.Line($"    width: {picture.Width}; height: {picture.Height}; bitdepth: {picture.BitDepth};");
    text.Line(picture.ColorType switch {
      PngColorType.RGB => "    using color;",
      PngColorType.Palette => "    using color palette;",
      PngColorType.GrayscaleAlpha => "    using grayscale alpha;",
      PngColorType.RGBA => "    using color alpha;",
      _ => "    using grayscale;",
    });
    if (picture.InterlaceMethod == PngInterlaceMethod.Adam7)
      text.Line("    with interlace;");
    text.Line("}");
  }

  private static void _WritePalette(SngText text, ReadOnlySpan<byte> palette, int count) {
    text.Line("PLTE {");
    for (var i = 0; i < count; ++i)
      text.Line($"    ({palette[i * 3],3},{palette[i * 3 + 1],3},{palette[i * 3 + 2],3})  # {i}");
    text.Line("}");
  }

  private static void _WriteChunks(SngText text, IReadOnlyList<PngChunk>? chunks, PngFile picture) {
    if (chunks == null)
      return;

    foreach (var chunk in chunks) {
      if (SngChunkText.TryWrite(text, chunk, picture))
        continue;

      text.Line($"private \"{chunk.Type}\" {{");
      text.Data("    ", chunk.Data);
      text.Line("}");
    }
  }

  private static void _WriteRows(SngText text, PngFile picture, byte[][] rows) {
    var stride = checked((int)(((long)picture.Width * SngRows.SamplesOf(picture.ColorType) * picture.BitDepth + 7) / 8));
    var isPacked = picture.BitDepth < 8;
    var unused = stride * 8 - picture.Width * (long)picture.BitDepth;
    var areDigits = !isPacked && Array.TrueForAll(rows, static row => !row.AsSpan().ContainsAnyExceptInRange((byte)0, (byte)(SngDigits.Count - 1)));
    var pixel = SngRows.SamplesOf(picture.ColorType) * (picture.BitDepth == 16 ? 2 : 1);

    text.Line("IMAGE {");
    if (isPacked)
      text.Line($"    # {8 / picture.BitDepth} pixels in each byte, the first in the highest bits");
    text.Line(areDigits ? "    pixels base64" : "    pixels hex");
    foreach (var source in rows) {
      if (source.Length < stride)
        throw new InvalidDataException($"A row of the picture has {source.Length} bytes instead of {stride}.");

      var row = source.AsSpan(0, stride);
      if (isPacked && unused > 0) {
        row = row.ToArray();
        row[^1] &= (byte)(0xFF << (int)unused);
      }

      if (areDigits)
        text.Digits(row);
      else
        text.Hexadecimal(row, pixel == 1 ? 0 : pixel);
    }

    text.Line("}");
  }
}
