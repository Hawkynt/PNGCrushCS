using System;
using System.Collections.Generic;
using System.Numerics;
using FileFormat.Core;

namespace FileFormat.Nitro2D;

internal static class NcerRaster {

  private readonly record struct Sprite(int X, int Y, int Width, int Height, int Shape, int Size) {
    public int TileCount => this.Width * this.Height / 64;
  }

  public static NcerFile CreateCellBank(RawImage image) {
    ArgumentNullException.ThrowIfNull(image);
    if (image.Width is < 1 or > 512 || image.Height is < 1 or > 256)
      throw new ArgumentException("An NCER cell takes a picture up to 512×256 pixels.", nameof(image));

    var indexed = NitroPixels.Index(image);
    var sprites = _Partition(indexed.Width, indexed.Height);
    if (sprites.Count > 128)
      throw new ArgumentException("This picture needs more than 128 OBJs in a cell.", nameof(image));

    var bytesPerTile = indexed.BitDepth * 8;
    var mapping = 0;
    var alignment = 1;
    var tileCount = _TileCount(sprites, alignment);
    while (tileCount * bytesPerTile > 1024 * NcerFile.CharacterBoundary(mapping)) {
      ++mapping;
      alignment = Math.Max(1, NcerFile.CharacterBoundary(mapping) / bytesPerTile);
      tileCount = _TileCount(sprites, alignment);
    }

    var colors = NclrFile.FromColors(indexed.Colors);
    var tiles = new byte[tileCount * 64];
    var objs = new NcerObj[sprites.Count];
    var centerX = indexed.Width / 2;
    var centerY = indexed.Height / 2;
    var boundary = NcerFile.CharacterBoundary(mapping);
    var colorBits = indexed.BitDepth == 8 ? 0x2000 : 0;
    var tile = 0;
    for (var i = 0; i < sprites.Count; ++i) {
      var sprite = sprites[i];
      tile = _Align(tile, alignment);
      objs[i] = new(
        (ushort)((sprite.Y - centerY & 0xFF) | colorBits | sprite.Shape << 14),
        (ushort)((sprite.X - centerX & 0x1FF) | sprite.Size << 14),
        (ushort)(tile * bytesPerTile / boundary));

      for (var y = 0; y < sprite.Height; y += 8)
      for (var x = 0; x < sprite.Width; x += 8) {
        var source = (sprite.Y + y) * indexed.Width + sprite.X + x;
        var destination = tile++ * 64;
        for (var row = 0; row < 8; ++row)
          indexed.Indices.AsSpan(source + row * indexed.Width, 8).CopyTo(tiles.AsSpan(destination + row * 8, 8));
      }
    }

    var sheetWidth = NitroPixels.GuessTilesX(tileCount);
    var radius = Math.Min(63, (int)Math.Ceiling(Math.Sqrt(centerX * centerX + centerY * centerY) / 4));
    return new() {
      BankAttributes = 1,
      MappingMode = mapping,
      Cells = [new(objs, (ushort)(0x800 | radius), ((short)centerX, (short)centerY, (short)-centerX, (short)-centerY), 0)],
      Character = new() {
        BitDepth = indexed.BitDepth,
        TilesX = sheetWidth,
        TilesY = tileCount / sheetWidth,
        StoredTilesX = ushort.MaxValue,
        StoredTilesY = ushort.MaxValue,
        MappingMode = NcgrFile.Mapping1D32K | (uint)mapping << 20,
        Tiles = tiles,
        Palette = colors,
      },
      Palette = colors,
    };
  }

  private static List<Sprite> _Partition(int width, int height) {
    var sprites = new List<Sprite>();
    for (var y = 0; y < height;) {
      var rows = _LargestSide(height - y);
      for (var x = 0; x < width;) {
        var columns = _LargestSide(width - x);
        _Split(sprites, x, y, columns, rows);
        x += columns;
      }

      y += rows;
    }

    return sprites;
  }

  private static int _LargestSide(int pixels) => 1 << BitOperations.Log2((uint)Math.Min(pixels, 64));

  // Subdivide rectangles whose aspect ratio has no hardware OBJ shape.
  private static void _Split(List<Sprite> sprites, int x, int y, int width, int height) {
    if (NcerObj.FindShape(width, height) is { } shape) {
      sprites.Add(new(x, y, width, height, shape.Shape, shape.Size));
      return;
    }

    if (width > height) {
      var half = width / 2;
      _Split(sprites, x, y, half, height);
      _Split(sprites, x + half, y, half, height);
    } else {
      var half = height / 2;
      _Split(sprites, x, y, width, half);
      _Split(sprites, x, y + half, width, half);
    }
  }

  private static int _TileCount(List<Sprite> sprites, int alignment) {
    var count = 0;
    foreach (var sprite in sprites)
      count = _Align(count, alignment) + sprite.TileCount;

    return count;
  }

  private static int _Align(int tile, int alignment) => (tile + alignment - 1) & -alignment;
}
