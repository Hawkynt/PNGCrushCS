using System;

namespace FileFormat.Codecs.Smacker;

/// <summary>Where <see cref="SmackerPictureEncoder"/> sends what it decides: a value for one of the four
/// tables, or raw bits written straight into the stream.</summary>
internal interface ISmackerSymbolSink {

  /// <summary>One value for the table <paramref name="table"/> names (see the constants on
  /// <see cref="SmackerPictureEncoder"/>).</summary>
  void Symbol(int table, int value);

  /// <summary>One raw bit, as SMK4 writes after a full-block descriptor.</summary>
  void Bit(int bit);
}

/// <summary>
/// The writing half of <see cref="SmackerPictureDecoder"/>: chooses a block type for every 4x4 block of a
/// paletted picture, groups equal neighbours into runs, and states each run as a descriptor and the
/// blocks' own symbols.
/// </summary>
/// <remarks>
/// <b>Block choice.</b> A block the canvas already holds — the previous picture's, since every block is
/// painted in place — is skipped, which is all the inter-frame coding Smacker has and is never used on a
/// key frame. Otherwise a block of one colour is a solid block, whose colour rides in its descriptor's
/// high byte; a block of two is a mono block, a colour pair and a sixteen-bit map; anything else is a full
/// block. On <c>SMK4</c> a full block whose four 2x2 quadrants are each one colour takes the quadrant
/// shape (two symbols instead of eight), and one whose rows repeat in pairs takes the doubled-row shape
/// (four); since SMK4 states the shape once for a whole run, the shape is part of what makes two
/// neighbouring full blocks the same run. Every choice is exact: the decoded picture is the picture given.
/// <para/>
/// <b>Runs.</b> A descriptor's run is an index into the run table — 1 to 59, then 128, 256, 512, 1024 and
/// 2048 — so a run is stated as the fewest descriptors whose lengths sum to it, longest first.
/// <para/>
/// <b>Mono blocks.</b> Either colour may be the one a set map bit picks; the colour of the block's top
/// left pixel is always made the clear-bit colour, so bit zero of every map is clear and only half of the
/// map values can ever occur, which keeps the map table small.
/// </remarks>
internal static class SmackerPictureEncoder {

  internal const int TABLE_MMAP = 0;
  internal const int TABLE_MCLR = 1;
  internal const int TABLE_FULL = 2;
  internal const int TABLE_TYPE = 3;

  private const int _BLOCK = 4;

  private const int _TYPE_MONO = 0;
  private const int _TYPE_FULL = 1;
  private const int _TYPE_SKIP = 2;
  private const int _TYPE_SOLID = 3;

  private const int _SHAPE_ROWS = 0;
  private const int _SHAPE_QUADRANTS = 1;
  private const int _SHAPE_DOUBLED_ROWS = 2;

  /// <summary>The run table, copied exactly as <see cref="SmackerPictureDecoder"/> holds it.</summary>
  private static readonly int[] _RUN_LENGTHS = [
    1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15, 16,
    17, 18, 19, 20, 21, 22, 23, 24, 25, 26, 27, 28, 29, 30, 31, 32,
    33, 34, 35, 36, 37, 38, 39, 40, 41, 42, 43, 44, 45, 46, 47, 48,
    49, 50, 51, 52, 53, 54, 55, 56, 57, 58, 59, 128, 256, 512, 1024, 2048,
  ];

  /// <summary>States <paramref name="picture"/> over a canvas holding <paramref name="previous"/>, or over
  /// nothing at all where <paramref name="previous"/> is null (a key frame).</summary>
  internal static void Encode(
    ReadOnlySpan<byte> picture,
    ReadOnlySpan<byte> previous,
    bool isKeyFrame,
    bool isVersion4,
    int width,
    int height,
    ISmackerSymbolSink sink
  ) {
    var blocksAcross = width / _BLOCK;
    var totalBlocks = blocksAcross * (height / _BLOCK);

    var runStart = 0;
    var runClass = _Classify(picture, previous, isKeyFrame, isVersion4, width, blocksAcross, 0);
    for (var block = 1; block <= totalBlocks; ++block) {
      var blockClass = block < totalBlocks
        ? _Classify(picture, previous, isKeyFrame, isVersion4, width, blocksAcross, block)
        : -1;
      if (blockClass == runClass)
        continue;

      _EmitRun(picture, width, blocksAcross, runStart, block - runStart, runClass, isVersion4, sink);
      runStart = block;
      runClass = blockClass;
    }
  }

