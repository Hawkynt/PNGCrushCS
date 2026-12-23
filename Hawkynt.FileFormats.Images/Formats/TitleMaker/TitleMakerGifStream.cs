using System;
using System.Buffers.Binary;
using System.IO;

namespace FileFormat.TitleMaker;

/// <summary>Walks the blocks of one embedded GIF stream without decompressing it, and checks it is a Title-Maker display.</summary>
internal static class TitleMakerGifStream {

  /// <summary>The facts the walk establishes about a stream that passes.</summary>
  internal readonly record struct Shape(int Width, int Height, int Colors);

  /// <summary>Checks one complete display stream: signature, full-screen geometry, one image, palette limit, sub-blocks and trailer.</summary>
  /// <exception cref="InvalidDataException">The stream is not a Title-Maker display of <paramref name="display"/>.</exception>
  internal static Shape Check(ReadOnlySpan<byte> gif, TitleMakerDisplay display) {
    var name = display.ToString();
    if (gif.Length < 13 || !gif[..3].SequenceEqual("GIF"u8) || !(gif[3..6].SequenceEqual("87a"u8) || gif[3..6].SequenceEqual("89a"u8)))
      throw new InvalidDataException($"Title-Maker {name} display is not a GIF stream.");

    var width = BinaryPrimitives.ReadUInt16LittleEndian(gif[6..]);
    var height = BinaryPrimitives.ReadUInt16LittleEndian(gif[8..]);
    if (width != display.Width() || height != display.Height())
      throw new InvalidDataException($"Title-Maker {name} display is {width}×{height}, not {display.Width()}×{display.Height()}.");

    var flags = gif[10];
    var at = 13;
    var colors = 0;
    if ((flags & 0x80) != 0) {
      colors = 2 << (flags & 7);
      at += colors * 3;
    }

    var images = 0;
    while (true) {
      if (at >= gif.Length)
        throw new InvalidDataException($"Title-Maker {name} display is truncated before its trailer.");

      switch (gif[at]) {
        case 0x3B:
          if (at != gif.Length - 1)
            throw new InvalidDataException($"Title-Maker {name} display has {gif.Length - 1 - at} bytes after its trailer.");
          if (images != 1)
            throw new InvalidDataException($"Title-Maker {name} display holds {images} images, not one.");
          if (colors == 0)
            throw new InvalidDataException($"Title-Maker {name} display has no colour table.");
          if (colors > display.MaximumColors())
            throw new InvalidDataException($"Title-Maker {name} display has {colors} colours; the display shows at most {display.MaximumColors()}.");
          return new(width, height, colors);

        case 0x21:
          at = _SkipSubBlocks(gif, at + 2, name);
          break;

        case 0x2C:
          if (++images > 1)
            throw new InvalidDataException($"Title-Maker {name} display holds more than one image.");
          if (at + 10 > gif.Length)
            throw new InvalidDataException($"Title-Maker {name} display is truncated in its image descriptor.");

          var left = BinaryPrimitives.ReadUInt16LittleEndian(gif[(at + 1)..]);
          var top = BinaryPrimitives.ReadUInt16LittleEndian(gif[(at + 3)..]);
          var frameWidth = BinaryPrimitives.ReadUInt16LittleEndian(gif[(at + 5)..]);
          var frameHeight = BinaryPrimitives.ReadUInt16LittleEndian(gif[(at + 7)..]);
          if (left != 0 || top != 0 || frameWidth != width || frameHeight != height)
            throw new InvalidDataException($"Title-Maker {name} display image is {frameWidth}×{frameHeight} at ({left}, {top}), not the full screen.");

          var local = gif[at + 9];
          at += 10;
          if ((local & 0x80) != 0) {
            colors = 2 << (local & 7);
            at += colors * 3;
          }

          if (at >= gif.Length)
            throw new InvalidDataException($"Title-Maker {name} display is truncated before its LZW data.");
          var minimumCode = gif[at];
          if (minimumCode is < 2 or > 8)
            throw new InvalidDataException($"Title-Maker {name} display has an LZW minimum code size of {minimumCode}.");
          at = _SkipSubBlocks(gif, at + 1, name);
          break;

        default:
          throw new InvalidDataException($"Title-Maker {name} display has an unknown block 0x{gif[at]:X2} at {at}.");
      }
    }
  }

  private static int _SkipSubBlocks(ReadOnlySpan<byte> gif, int at, string name) {
    while (true) {
      if (at >= gif.Length)
        throw new InvalidDataException($"Title-Maker {name} display is truncated inside a sub-block chain.");

      var length = gif[at];
      at += 1 + length;
      if (length == 0)
        return at;
    }
  }
}
