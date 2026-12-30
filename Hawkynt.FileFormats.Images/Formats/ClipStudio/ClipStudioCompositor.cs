using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;

namespace FileFormat.ClipStudio;

/// <summary>Lays the layers of a document over each other.</summary>
/// <remarks>The canvas is cut into squares that are made independently. Colours are multiplied with their opacity in between.</remarks>
internal sealed class ClipStudioCompositor(ClipStudioDocument document) {

  private const int _TileSize = ClipStudioOffscreen.BlockSize;

  private readonly record struct Region(int Left, int Top, int Width, int Height) {
    public int Pixels => this.Width * this.Height;
    public Region Grown(int by) => new(this.Left - by, this.Top - by, this.Width + 2 * by, this.Height + 2 * by);
  }

  /// <summary>What a layer brings into a region.</summary>
  /// <param name="Pixels">Its colours, multiplied with their opacity.</param>
  /// <param name="IncludesGround">Whether what is below is in them already, as with corrections and folders that let through.</param>
  /// <param name="IsMasked">Whether the mask has been applied.</param>
  private sealed record Content(Vector4[] Pixels, bool IncludesGround = false, bool IsMasked = false);

  /// <summary>A layer on which others are clipped.</summary>
  /// <param name="Own">The pixels it has to itself, or null if they are part of the ground.</param>
  /// <param name="Coverage">How much of it shows.</param>
  /// <param name="Mode">How it goes onto the ground in the end.</param>
  private sealed record Base(Vector4[]? Own, float[] Coverage, ClipStudioBlendMode Mode);

  private readonly ConcurrentDictionary<(bool IsMask, long Id), Lazy<ClipStudioOffscreen?>> _offscreens = new();
  private readonly ConcurrentDictionary<ClipStudioPlacement, Lazy<(byte[] Pixels, int Width, int Height)?>> _pictures = new();

  /// <summary>Makes the picture of some layers, the lowest first, as straight red, green, blue and opacity.</summary>
  public byte[] Flatten(IReadOnlyList<ClipStudioLayer> layers) => this._InTiles(region => {
    var result = new Vector4[region.Pixels];
    this._DrawAll(layers, region, result);
    return result;
  });

  /// <summary>Makes the picture of one layer alone.</summary>
  public byte[] Draw(ClipStudioLayer layer) => this._InTiles(region => {
    var clear = new Vector4[region.Pixels];
    return this._Draw(layer, region, clear)?.Pixels ?? clear;
  });

  private byte[] _InTiles(Func<Region, Vector4[]> draw) {
    var result = new byte[4 * document.Width * document.Height];
    var columns = (document.Width + _TileSize - 1) / _TileSize;
    var rows = (document.Height + _TileSize - 1) / _TileSize;
    try {
      Parallel.For(0, columns * rows, i => {
        var (left, top) = (i % columns * _TileSize, i / columns * _TileSize);
        var region = new Region(left, top, Math.Min(_TileSize, document.Width - left), Math.Min(_TileSize, document.Height - top));
        var pixels = draw(region);
        for (var p = 0; p < pixels.Length; ++p) {
          var pixel = pixels[p];
          var alpha = Math.Clamp(pixel.W, 0, 1);
          if (alpha <= 0)
            continue;

          var at = 4 * ((top + p / region.Width) * document.Width + left + p % region.Width);
          result[at] = _ToByte(pixel.X / alpha);
          result[at + 1] = _ToByte(pixel.Y / alpha);
          result[at + 2] = _ToByte(pixel.Z / alpha);
          result[at + 3] = _ToByte(alpha);
        }
      });
    } catch (AggregateException e) when (e.InnerExceptions.OfType<InvalidDataException>().FirstOrDefault() is { } first) {
      throw new InvalidDataException(first.Message, first);
    }

    return result;

    static byte _ToByte(float value) => (byte)Math.Clamp(MathF.Round(value * 255, MidpointRounding.AwayFromZero), 0, 255);
  }