  /// <summary>A block's class: its type in the low two bits, then the solid colour or the full shape above
  /// them, so that two blocks belong to one run exactly when their classes are equal.</summary>
  private static int _Classify(ReadOnlySpan<byte> picture, ReadOnlySpan<byte> previous, bool isKeyFrame, bool isVersion4, int width, int blocksAcross, int block) {
    var at = block / blocksAcross * (width * _BLOCK) + block % blocksAcross * _BLOCK;

    if (!isKeyFrame) {
      var same = true;
      for (var row = 0; row < _BLOCK && same; ++row)
        same = picture.Slice(at + row * width, _BLOCK).SequenceEqual(previous.Slice(at + row * width, _BLOCK));
      if (same)
        return _TYPE_SKIP;
    }

    var first = picture[at];
    var second = -1;
    var many = false;
    for (var row = 0; row < _BLOCK && !many; ++row)
      for (var column = 0; column < _BLOCK; ++column) {
        var pixel = picture[at + row * width + column];
        if (pixel == first || pixel == second)
          continue;
        if (second < 0) {
          second = pixel;
          continue;
        }

        many = true;
        break;
      }

    if (second < 0)
      return _TYPE_SOLID | first << 2;
    if (!many)
      return _TYPE_MONO;
    if (!isVersion4)
      return _TYPE_FULL | _SHAPE_ROWS << 2;

    if (_IsQuadrants(picture, at, width))
      return _TYPE_FULL | _SHAPE_QUADRANTS << 2;
    if (_RowsRepeatInPairs(picture, at, width))
      return _TYPE_FULL | _SHAPE_DOUBLED_ROWS << 2;
    return _TYPE_FULL | _SHAPE_ROWS << 2;
  }

  private static bool _IsQuadrants(ReadOnlySpan<byte> picture, int at, int width) {
    for (var qy = 0; qy < _BLOCK; qy += 2)
      for (var qx = 0; qx < _BLOCK; qx += 2) {
        var corner = at + qy * width + qx;
        var colour = picture[corner];
        if (picture[corner + 1] != colour || picture[corner + width] != colour || picture[corner + width + 1] != colour)
          return false;
      }

    return true;
  }

  private static bool _RowsRepeatInPairs(ReadOnlySpan<byte> picture, int at, int width)
    => picture.Slice(at, _BLOCK).SequenceEqual(picture.Slice(at + width, _BLOCK))
      && picture.Slice(at + 2 * width, _BLOCK).SequenceEqual(picture.Slice(at + 3 * width, _BLOCK));

  private static void _EmitRun(ReadOnlySpan<byte> picture, int width, int blocksAcross, int first, int count, int runClass, bool isVersion4, ISmackerSymbolSink sink) {
    var type = runClass & 3;
    var extra = runClass >> 2;
    var block = first;

    while (count > 0) {
      var index = _RUN_LENGTHS.Length - 1;
      while (_RUN_LENGTHS[index] > count)
        --index;
      var length = _RUN_LENGTHS[index];

      var descriptor = type | index << 2 | (type == _TYPE_SOLID ? extra << 8 : 0);
      sink.Symbol(TABLE_TYPE, descriptor);

      if (type == _TYPE_FULL && isVersion4)
        switch (extra) {
          case _SHAPE_QUADRANTS:
            sink.Bit(1);
            break;
          case _SHAPE_DOUBLED_ROWS:
            sink.Bit(0);
            sink.Bit(1);
            break;
          default:
            sink.Bit(0);
            sink.Bit(0);
            break;
        }

      for (var i = 0; i < length; ++i, ++block) {
        var at = block / blocksAcross * (width * _BLOCK) + block % blocksAcross * _BLOCK;
        switch (type) {
          case _TYPE_MONO:
            _EmitMono(picture, at, width, sink);
            break;
          case _TYPE_FULL:
            _EmitFull(picture, at, width, extra, sink);
            break;
        }
      }

      count -= length;
    }
  }

  private static void _EmitMono(ReadOnlySpan<byte> picture, int at, int width, ISmackerSymbolSink sink) {
    var low = picture[at];
    var high = low;
    var map = 0;
    for (var row = 0; row < _BLOCK; ++row)
      for (var column = 0; column < _BLOCK; ++column) {
        var pixel = picture[at + row * width + column];
        if (pixel == low)
          continue;
        high = pixel;
        map |= 1 << (row * _BLOCK + column);
      }

    sink.Symbol(TABLE_MCLR, low | high << 8);
    sink.Symbol(TABLE_MMAP, map);
  }

  private static void _EmitFull(ReadOnlySpan<byte> picture, int at, int width, int shape, ISmackerSymbolSink sink) {
    switch (shape) {
      case _SHAPE_QUADRANTS:
        sink.Symbol(TABLE_FULL, picture[at] | picture[at + 2] << 8);
        sink.Symbol(TABLE_FULL, picture[at + 2 * width] | picture[at + 2 * width + 2] << 8);
        return;
      case _SHAPE_DOUBLED_ROWS:
        for (var row = 0; row < _BLOCK; row += 2)
          _EmitRow(picture, at + row * width, sink);
        return;
      default:
        for (var row = 0; row < _BLOCK; ++row)
          _EmitRow(picture, at + row * width, sink);
        return;
    }
  }

  /// <summary>One row of a full block: the symbol for its third and fourth pixels first, then the one for
  /// its first and second, which is the order both decoders read them in.</summary>
  private static void _EmitRow(ReadOnlySpan<byte> picture, int at, ISmackerSymbolSink sink) {
    sink.Symbol(TABLE_FULL, picture[at + 2] | picture[at + 3] << 8);
    sink.Symbol(TABLE_FULL, picture[at] | picture[at + 1] << 8);
  }
}
