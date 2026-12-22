using System;
using System.Buffers.Binary;
using System.IO;

namespace FileFormat.Nitro2D;

/// <summary>Reads NSCR screens, LZ-compressed ones included.</summary>
public static class NscrReader {

  private const int _SCRN_HEADER = 0x0C;

  /// <summary>Reads the file and the <c>.ncgr</c> and <c>.nclr</c> of the same name beside it, when they are there.</summary>
  public static NscrFile FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    var result = FromSpan(File.ReadAllBytes(file.FullName));
    NcgrFile? character = null;
    if (NitroG2d.ReadSibling(file, ".ncgr") is { } chars)
      try {
        character = NcgrReader.FromSpan(chars);
      } catch (InvalidDataException) {
      }

    var palette = NitroG2d.ReadSibling(file, ".nclr") is { } colors ? NcgrReader._TryPalette(colors) : null;
    return result with { Character = character, Palette = palette };
  }

  public static NscrFile FromSpan(ReadOnlySpan<byte> data) {
    var file = NitroG2d.Open(data, NscrFile.Magic);
    var (start, length) = NitroG2d.RequireSection(file, "SCRN", _SCRN_HEADER);
    var body = file.AsSpan(start, length);

    var width = BinaryPrimitives.ReadUInt16LittleEndian(body);
    var height = BinaryPrimitives.ReadUInt16LittleEndian(body[2..]);
    var colorMode = BinaryPrimitives.ReadUInt16LittleEndian(body[4..]);
    var format = BinaryPrimitives.ReadUInt16LittleEndian(body[6..]);
    long size = BinaryPrimitives.ReadUInt32LittleEndian(body[8..]);
    if (format > NscrFile.FormatAffineExtended)
      throw new InvalidDataException($"Screen format {format} is not text (0), affine (1) or extended affine (2).");

    if (colorMode > NscrFile.ColorMode256x16)
      throw new InvalidDataException($"Colour mode {colorMode} is not 16×16 (0), 256×1 (1) or 256×16 (2).");

    var tilesX = width / 8;
    var tilesY = height / 8;
    if (tilesX == 0 || tilesY == 0)
      throw new InvalidDataException($"A {width}×{height} screen holds no whole tile.");

    var entrySize = format == NscrFile.FormatAffine ? 1 : 2;
    var count = (long)tilesX * tilesY;
    if (count * entrySize > Math.Min(size, length - _SCRN_HEADER))
      throw new InvalidDataException($"A {tilesX}×{tilesY}-tile screen needs {count * entrySize} bytes of map; the file holds {Math.Min(size, length - _SCRN_HEADER)}.");

    var map = body[_SCRN_HEADER..];
    var entries = new ushort[count];
    if (format == NscrFile.FormatAffine)
      for (var i = 0; i < entries.Length; ++i)
        entries[i] = map[i];
    else if (format == NscrFile.FormatText)
      // Text screens wider or taller than 256 pixels are stored in 32×32-tile panels, as the hardware reads them.
      for (var i = 0; i < entries.Length; ++i)
        entries[Panels.Position(i, tilesX, tilesY)] = BinaryPrimitives.ReadUInt16LittleEndian(map[(i * 2)..]);
    else
      for (var i = 0; i < entries.Length; ++i)
        entries[i] = BinaryPrimitives.ReadUInt16LittleEndian(map[(i * 2)..]);

    return new() {
      Version = BinaryPrimitives.ReadUInt16LittleEndian(file.AsSpan(6)),
      Width = width,
      Height = height,
      ColorMode = colorMode,
      ScreenFormat = format,
      Entries = entries,
    };
  }
}

/// <summary>The order of a text screen's map: 32×32-tile panels left to right, then top to bottom, each row by row.</summary>
internal static class Panels {

  /// <summary>The position, row by row across the whole screen, of the <paramref name="stored"/>-th stored entry.</summary>
  public static int Position(int stored, int tilesX, int tilesY) {
    var panelsX = (tilesX + 31) / 32;
    var panel = 0;
    var remaining = stored;
    // Walk whole panels; edge panels are narrower or shorter where the screen ends.
    while (true) {
      var px = panel % panelsX;
      var py = panel / panelsX;
      var panelWidth = Math.Min(32, tilesX - px * 32);
      var panelHeight = Math.Min(32, tilesY - py * 32);
      if (remaining < panelWidth * panelHeight)
        return (py * 32 + remaining / panelWidth) * tilesX + px * 32 + remaining % panelWidth;

      remaining -= panelWidth * panelHeight;
      ++panel;
    }
  }
}
