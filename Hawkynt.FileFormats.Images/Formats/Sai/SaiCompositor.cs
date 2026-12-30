using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;

namespace FileFormat.Sai;

/// <summary>Makes pictures of the layers of a document, square by square.</summary>
internal sealed class SaiCompositor(SaiDocument document) {

  private const int _Cell = 256;

  /// <summary>The largest value of 14 bits, without its lower six.</summary>
  private const float _Scale = 16383 / 64f;

  /// <summary>Half a step of the 14 bits, against the errors of the floating point numbers.</summary>
  private const float _Tolerance = 1 / 128f;

  private readonly ConcurrentDictionary<SaiLayer, SaiTiles> _tiles = new();

  /// <summary>Whether a layer takes part in the picture in a way that is not known.</summary>
  public static bool IsUndrawn(SaiLayer layer)
    => layer.Kind is not (SaiLayerKind.Raster or SaiLayerKind.Set) || !SaiBlending.IsKnown(layer.BlendMode) || layer.Mask != null || layer.Texture != null || layer.HasFringe;

  /// <summary>The picture of one layer alone, without its opacity and blend mode.</summary>
  public byte[] Draw(SaiLayer layer) => this._Paint((pixels, x, y, width, height) => {
    if (layer.Kind == SaiLayerKind.Raster)
      _ = this._TilesOf(layer).TryRead(x, y, width, height, pixels);
    else
      this._Lay(layer.Children, pixels, x, y, width, height);
  });

  /// <summary>Lays layers over each other on a clear ground.</summary>
  public byte[] Flatten(IReadOnlyList<SaiLayer> layers, Vector4 ground = default) => this._Paint((pixels, x, y, width, height) => {
    pixels.AsSpan().Fill(ground);
    this._Lay(layers, pixels, x, y, width, height);
  });

  private SaiTiles _TilesOf(SaiLayer layer) => this._tiles.GetOrAdd(layer, static layer => new(layer));

  private byte[] _Paint(Action<Vector4[], int, int, int, int> paint) {
    var result = new byte[document.Width * document.Height * 4];
    var columns = (document.Width + _Cell - 1) / _Cell;
    var rows = (document.Height + _Cell - 1) / _Cell;
    try {
      Parallel.For(0, columns * rows, cell => {
        var (left, top) = (cell % columns * _Cell, cell / columns * _Cell);
        var (width, height) = (Math.Min(_Cell, document.Width - left), Math.Min(_Cell, document.Height - top));
        var pixels = new Vector4[width * height];
        paint(pixels, left, top, width, height);
        for (var y = 0; y < height; ++y)
          for (var x = 0; x < width; ++x)
            _Put(pixels[y * width + x], result.AsSpan(((top + y) * document.Width + left + x) * 4, 4));
      });
    } catch (AggregateException failures) when (failures.InnerExceptions.Count > 0) {
      throw failures.InnerExceptions[0];
    }

    return result;
  }

  /// <summary>Takes the upper 8 of the 14 bits, as the application does when it exports a picture.</summary>
  private static void _Put(Vector4 pixel, Span<byte> target) {
    var opacity = (byte)(pixel.W * _Scale + _Tolerance);
    if (opacity == 0)
      return;

    var colour = Vector4.Clamp(pixel / pixel.W, Vector4.Zero, Vector4.One) * _Scale + new Vector4(_Tolerance);
    (target[0], target[1], target[2], target[3]) = ((byte)colour.X, (byte)colour.Y, (byte)colour.Z, opacity);
  }

  private void _Lay(IReadOnlyList<SaiLayer> layers, Vector4[] pixels, int x, int y, int width, int height) {
    for (var i = layers.Count - 1; i >= 0; --i) {
      // The clipped layers above one belong to it.
      var last = i;
      while (last > 0 && layers[last - 1].IsClipped)
        --last;

      var layer = layers[i];
      if (layer is { Kind: SaiLayerKind.Set, BlendMode: SaiBlendMode.PassThrough } && last == i && _IsSeen(layer)) {
        this._LayThrough(layer, pixels, x, y, width, height);
      } else if (this._Load(layer, x, y, width, height) is { } own) {
        for (var j = i - 1; j >= last; --j)
          if (this._Load(layers[j], x, y, width, height) is { } clipped)
            for (var p = 0; p < own.Length; ++p)
              own[p] = SaiBlending.MixClipped(layers[j].BlendMode, own[p], clipped[p] * (layers[j].Opacity / 100f));

        for (var p = 0; p < pixels.Length; ++p)
          pixels[p] = SaiBlending.Mix(layer.BlendMode, pixels[p], own[p] * (layer.Opacity / 100f));
      }

      i = last;
    }
  }

  private static bool _IsSeen(SaiLayer layer) => layer is { IsVisible: true, Opacity: > 0 };

  /// <summary>Lays the members of a set over what is below it, and lets that shine through a set that is not opaque.</summary>
  private void _LayThrough(SaiLayer set, Vector4[] pixels, int x, int y, int width, int height) {
    if (set.Opacity >= 100) {
      this._Lay(set.Children, pixels, x, y, width, height);
      return;
    }

    var before = (Vector4[])pixels.Clone();
    this._Lay(set.Children, pixels, x, y, width, height);
    for (var i = 0; i < pixels.Length; ++i)
      pixels[i] = Vector4.Lerp(before[i], pixels[i], set.Opacity / 100f);
  }

  /// <summary>The paint of a layer or set, or null where there is none to see.</summary>
  private Vector4[]? _Load(SaiLayer layer, int x, int y, int width, int height) {
    if (!_IsSeen(layer) || layer.Kind is not (SaiLayerKind.Raster or SaiLayerKind.Set))
      return null;

    var result = new Vector4[width * height];
    if (layer.Kind == SaiLayerKind.Raster)
      return this._TilesOf(layer).TryRead(x, y, width, height, result) ? result : null;

    this._Lay(layer.Children, result, x, y, width, height);
    return result;
  }
}