  /// <summary>Draws layers onto a ground. One with those clipped to it comes together first and then goes down as a whole.</summary>
  private void _DrawAll(IReadOnlyList<ClipStudioLayer> layers, Region region, Vector4[] ground) {
    Base? current = null;
    foreach (var layer in layers) {
      if (!layer.IsClipped) {
        _Finish(ground, current);
        current = null;
      }

      // What is clipped to a layer that does not show does not show either.
      if (!layer.IsVisible || layer.IsClipped && current == null)
        continue;
      if (this._Draw(layer, region, layer.IsClipped && current!.Own is { } below ? below : ground) is not { } content)
        continue;

      var coverage = new float[region.Pixels];
      Array.Fill(coverage, layer.Opacity);
      if (layer.IsMasked && !content.IsMasked && this._ReadMask(layer, region) is { } mask)
        for (var i = 0; i < coverage.Length; ++i)
          coverage[i] *= mask[i] / 255f;

      if (!layer.IsClipped) {
        if (!content.IncludesGround) {
          current = new(content.Pixels, coverage, layer.BlendMode);
          continue;
        }

        _Replace(ground, content.Pixels, coverage);
        for (var i = 0; i < coverage.Length; ++i)
          coverage[i] *= content.Pixels[i].W;
        current = new(null, coverage, layer.BlendMode);
        continue;
      }

      var target = current!.Own ?? ground;
      if (current.Own == null)
        for (var i = 0; i < coverage.Length; ++i)
          coverage[i] *= current.Coverage[i];

      if (content.IncludesGround)
        _Replace(target, content.Pixels, coverage);
      else
        _Compose(target, content.Pixels, coverage, layer.BlendMode, keepsOpacity: current.Own != null);
    }

    _Finish(ground, current);

    static void _Finish(Vector4[] ground, Base? done) {
      if (done?.Own is { } pixels)
        _Compose(ground, pixels, done.Coverage, done.Mode, keepsOpacity: false);
    }
  }

  /// <summary>Goes from the ground to its changed copy, as far as the layer shows.</summary>
  private static void _Replace(Vector4[] ground, Vector4[] changed, float[] coverage) {
    for (var i = 0; i < ground.Length; ++i)
      ground[i] += (changed[i] - ground[i]) * coverage[i];
  }

  /// <summary>Lays pixels over others. Where those below keep their opacity, nothing shows beside them.</summary>
  private static void _Compose(Vector4[] ground, Vector4[] pixels, float[] coverage, ClipStudioBlendMode mode, bool keepsOpacity) {
    for (var i = 0; i < ground.Length; ++i) {
      var above = pixels[i];
      if (coverage[i] <= 0 || above.W <= 0)
        continue;

      var below = ground[i];
      var alpha = above.W * coverage[i];
      if (mode == ClipStudioBlendMode.Normal) {
        above *= coverage[i];
        ground[i] = keepsOpacity ? new(_Rgb(above) * below.W + _Rgb(below) * (1 - alpha), below.W) : above + below * (1 - alpha);
        continue;
      }

      var aboveColor = _Rgb(above) / above.W;
      var belowColor = below.W > 0 ? _Rgb(below) / below.W : Vector3.Zero;
      var beside = keepsOpacity ? Vector3.Zero : aboveColor * alpha * (1 - below.W);
      var together = ClipStudioBlending.IsGlow(mode)
        ? ClipStudioBlending.Blend(mode, belowColor, aboveColor * alpha) * below.W
        : ClipStudioBlending.Blend(mode, belowColor, aboveColor) * alpha * below.W + _Rgb(below) * (1 - alpha);
      ground[i] = new(beside + together, keepsOpacity ? below.W : alpha + below.W * (1 - alpha));
    }
  }

  private static Vector3 _Rgb(Vector4 pixel) => new(pixel.X, pixel.Y, pixel.Z);

  /// <summary>Makes what a layer shows, without its opacity, mask and blend mode, or null if that is nothing.</summary>
  private Content? _Draw(ClipStudioLayer layer, Region region, Vector4[] ground) {
    if (layer.IsSkipped)
      return null;

    switch (layer.Kind) {
      case ClipStudioLayerKind.StoryInfo:
        return null;

      case ClipStudioLayerKind.Folder or ClipStudioLayerKind.FrameFolder: {
        var letsThrough = layer.BlendMode == ClipStudioBlendMode.PassThrough;
        var pixels = letsThrough ? (Vector4[])ground.Clone() : new Vector4[region.Pixels];
        this._DrawAll(layer.Children, region, pixels);
        return new(pixels, IncludesGround: letsThrough);
      }

      // The stored pixels of the paper are not its colour.
      case ClipStudioLayerKind.Paper: {
        var (r, g, b) = layer.Tint?.Main ?? (255, 255, 255);
        var pixels = new Vector4[region.Pixels];
        Array.Fill(pixels, new(r / 255f, g / 255f, b / 255f, 1));
        return new(pixels);
      }

      case ClipStudioLayerKind.Correction when layer.Correction is { } correction: {
        var pixels = (Vector4[])ground.Clone();
        for (var i = 0; i < pixels.Length; ++i)
          if (pixels[i].W is > 0 and var alpha)
            pixels[i] = new(correction.Apply(_Rgb(pixels[i]) / alpha * 255) / 255 * alpha, alpha);
        return new(pixels, IncludesGround: true);
      }

      case ClipStudioLayerKind.Correction:
        return null;
    }

    // A line around the layer depends on what is near the region, and follows the mask.
    var border = layer.Border;
    var wide = border == null ? region : region.Grown(border.Reach);
    if (this._ReadColors(layer, wide) is not { } colors)
      return null;

    layer.Tint?.Apply(colors);
    if (border == null)
      return new(_Multiply(colors));

    if (layer.IsMasked && this._ReadMask(layer, wide) is { } mask)
      for (var i = 0; i < mask.Length; ++i)
        colors[4 * i + 3] = (byte)((colors[4 * i + 3] * mask[i] + 127) / 255);

    return new(_Multiply(border.Draw(colors, wide.Width, wide.Height)), IsMasked: true);
  }

