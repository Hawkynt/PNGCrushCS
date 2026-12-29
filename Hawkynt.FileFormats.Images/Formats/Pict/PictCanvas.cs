using System;
using System.IO;

namespace FileFormat.Pict;

/// <summary>What the commands of a picture draw on: white to begin with, as paper is.</summary>
internal sealed class PictCanvas(QuickDrawRect frame) {

  /// <summary>Frames above this many pixels are only taken where the picture fills a good part of them.</summary>
  private const int _USUAL_PIXELS = 1 << 24;

  private const int _MODE_COPY = 0, _MODE_OR = 1, _MODE_TRANSPARENT = 36, _MODE_DITHER = 64;

  /// <summary>What all commands of a picture may draw; one of a few bytes can cover the whole frame.</summary>
  private const long _MOST_DRAWN = 1L << 28;

  private long _drawn;
  private byte[]? _pixels;
  private PictRaster? _only;

  /// <summary>Whether something was drawn.</summary>
  public bool IsUsed => this._pixels != null || this._only != null;

  /// <summary>Draws a raster; false where the way it is to be mixed with what is there is not known here.</summary>
  public bool Draw(PictRaster raster, QuickDrawRect from, QuickDrawRect to, int mode, QuickDrawRegion? clip, QuickDrawRegion? mask, int background) {
    mode &= ~_MODE_DITHER;
    if (mode is not (_MODE_COPY or _MODE_OR or _MODE_TRANSPARENT))
      return false;

    var area = to.Intersect(frame);
    if (from.IsEmpty || area.IsEmpty)
      return true;

    if (clip?.Covers(area) == true)
      clip = null;
    if (mask?.Covers(area) == true)
      mask = null;

    // The usual picture is one raster and nothing else, which keeps its colour table.
    if (!this.IsUsed && mode == _MODE_COPY && clip == null && mask == null && to == frame && from == raster.Bounds && from.Width == to.Width && from.Height == to.Height) {
      this._only = raster;
      return true;
    }

    if ((this._drawn += (long)area.Width * area.Height) > Math.Max(_MOST_DRAWN, 16L * raster.Bounds.Width * raster.Bounds.Height))
      throw new InvalidDataException($"The commands of a PICT draw more than {_MOST_DRAWN} pixels.");

    var target = this._Pixels((long)raster.Bounds.Width * raster.Bounds.Height);
    var clipped = new bool[area.Width];
    var masked = new bool[area.Width];
    for (var y = area.Top; y < area.Bottom; ++y) {
      clip?.Row(y, area.Left, clipped);
      mask?.Row(y, area.Left, masked);
      var fromY = from.Top + (int)((long)(y - to.Top) * from.Height / to.Height) - raster.Bounds.Top;
      if (fromY < 0 || fromY >= raster.Bounds.Height)
        continue;

      for (var x = area.Left; x < area.Right; ++x) {
        var fromX = from.Left + (int)((long)(x - to.Left) * from.Width / to.Width) - raster.Bounds.Left;
        if (fromX < 0 || fromX >= raster.Bounds.Width || clip != null && !clipped[x - area.Left] || mask != null && !masked[x - area.Left])
          continue;

        var rgb = raster.Color(fromX, fromY);
        if (mode == _MODE_TRANSPARENT && rgb == background)
          continue;

        var at = 3 * ((y - frame.Top) * frame.Width + x - frame.Left);
        if (mode == _MODE_OR)
          rgb &= target[at] << 16 | target[at + 1] << 8 | target[at + 2];

        (target[at], target[at + 1], target[at + 2]) = ((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);
      }
    }

    return true;
  }

  public PictFile ToFile() {
    if (this._only is { Indices: { } indices } raster)
      return new() { Width = frame.Width, Height = frame.Height, BitsPerPixel = 8, PixelData = indices, Palette = raster.Colors };

    return this.IsUsed
      ? new() { Width = frame.Width, Height = frame.Height, BitsPerPixel = 24, PixelData = this._only?.Colors ?? this._Pixels(0) }
      : new() { Width = frame.Width, Height = frame.Height, PixelData = [] };
  }

  private byte[] _Pixels(long drawn) {
    if (this._pixels != null)
      return this._pixels;

    var count = (long)frame.Width * frame.Height;
    if (count > Math.Min(Array.MaxLength / 3, Math.Max(_USUAL_PIXELS, 16 * drawn)))
      throw new InvalidDataException($"A PICT frame of {frame.Width}x{frame.Height} is too large for a raster of {drawn} pixels.");

    this._pixels = new byte[3 * count];
    this._pixels.AsSpan().Fill(byte.MaxValue);
    if (this._only is { } raster) {
      this._only = null;
      for (int i = 0, at = 0; at < this._pixels.Length; ++i, at += 3) {
        var rgb = raster.Color(i % frame.Width, i / frame.Width);
        (this._pixels[at], this._pixels[at + 1], this._pixels[at + 2]) = ((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);
      }
    }

    return this._pixels;
  }
}
