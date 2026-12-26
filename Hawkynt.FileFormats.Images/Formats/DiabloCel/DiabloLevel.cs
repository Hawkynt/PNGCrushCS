using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;

namespace FileFormat.DiabloCel;

/// <summary>
/// A level's MIN and TIL files: sub-tiles (pillars) of 32x32 CEL frames and tiles of four sub-tiles.
/// </summary>
/// <remarks>
/// Layout after savagesteel's <c>d1-file-formats</c> <c>PC-Mac/MIN-TIL.md</c> (Unlicense). A MIN
/// file is sub-tiles of 10 (dungeon, catacombs, caves, Hellfire's nest and crypt) or 16 (town, hell)
/// little-endian words, from the top left frame to the bottom right, two frames a row; a word's top
/// four bits are the frame's level type, its low twelve bits the frame number plus one, 0 for none.
/// A TIL file is tiles of four words, each a sub-tile number, drawn at (32, 0), (64, 16), (0, 16)
/// and (32, 32) in that order.
/// </remarks>
public sealed record DiabloLevel(int FramesPerSubTile, IReadOnlyList<ushort[]> SubTiles, IReadOnlyList<ushort[]> Tiles) {

  /// <summary>Sub-tile frame references in the dungeon, catacombs, caves, nest and crypt.</summary>
  public const int ShortSubTile = 10;

  /// <summary>Sub-tile frame references in the town and hell.</summary>
  public const int TallSubTile = 16;

  private const int _FRAME = 32;
  private const int _TILE_WIDTH = 128;

  /// <summary>Sub-tile width in pixels: two frames.</summary>
  public const int SubTileWidth = 2 * _FRAME;

  /// <summary>Sub-tile height in pixels.</summary>
  public int SubTileHeight => this.FramesPerSubTile / 2 * _FRAME;

  /// <summary>Tile height in pixels: a sub-tile and the 32 rows the lower ones stand below it.</summary>
  public int TileHeight => this.SubTileHeight + _FRAME;

  private static readonly (int X, int Y)[] _TilePositions = [(32, 0), (64, 16), (0, 16), (32, 32)];

  /// <summary>The frame number (0-based) and level type of a MIN word, or null when it names no frame.</summary>
  public static (int Frame, int Type)? Reference(ushort word) => (word & 0xFFF) == 0 ? null : ((word & 0xFFF) - 1, word >> 12);

  /// <summary>
  /// Reads a MIN file and, when given, its TIL file. The sub-tile size is 10 or 16 words, whichever
  /// divides the file and names only frames of the CEL and level types 0–5; when both do, 16 for a
  /// file named after the town or hell (<c>town</c>, <c>l4</c>), else 10.
  /// </summary>
  /// <returns>The level, or null when the MIN file fits neither size or the TIL file is not whole tiles.</returns>
  public static DiabloLevel? Read(ReadOnlySpan<byte> min, ReadOnlySpan<byte> til, int frameCount, string? name) {
    var tall = _Fits(min, TallSubTile, frameCount);
    var shortFits = _Fits(min, ShortSubTile, frameCount);
    if (!tall && !shortFits)
      return null;

    var stem = Path.GetFileNameWithoutExtension(name ?? string.Empty).ToLowerInvariant();
    var size = tall && (!shortFits || stem.EndsWith("town", StringComparison.Ordinal) || stem.EndsWith("l4", StringComparison.Ordinal)) ? TallSubTile : ShortSubTile;
    var subTiles = new ushort[min.Length / (2 * size)][];
    for (var i = 0; i < subTiles.Length; ++i) {
      subTiles[i] = new ushort[size];
      for (var j = 0; j < size; ++j)
        subTiles[i][j] = BinaryPrimitives.ReadUInt16LittleEndian(min[((i * size + j) * 2)..]);
    }

    if (til.Length % 8 != 0)
      return null;

    var tiles = new ushort[til.Length / 8][];
    for (var i = 0; i < tiles.Length; ++i) {
      tiles[i] = new ushort[4];
      for (var j = 0; j < 4; ++j)
        tiles[i][j] = BinaryPrimitives.ReadUInt16LittleEndian(til[((i * 4 + j) * 2)..]);
    }

    return new(size, subTiles, tiles);
  }

  private static bool _Fits(ReadOnlySpan<byte> min, int size, int frameCount) {
    if (min.Length == 0 || min.Length % (2 * size) != 0)
      return false;

    for (var at = 0; at < min.Length; at += 2)
      if (Reference(BinaryPrimitives.ReadUInt16LittleEndian(min[at..])) is { } reference && (reference.Frame >= frameCount || reference.Type > 5))
        return false;

    return true;
  }