  private static Vector4[] _Multiply(byte[] colors) {
    var result = new Vector4[colors.Length / 4];
    for (int i = 0, at = 0; i < result.Length; ++i, at += 4) {
      var alpha = colors[at + 3] / 255f;
      result[i] = new(colors[at] / 255f * alpha, colors[at + 1] / 255f * alpha, colors[at + 2] / 255f * alpha, alpha);
    }

    return result;
  }

  /// <summary>Reads or makes the straight colours of a layer that has some, or gives null where it is clear.</summary>
  private byte[]? _ReadColors(ClipStudioLayer layer, Region region) {
    if (layer.Gradient is { } gradient)
      return gradient.Draw(layer.Offset, region.Left, region.Top, region.Width, region.Height);

    var result = new byte[4 * region.Pixels];
    if (this._Offscreen(false, layer.Pixels, document.ReadPixels) is { } pixels) {
      var (left, top) = (region.Left - layer.PixelOrigin.X, region.Top - layer.PixelOrigin.Y);
      if (pixels.IsClear(left, top, region.Width, region.Height))
        return null;

      pixels.Read(left, top, region.Width, region.Height, result);
      return result;
    }

    if (layer.Placement is { } placement) {
      var (left, top) = (region.Left - layer.Offset.X, region.Top - layer.Offset.Y);
      return placement.Touches(left, top, region.Width, region.Height) && this._Picture(placement) is { } picture
        ? placement.Draw(picture.Pixels, picture.Width, picture.Height, left, top, region.Width, region.Height)
        : null;
    }

    var isEmpty = true;
    foreach (var block in layer.TextBlocks.Where(static t => t is { IsInBalloon: false, Picture: not 0 }).DistinctBy(static t => t.Picture)) {
      var (left, top) = (region.Left - layer.Offset.X - block.Left, region.Top - layer.Offset.Y - block.Top);
      if (this._Text(block.Picture) is not { } text || text.IsClear(left, top, region.Width, region.Height))
        continue;

      var part = new byte[result.Length];
      text.Read(left, top, region.Width, region.Height, part);
      if (isEmpty)
        result = part;
      else
        _LayOver(result, part);
      isEmpty = false;
    }

    return isEmpty ? null : result;
  }

  private static void _LayOver(byte[] below, byte[] above) {
    for (var i = 0; i < below.Length; i += 4) {
      var (a, b) = (above[i + 3] / 255f, below[i + 3] / 255f);
      if (a <= 0)
        continue;

      var alpha = a + b * (1 - a);
      for (var c = 0; c < 3; ++c)
        below[i + c] = (byte)Math.Clamp(MathF.Round((above[i + c] * a + below[i + c] * b * (1 - a)) / alpha, MidpointRounding.AwayFromZero), 0, 255);
      below[i + 3] = (byte)Math.Clamp(MathF.Round(alpha * 255, MidpointRounding.AwayFromZero), 0, 255);
    }
  }

  private byte[]? _ReadMask(ClipStudioLayer layer, Region region)
    => this._Offscreen(true, layer.Mask, document.ReadMask)?.ReadMask(region.Left - layer.MaskOrigin.X, region.Top - layer.MaskOrigin.Y, region.Width, region.Height);

  private ClipStudioOffscreen? _Text(long id) => this._Offscreen(false, -id, _ => document.ReadOffscreen(id) is { IsStored: true } result ? result : null);

  /// <summary>Keeps what was read for the next square. Pictures of texts have their numbers below zero, as they are counted apart.</summary>
  private ClipStudioOffscreen? _Offscreen(bool isMask, long id, Func<long, ClipStudioOffscreen?> read)
    => id == 0 ? null : this._offscreens.GetOrAdd((isMask, id), key => new(() => read(key.Id))).Value;

  /// <summary>Unpacks a picture that was put into the document, in the size that suits how large it is shown.</summary>
  private (byte[] Pixels, int Width, int Height)? _Picture(ClipStudioPlacement placement) => this._pictures.GetOrAdd(placement, key => new(() => {
    if (document.ReadPixels(key.Picture, Math.Min(key.Scale, 1)) is not { } source)
      return null;
    if (!ClipStudioDocument.IsPlausible(source.Width, source.Height, source.StoredBytes))
      throw new InvalidDataException($"A picture of {source.Width} by {source.Height} pixels does not come in {source.StoredBytes} bytes.");

    var pixels = new byte[4 * source.Width * source.Height];
    source.Read(0, 0, source.Width, source.Height, pixels);
    return (pixels, source.Width, source.Height);
  })).Value;
}
