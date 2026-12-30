using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using FileFormat.Core;

namespace FileFormat.Procreate;

/// <summary>Makes pictures of the tiles: of the one layer that has it all, or by laying all layers over each other.</summary>
internal sealed class ProcreateCompositor(ProcreateDocument document, ProcreatePackage package) {

  private readonly int _columns = (document.CanvasWidth + document.TileSize - 1) / document.TileSize;
  private readonly int _rows = (document.CanvasHeight + document.TileSize - 1) / document.TileSize;

  /// <summary>Whether the canvas stands on its side when it is looked at.</summary>
  public static bool IsTurned(ProcreateDocument document) => document.Orientation is ProcreateOrientation.Left or ProcreateOrientation.Right;

  /// <summary>The picture of one layer alone.</summary>
  public byte[] Draw(ProcreateLayer layer) {
    var target = this._NewPicture();
    foreach (var (column, row) in package.TilesOf(layer).Order()) {
      var (width, height) = this._Extent(column, row);
      this._Put(target, column, row, width, height, package.ReadTile(layer.Id, column, row, width * height * 4)!);
    }

    return target;
  }

  /// <summary>Lays all layers over each other.</summary>
  public byte[] Flatten(IReadOnlyList<ProcreateLayer> layers) {
    var seen = new HashSet<string>();
    foreach (var layer in _All(layers).Where(static layer => !layer.IsGroup)) {
      if (!ProcreateBlending.IsKnown(layer.BlendMode))
        throw new NotSupportedException($"The layer '{layer.Name}' has the blend mode {(int)layer.BlendMode}, which is not known.");
      foreach (var part in new[] { layer, layer.Mask }) {
        var tiles = package.TilesOf(part);
        foreach (var (column, row) in tiles)
          _ = this._Extent(column, row);

        // Else a small file could ask for the same tiles any number of times.
        if (tiles.Count > 0 && !seen.Add(part!.Id))
          throw new InvalidDataException($"Several layers share the pixels of {part.Id}.");
      }
    }

    var target = this._NewPicture();
    var ground = document.IsBackgroundHidden ? default : new Vector4(new Vector3(document.BackgroundColor) * document.BackgroundColor[3], document.BackgroundColor[3]);
    for (var row = 0; row < this._rows; ++row)
      for (var column = 0; column < this._columns; ++column) {
        var (width, height) = this._Extent(column, row);
        var pixels = new Vector4[width * height];
        pixels.AsSpan().Fill(ground);
        this._Lay(layers, pixels, column, row);

        var bytes = new byte[pixels.Length * 4];
        for (var i = 0; i < pixels.Length; ++i) {
          var pixel = pixels[i] * 255 + new Vector4(0.5f);
          (bytes[i * 4], bytes[i * 4 + 1], bytes[i * 4 + 2], bytes[i * 4 + 3]) = ((byte)pixel.X, (byte)pixel.Y, (byte)pixel.Z, (byte)pixel.W);
        }

        this._Put(target, column, row, width, height, bytes);
      }

    return target;
  }

  private static IEnumerable<ProcreateLayer> _All(IEnumerable<ProcreateLayer> layers) => layers.SelectMany(static layer => _All(layer.Children).Prepend(layer));

  private void _Lay(IReadOnlyList<ProcreateLayer> layers, Vector4[] pixels, int column, int row) {
    for (var i = layers.Count - 1; i >= 0; --i) {
      var layer = layers[i];
      if (layer.IsGroup) {
        if (this._IsSeen(layer, column, row))
          this._LayGroup(layer, pixels, column, row);
        continue;
      }

      // The clipped layers above one belong to it. One with nothing to hold on to is drawn like any other.
      var last = i;
      while (last > 0 && layers[last - 1] is { IsGroup: false, IsClipped: true })
        --last;

      if (!layer.IsHidden && layer.Opacity > 0 && this._Load(layer, column, row, pixels.Length) is { } own) {
        for (var j = i - 1; j >= last; --j)
          if (!layers[j].IsHidden && this._Load(layers[j], column, row, pixels.Length) is { } clipped)
            _LayClipped(layers[j], clipped, own);

        for (var p = 0; p < pixels.Length; ++p)
          pixels[p] = ProcreateBlending.Mix(layer.BlendMode, pixels[p], own[p] * layer.Opacity);
      }

      i = last;
    }
  }