  /// <summary>The level type each frame is named with, the first time a sub-tile names it.</summary>
  public Dictionary<int, DiabloLevelFrameType> FrameTypes() {
    var types = new Dictionary<int, DiabloLevelFrameType>();
    foreach (var subTile in this.SubTiles)
      foreach (var word in subTile)
        if (Reference(word) is { } reference)
          types.TryAdd(reference.Frame, (DiabloLevelFrameType)reference.Type);

    return types;
  }

  /// <summary>
  /// The MIN file: the sub-tiles, each reference's type set to the type its frame in
  /// <paramref name="frames"/> is written in (its own type when its pixels have that shape, else type 1).
  /// </summary>
  public byte[] ToMin(IReadOnlyList<DiabloFrame>? frames = null) {
    var bytes = new byte[this.SubTiles.Count * this.FramesPerSubTile * 2];
    for (var i = 0; i < this.SubTiles.Count; ++i)
      for (var j = 0; j < this.FramesPerSubTile; ++j) {
        var word = this.SubTiles[i][j];
        if (frames != null && Reference(word) is { } reference && reference.Frame < frames.Count && frames[reference.Frame].LevelType is { } type) {
          var written = DiabloSpriteCodec.FitsLevelType(frames[reference.Frame], type) ? type : DiabloLevelFrameType.Transparent;
          word = (ushort)(word & 0xFFF | (int)written << 12);
        }

        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan((i * this.FramesPerSubTile + j) * 2), word);
      }

    return bytes;
  }

  /// <summary>The TIL file.</summary>
  public byte[] ToTil() {
    var bytes = new byte[this.Tiles.Count * 8];
    for (var i = 0; i < this.Tiles.Count; ++i)
      for (var j = 0; j < 4; ++j)
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan((i * 4 + j) * 2), this.Tiles[i][j]);

    return bytes;
  }

  /// <summary>Draws a sub-tile from the frames; frames it names that are missing stay transparent.</summary>
  public DiabloFrame DrawSubTile(int index, IReadOnlyList<DiabloFrame> frames) {
    var width = SubTileWidth;
    var height = this.SubTileHeight;
    var pixels = new byte[width * height];
    var opaque = new bool[width * height];
    this._Draw(index, frames, pixels, opaque, width, 0, 0);
    return new(width, height, pixels, opaque);
  }

  /// <summary>Draws a tile: its four sub-tiles at their places, later ones over earlier ones.</summary>
  public DiabloFrame DrawTile(int index, IReadOnlyList<DiabloFrame> frames) {
    var height = this.TileHeight;
    var pixels = new byte[_TILE_WIDTH * height];
    var opaque = new bool[_TILE_WIDTH * height];
    for (var i = 0; i < 4; ++i) {
      var subTile = this.Tiles[index][i];
      if (subTile < this.SubTiles.Count)
        this._Draw(subTile, frames, pixels, opaque, _TILE_WIDTH, _TilePositions[i].X, _TilePositions[i].Y);
    }

    return new(_TILE_WIDTH, height, pixels, opaque);
  }

  private void _Draw(int subTile, IReadOnlyList<DiabloFrame> frames, byte[] pixels, bool[] opaque, int stride, int left, int top) {
    var words = this.SubTiles[subTile];
    for (var j = 0; j < words.Length; ++j) {
      if (Reference(words[j]) is not { } reference || reference.Frame >= frames.Count)
        continue;

      var frame = frames[reference.Frame];
      var x0 = left + j % 2 * _FRAME;
      var y0 = top + j / 2 * _FRAME;
      for (var y = 0; y < Math.Min(_FRAME, frame.Height); ++y)
        for (var x = 0; x < Math.Min(_FRAME, frame.Width); ++x) {
          var source = y * frame.Width + x;
          if (!frame.Opaque[source])
            continue;

          var target = (y0 + y) * stride + x0 + x;
          pixels[target] = frame.Pixels[source];
          opaque[target] = true;
        }
    }
  }

  /// <summary>Reads the <c>.min</c> and <c>.til</c> of the same name beside a CEL file, or null when there is no readable MIN.</summary>
  internal static DiabloLevel? FindBeside(FileInfo file, int frameCount) {
    var min = _Sibling(file, ".min");
    if (min == null)
      return null;

    return Read(min, _Sibling(file, ".til") ?? [], frameCount, file.Name);
  }

  private static byte[]? _Sibling(FileInfo file, string extension) {
    foreach (var candidate in new[] { extension, extension.ToUpperInvariant() }) {
      var path = Path.ChangeExtension(file.FullName, candidate);
      // A MIN of 4096 frame references of 16 sub-tiles each is 2 MiB; nothing real comes close.
      if (File.Exists(path) && new FileInfo(path).Length <= 1 << 21)
        return File.ReadAllBytes(path);
    }

    return null;
  }
}
