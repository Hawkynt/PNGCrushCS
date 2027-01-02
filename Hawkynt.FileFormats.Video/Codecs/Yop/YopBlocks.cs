using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using FileFormat.Core;

namespace FileFormat.Codecs.Yop;

/// <summary>The 2x2 block patterns and copies of YOP pictures, in both directions.</summary>
/// <remarks>
/// Converted from FFmpeg's <c>libavcodec/yop.c</c> (Mohamed Naufal Basheer, 2010; Thomas P. Higdon, 2009; LGPL-2.1-or-later).
/// Tags are nibbles, high one first; the colours of a block are whole bytes that follow the byte its tag came from.
/// </remarks>
internal static class YopBlocks {

  private const int _COPY = 15;

  /// <summary>Which of the block's colours the pixels top right, bottom left and bottom right take; top left takes the first.</summary>
  private static readonly (byte TopRight, byte BottomLeft, byte BottomRight)[] _PATTERNS = [
    (1, 2, 3), (1, 2, 0), (1, 2, 1), (1, 2, 2), (1, 0, 2), (1, 0, 0), (1, 0, 1), (1, 1, 2),
    (0, 1, 2), (0, 1, 0), (1, 1, 0), (0, 1, 1), (0, 0, 1), (0, 0, 0), (1, 1, 1),
  ];

  /// <summary>Where a copied block lies, seen from the block it is copied to.</summary>
  private static readonly (sbyte X, sbyte Y)[] _SOURCES = [
    (-4, -4), (-2, -4), (0, -4), (2, -4), (-4, -2), (-4, 0), (-3, -3), (-1, -3),
    (1, -3), (3, -3), (-3, -1), (-2, -2), (0, -2), (2, -2), (4, -2), (-2, 0),
  ];

  private static readonly byte[] _TAGS = _BuildTags();

  /// <summary>Draws one picture of palette indices.</summary>
  public static byte[] Decode(ReadOnlySpan<byte> data, int width, int height) {
    // The shortest block is a copy of two nibbles, so a picture never takes less than a byte for each.
    if (data.Length < (long)width * height / 4)
      throw new InvalidDataException($"A YOP picture of {width}x{height} cannot be complete in {data.Length} bytes.");

    var output = new byte[width * height];
    var at = 0;
    var low = -1;
    for (var y = 0; y < height; y += 2)
      for (var x = 0; x < width; x += 2) {
        var block = output.AsSpan(y * width + x);
        var tag = Nibble(data);
        if (tag == _COPY) {
          var (dx, dy) = _SOURCES[Nibble(data)];
          if (!_IsInside(x + dx, y + dy, width))
            throw new InvalidDataException($"A YOP block at {x},{y} is copied from {x + dx},{y + dy}, outside the picture.");

          var source = output.AsSpan((y + dy) * width + x + dx);
          (block[0], block[1], block[width], block[width + 1]) = (source[0], source[1], source[width], source[width + 1]);
          continue;
        }

        var (topRight, bottomLeft, bottomRight) = _PATTERNS[tag];
        var count = Math.Max(topRight, Math.Max(bottomLeft, bottomRight)) + 1;
        if (count > data.Length - at)
          throw new InvalidDataException("A YOP picture ends before it is complete.");

        var colors = data.Slice(at, count);
        at += count;
        (block[0], block[1], block[width], block[width + 1]) = (colors[0], colors[topRight], colors[bottomLeft], colors[bottomRight]);
      }

    return output;

    int Nibble(ReadOnlySpan<byte> bytes) {
      if (low >= 0) {
        var result = low;
        low = -1;
        return result;
      }

      if (at >= bytes.Length)
        throw new InvalidDataException("A YOP picture ends before it is complete.");

      low = bytes[at] & 15;
      return bytes[at++] >> 4;
    }
  }

  /// <summary>Writes one picture, each block as the copy or the pattern that takes the fewest bytes.</summary>
  /// <returns>The length of the coded picture at the start of <paramref name="output"/>.</returns>
  public static int Encode(ReadOnlySpan<byte> indices, int width, int height, Span<byte> output) {
    var at = 0;
    var open = -1;
    for (var y = 0; y < height; y += 2)
      for (var x = 0; x < width; x += 2) {
        var block = indices[(y * width + x)..];
        var source = _FindSource(indices, x, y, width);
        if (source >= 0) {
          Nibble(output, _COPY);
          Nibble(output, source);
          continue;
        }

        var (a, b, c, d) = (block[0], block[1], block[width], block[width + 1]);
        var topRight = b == a ? 0 : 1;
        var bottomLeft = c == a ? 0 : c == b ? 1 : topRight + 1;
        var bottomRight = d == a ? 0 : d == b ? 1 : d == c ? bottomLeft : Math.Max(topRight, bottomLeft) + 1;
        Nibble(output, _TAGS[_Key(topRight, bottomLeft, bottomRight)]);
        var count = Math.Max(topRight, Math.Max(bottomLeft, bottomRight)) + 1;
        output[at] = a;
        if (topRight == 1)
          output[at + 1] = b;
        if (bottomLeft > 0)
          output[at + bottomLeft] = c;
        if (bottomRight > 0)
          output[at + bottomRight] = d;
        at += count;
      }

    return at;

    void Nibble(Span<byte> bytes, int value) {
      if (open >= 0) {
        bytes[open] |= (byte)value;
        open = -1;
      } else {
        open = at++;
        bytes[open] = (byte)(value << 4);
      }
    }
  }

  /// <summary>The most bytes a picture can take: a tag and four colours for every block.</summary>
  public static int LongestPicture(int width, int height) => checked(width / 2 * (height / 2) / 2 * 9 + 5);

  public static (int Width, int Height) SizeOf(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    if (stream.Kind != MediaStreamKind.Video || stream.Width is < 2 or > ushort.MaxValue || stream.Height is < 2 or > ushort.MaxValue
        || ((stream.Width | stream.Height) & 1) != 0)
      throw new NotSupportedException($"YOP pictures have an even width and height of 2 to 65534, not {stream.Width}x{stream.Height}.");

    return (stream.Width, stream.Height);
  }

  private static int _FindSource(ReadOnlySpan<byte> indices, int x, int y, int width) {
    var at = y * width + x;
    var top = BinaryPrimitives.ReadUInt16LittleEndian(indices[at..]);
    var bottom = BinaryPrimitives.ReadUInt16LittleEndian(indices[(at + width)..]);
    for (var i = 0; i < _SOURCES.Length; ++i) {
      var (dx, dy) = _SOURCES[i];
      var source = at + dy * width + dx;
      if (_IsInside(x + dx, y + dy, width)
          && BinaryPrimitives.ReadUInt16LittleEndian(indices[source..]) == top
          && BinaryPrimitives.ReadUInt16LittleEndian(indices[(source + width)..]) == bottom)
        return i;
    }

    return -1;
  }

  private static bool _IsInside(int x, int y, int width) => x >= 0 && y >= 0 && x + 1 < width;

  private static int _Key(int topRight, int bottomLeft, int bottomRight) => topRight << 4 | bottomLeft << 2 | bottomRight;

  private static byte[] _BuildTags() {
    var result = new byte[_PATTERNS.Max(static p => _Key(p.TopRight, p.BottomLeft, p.BottomRight)) + 1];
    for (var i = 0; i < _PATTERNS.Length; ++i)
      result[_Key(_PATTERNS[i].TopRight, _PATTERNS[i].BottomLeft, _PATTERNS[i].BottomRight)] = (byte)i;

    return result;
  }
}
