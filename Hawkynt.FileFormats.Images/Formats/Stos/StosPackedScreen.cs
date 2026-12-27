using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Stos;

/// <summary>The packed screen: a 70-byte header, then three streams a picture byte, run bits and point bits.</summary>
/// <remarks>Ported from Deark's <c>mbk.c</c> and <c>fmtutil_decompress_stos_pictbank</c> (MIT, Jason Summers); see SPEC.md.</remarks>
internal static class StosPackedScreen {

  public const uint Id = 0x06071963;
  public const int HeaderSize = 70;
  public const int PaletteOffset = 38;

  internal enum Layout { Low, Medium, High, Pp1, Pp3, FourPlaneMedium }

  internal readonly record struct Header(int Resolution, int WordsWide, int Lumps, int LinesPerLump, long RunOffset, long PointOffset);

  /// <summary>The layout a resolution word means in a given container, as Deark resolves it.</summary>
  internal static Layout LayoutOf(StosPictureMode mode, int resolution) => resolution switch {
    0 => mode == StosPictureMode.Daj ? Layout.FourPlaneMedium : Layout.Low,
    1 => mode switch { StosPictureMode.Pp1 => Layout.Pp1, StosPictureMode.Pp3 => Layout.Pp3, _ => Layout.Medium },
    2 => Layout.High,
    _ => throw new InvalidDataException($"STOS packed screen resolution {resolution} is not 0, 1 or 2."),
  };

  /// <summary>The resolution word a mode is written with: Picture Packer always says medium, DAJ says low.</summary>
  internal static int ResolutionOf(StosPictureMode mode) => mode switch {
    StosPictureMode.Low or StosPictureMode.Daj => 0,
    StosPictureMode.High => 2,
    _ => 1,
  };

  internal static (int Planes, int BitsPerPixel) DepthOf(Layout layout) => layout switch {
    Layout.Low => (4, 4),
    Layout.Medium => (2, 2),
    Layout.High => (1, 1),
    Layout.Pp1 => (2, 4),
    Layout.Pp3 => (2, 1),
    _ => (4, 2),
  };

  internal static int WidthOf(Layout layout, int wordsWide) => layout switch {
    Layout.Pp1 => wordsWide * 8,
    Layout.FourPlaneMedium => wordsWide * 32,
    _ => wordsWide * 16,
  };

  internal static int HeightOf(Layout layout, int lines) => layout == Layout.Pp3 ? lines * 2 : lines;

  internal static bool TryReadHeader(ReadOnlySpan<byte> block, out Header header) {
    header = default;
    if (block.Length < 28 || BinaryPrimitives.ReadUInt32BigEndian(block) != Id)
      return false;

    var resolution = BinaryPrimitives.ReadUInt16BigEndian(block[4..]);
    var words = BinaryPrimitives.ReadUInt16BigEndian(block[10..]);
    var lumps = BinaryPrimitives.ReadUInt16BigEndian(block[12..]);
    var lines = BinaryPrimitives.ReadUInt16BigEndian(block[16..]);
    if (resolution > 2 || words == 0 || lumps == 0 || lines == 0)
      return false;

    // Lumps times lines is the picture's height; two 16-bit words can claim more than an int holds, no screen does.
    if ((long)lumps * lines > ushort.MaxValue)
      return false;

    // AMOS picture banks share the identifier; Deark tells them apart by these two words.
    var field14 = BinaryPrimitives.ReadUInt16BigEndian(block[14..]);
    if (field14 is >= 1 and <= 6 && BinaryPrimitives.ReadUInt16BigEndian(block[18..]) >= 8)
      return false;

    header = new(resolution, words, lumps, lines, BinaryPrimitives.ReadUInt32BigEndian(block[20..]), BinaryPrimitives.ReadUInt32BigEndian(block[24..]));
    return true;
  }

  /// <summary>Which stored byte and bit hold logical bit <paramref name="bit"/> of pixel (<paramref name="x"/>, <paramref name="y"/>).</summary>
  /// <remarks>The unpacked data is planes, then lumps, then byte columns, then the lines of a lump; the Picture Packer
  /// and DAJ layouts fold their pixels into that differently (Deark's render_stos_pp1, render_stos_pp3 and
  /// render_stos_med4plane).</remarks>
  internal static (int Index, int Shift) Address(Layout layout, int x, int y, int bit, int wordsWide, int lines, int linesPerLump) {
    var columns = wordsWide * 2;
    int plane, column, line = y;
    switch (layout) {
      case Layout.Pp1:
        plane = bit & 1;
        column = (x >> 4) * 4 + ((x >> 3) & 1) + 2 * (bit >> 1);
        break;
      case Layout.Pp3: {
        var n = (x & 31) >> 3;
        line = y >> 1;
        plane = n >> 1;
        column = (y & 1) * wordsWide + (x >> 5) * 2 + (n & 1);
        break;
      }
      case Layout.FourPlaneMedium:
        plane = ((x & 31) >> 4) * 2 + bit;
        column = (x >> 5) * 2 + ((x >> 3) & 1);
        break;
      default:
        plane = bit;
        column = x >> 3;
        break;
    }

    var index = plane * columns * lines + line / linesPerLump * columns * linesPerLump + column * linesPerLump + line % linesPerLump;
    return (index, 7 - (x & 7));
  }