  /// <summary>Whether a layer, or any in a group, may have paint in a tile.</summary>
  private bool _IsSeen(ProcreateLayer layer, int column, int row)
    => !layer.IsHidden && layer.Opacity > 0 && (layer.IsGroup ? layer.Children.Any(child => this._IsSeen(child, column, row)) : package.HasTile(layer.Id, column, row));

  /// <summary>Lays a clipped layer over the one it belongs to, which keeps its opacity.</summary>
  private static void _LayClipped(ProcreateLayer layer, Vector4[] clipped, Vector4[] ground) {
    for (var p = 0; p < ground.Length; ++p)
      ground[p] = ProcreateBlending.MixClipped(layer.BlendMode, ground[p], clipped[p] * layer.Opacity);
  }

  /// <summary>The pixels of a layer with its mask applied, or null where it has none.</summary>
  private Vector4[]? _Load(ProcreateLayer layer, int column, int row, int count) {
    if (package.ReadTile(layer.Id, column, row, count * 4) is not { } tile)
      return null;

    // Where a mask has no tile it hides nothing.
    var mask = layer.Mask is { IsHidden: false } hiding ? package.ReadTile(hiding.Id, column, row, count) : null;
    var result = new Vector4[count];
    for (int p = 0, at = 0; p < result.Length; ++p, at += 4)
      result[p] = new Vector4(tile[at], tile[at + 1], tile[at + 2], tile[at + 3]) * (mask == null ? 1 / 255f : mask[p] / (255f * 255f));
    return result;
  }

  /// <summary>Lays the members of a group over what is below it, and lets that shine through a group that is not opaque.</summary>
  private void _LayGroup(ProcreateLayer group, Vector4[] pixels, int column, int row) {
    if (group.Opacity >= 1) {
      this._Lay(group.Children, pixels, column, row);
      return;
    }

    var before = (Vector4[])pixels.Clone();
    this._Lay(group.Children, pixels, column, row);
    for (var i = 0; i < pixels.Length; ++i)
      pixels[i] = Vector4.Lerp(before[i], pixels[i], group.Opacity);
  }

  private byte[] _NewPicture() => new byte[document.CanvasWidth * document.CanvasHeight * 4];

  private (int Width, int Height) _Extent(int column, int row) {
    if (column >= this._columns || row >= this._rows)
      throw new InvalidDataException($"The document has a tile at {column}, {row} outside of its canvas.");
    return (Math.Min(document.TileSize, document.CanvasWidth - column * document.TileSize), Math.Min(document.TileSize, document.CanvasHeight - row * document.TileSize));
  }

  /// <summary>Puts a tile where it belongs in the picture as it is looked at, with colours no longer premultiplied.</summary>
  private void _Put(byte[] target, int column, int row, int width, int height, byte[] tile) {
    var (canvasWidth, canvasHeight) = (document.CanvasWidth, document.CanvasHeight);
    var pictureWidth = IsTurned(document) ? canvasHeight : canvasWidth;
    for (int y = 0, from = 0; y < height; ++y)
      for (var x = 0; x < width; ++x, from += 4) {
        int alpha = tile[from + 3];
        if (alpha == 0)
          continue;

        // The first row of a canvas is its lowest.
        var column0 = column * document.TileSize + x;
        var row0 = canvasHeight - 1 - (row * document.TileSize + y);
        if (document.IsFlippedHorizontally)
          column0 = canvasWidth - 1 - column0;
        if (document.IsFlippedVertically)
          row0 = canvasHeight - 1 - row0;

        var (across, down) = document.Orientation switch {
          ProcreateOrientation.HalfTurn => (canvasWidth - 1 - column0, canvasHeight - 1 - row0),
          ProcreateOrientation.Left => (row0, canvasWidth - 1 - column0),
          ProcreateOrientation.Right => (canvasHeight - 1 - row0, column0),
          _ => (column0, row0)
        };

        var to = (down * pictureWidth + across) * 4;
        for (var i = 0; i < 3; ++i)
          target[to + i] = alpha == 255 ? tile[from + i] : (byte)Math.Min(255, (tile[from + i] * 255 + alpha / 2) / alpha);
        target[to + 3] = (byte)alpha;
      }
  }
}