  /// <summary>Expands the three streams into <paramref name="size"/> bytes, refusing a stream that runs into the next.</summary>
  internal static byte[] Unpack(ReadOnlySpan<byte> block, Header header, int size) {
    long picture = HeaderSize, run = header.RunOffset, point = header.PointOffset;
    if (run <= picture || point <= run || point >= block.Length)
      throw new InvalidDataException("STOS packed screen streams are not in picture, run, point order inside the data.");

    var pictureEnd = run;
    var runEnd = point;
    var pointBits = (long)(block.Length - point) * 8;
    if ((size + 7L) / 8 > pointBits)
      throw new InvalidDataException("STOS packed screen has fewer point bits than its size needs.");

    var output = new byte[size];
    var pictureByte = block[(int)picture++];
    var runByte = block[(int)run++];
    var bits = 0;
    var current = 0;
    var pointBit = 0L;
    for (var t = 0; t < size; ++t) {
      if (bits == 0) {
        if (((block[(int)(point + (pointBit >> 3))] >> (7 - (int)(pointBit & 7))) & 1) != 0) {
          if (run >= runEnd)
            throw new InvalidDataException("STOS packed screen run stream runs into the point stream.");
          runByte = block[(int)run++];
        }

        ++pointBit;
        current = runByte;
        bits = 8;
      }

      if ((current & 0x80) != 0) {
        if (picture >= pictureEnd)
          throw new InvalidDataException("STOS packed screen picture stream runs into the run stream.");
        pictureByte = block[(int)picture++];
      }

      current <<= 1;
      --bits;
      output[t] = pictureByte;
    }

    return output;
  }

  /// <summary>The three streams that expand to <paramref name="data"/>: a byte only where it changes, a run byte only
  /// where its eight bits change.</summary>
  internal static (byte[] Picture, byte[] Run, byte[] Point) Pack(ReadOnlySpan<byte> data) {
    var picture = new List<byte>(data.Length / 2 + 1) { data[0] };
    var runs = new List<byte>(data.Length / 64 + 1);
    var point = new byte[((data.Length + 7) / 8 + 7) / 8];
    var current = data[0];
    byte previousRun = 0;
    for (var group = 0; group * 8 < data.Length; ++group) {
      var runByte = 0;
      for (var k = 0; k < 8 && group * 8 + k < data.Length; ++k) {
        var value = data[group * 8 + k];
        if (value == current)
          continue;
        picture.Add(value);
        current = value;
        runByte |= 0x80 >> k;
      }

      if (group == 0) {
        runs.Add((byte)runByte);
      } else if (runByte != previousRun) {
        runs.Add((byte)runByte);
        point[group >> 3] |= (byte)(0x80 >> (group & 7));
      }

      previousRun = (byte)runByte;
    }

    return ([.. picture], [.. runs], point);
  }

  /// <summary>Reads the sixteen palette words as RGB, deciding ST or STE colours as Deark does; one plane is monochrome.</summary>
  internal static byte[] ReadPalette(ReadOnlySpan<byte> words, int bitsPerPixel) {
    bool bit3 = false, nibble3 = false;
    for (var i = 0; i < 16; ++i) {
      var word = BinaryPrimitives.ReadUInt16BigEndian(words[(i * 2)..]);
      bit3 |= (word & 0x0888) != 0;
      nibble3 |= (word & 0xF000) != 0;
    }

    var rgb = AtariStGraphics.ReadPalette(words, 0, 16, bit3 && !nibble3);
    if (bitsPerPixel == 1)
      return rgb[0] == 0 && rgb[1] == 0 && rgb[2] == 0 ? [0, 0, 0, 255, 255, 255] : [255, 255, 255, 0, 0, 0];
    return rgb.AsSpan(0, 3 << bitsPerPixel).ToArray();
  }

  /// <summary>An ST colour word for an RGB colour: the top three bits of each channel.</summary>
  internal static ushort ColorWord(byte red, byte green, byte blue) => (ushort)(((red >> 5) << 8) | ((green >> 5) << 4) | (blue >> 5));

  /// <summary>Lines in a lump: the largest divisor of the height up to 40, which is what STOS itself uses for 200.</summary>
  internal static int LinesPerLump(int lines) {
    for (var candidate = Math.Min(40, lines); candidate > 1; --candidate)
      if (lines % candidate == 0)
        return candidate;
    return 1;
  }
}
