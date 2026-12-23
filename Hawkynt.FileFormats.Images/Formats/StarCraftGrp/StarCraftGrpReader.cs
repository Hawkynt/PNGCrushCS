using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;

namespace FileFormat.StarCraftGrp;

/// <summary>Reads GRP sprite sheets, compressed or not, and the palette beside them.</summary>
/// <remarks>Converted from PyMS's <c>GRP.load</c> and <c>RLE.decompress_line</c> (MIT); see THIRD-PARTY-NOTICE.StarCraftGrp.txt.</remarks>
public static class StarCraftGrpReader {

  /// <summary>Reads the sheet and a palette of the same name beside it: a raw 768-byte <c>.pal</c> or a 1024-byte <c>.wpe</c>.</summary>
  public static StarCraftGrpFile FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    if (!file.Exists)
      throw new FileNotFoundException("GRP file not found.", file.FullName);

    var sheet = FromSpan(File.ReadAllBytes(file.FullName));
    var palette = _FindPalette(file);
    return palette == null ? sheet : sheet with { Palette = palette };
  }

  public static StarCraftGrpFile FromStream(Stream stream) => FromSpan(StreamBytes.ReadAll(stream));

  public static StarCraftGrpFile FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return FromSpan(data);
  }

  /// <summary>Reads run-length frames, and where any of them fails to decode reads the whole file as the uncompressed variant, as PyMS does.</summary>
  public static StarCraftGrpFile FromSpan(ReadOnlySpan<byte> data) {
    var (frameCount, width, height) = _ReadHeader(data);
    var frames = _Decode(data, frameCount, width, height, false, false) ?? _Decode(data, frameCount, width, height, true, false)
      ?? throw new InvalidDataException("GRP frames run past the end of the file in both the compressed and the uncompressed reading.");
    return new() {
      Width = width,
      Height = height,
      Uncompressed = frames.Uncompressed,
      Frames = frames.List,
    };
  }

  /// <summary>Whether the bytes are a GRP: a plausible header, and frames that either all decode as run-length rows or exactly fill the file as plain rows.</summary>
  public static bool IsValid(ReadOnlySpan<byte> data) {
    try {
      var (frameCount, width, height) = _ReadHeader(data);
      return _Decode(data, frameCount, width, height, false, true) != null || _Decode(data, frameCount, width, height, true, true) != null;
    } catch (InvalidDataException) {
      return false;
    }
  }

  private static (int Frames, int Width, int Height) _ReadHeader(ReadOnlySpan<byte> data) {
    if (data.Length < StarCraftGrpFile.HeaderSize + StarCraftGrpFile.FrameEntrySize)
      throw new InvalidDataException("Data too small for a GRP header and one frame.");

    var frames = data[0] | data[1] << 8;
    var width = data[2] | data[3] << 8;
    var height = data[4] | data[5] << 8;
    if (frames is < 1 or > StarCraftGrpFile.MaxFrames)
      throw new InvalidDataException($"GRP frame count {frames} is outside 1..2400.");

    if (width is < 1 or > StarCraftGrpFile.MaxSide || height is < 1 or > StarCraftGrpFile.MaxSide)
      throw new InvalidDataException($"GRP canvas {width}x{height} is outside 1x1..256x256.");

    if (StarCraftGrpFile.HeaderSize + frames * StarCraftGrpFile.FrameEntrySize > data.Length)
      throw new InvalidDataException("GRP frame table runs past the end of the file.");

    return (frames, width, height);
  }

  private static (List<StarCraftGrpFrame> List, bool Uncompressed)? _Decode(ReadOnlySpan<byte> data, int frameCount, int width, int height, bool uncompressed, bool strict) {
    // A structural check keeps nothing, so it decodes every row into one scratch row.
    var frames = new List<StarCraftGrpFrame>(strict ? 0 : frameCount);
    Span<byte> scratch = stackalloc byte[StarCraftGrpFile.MaxSide];
    var end = 0L;
    for (var f = 0; f < frameCount; ++f) {
      var entry = data.Slice(StarCraftGrpFile.HeaderSize + f * StarCraftGrpFile.FrameEntrySize, StarCraftGrpFile.FrameEntrySize);
      int x = entry[0], y = entry[1], boxWidth = entry[2], lines = entry[3];
      var offset = (long)BinaryPrimitives.ReadUInt32LittleEndian(entry[4..]);
      if (x > width || y > height)
        return null;

      // A box reaching past the canvas is cut to it, as the game and PyMS do.
      boxWidth = Math.Min(boxWidth, width - x);
      lines = Math.Min(lines, height - y);
      if (uncompressed) {
        // Rows are the stored width apart even where the box is cut to the canvas.
        var stored = entry[2];
        var rowsEnd = offset + (long)stored * entry[3];
        if (lines > 0 && offset + (long)stored * (lines - 1) + boxWidth > data.Length)
          return null;

        if (strict) {
          end = Math.Max(end, lines == 0 ? end : rowsEnd);
          continue;
        }

        var plain = new byte[boxWidth * lines];
        for (var row = 0; row < lines; ++row)
          data.Slice((int)(offset + (long)row * stored), boxWidth).CopyTo(plain.AsSpan(row * boxWidth));

        frames.Add(new(x, y, boxWidth, lines, plain));
        continue;

      }

      if (lines > 0 && offset + 2L * lines > data.Length)
        return null;

      var pixels = strict ? [] : new byte[boxWidth * lines];
      for (var row = 0; row < lines; ++row) {
        var at = (int)offset + 2 * row;
        var lineStart = offset + (data[at] | data[at + 1] << 8);
        var target = strict ? scratch[..boxWidth] : pixels.AsSpan(row * boxWidth, boxWidth);
        if (lineStart >= data.Length || !DecompressLine(data[(int)lineStart..], target))
          return null;
      }

      if (!strict)
        frames.Add(new(x, y, boxWidth, lines, pixels));
    }

    // Nothing marks the uncompressed variant, so only rows that fill the file to its end are taken as its proof.
    if (strict && uncompressed && end != data.Length)
      return null;

    return (frames, uncompressed);
  }

  /// <summary>Expands one run-length row: <c>0x80|n</c> is n transparent pixels, <c>0x40|n</c> repeats the next byte n times, any other n copies n bytes.</summary>
  /// <returns>False where the row runs off the end of the data; a row that overshoots is cut to the box, as PyMS cuts it.</returns>
  internal static bool DecompressLine(ReadOnlySpan<byte> data, Span<byte> line) {
    var filled = 0;
    var at = 0;
    while (filled < line.Length) {
      if (at >= data.Length)
        return false;

      var code = data[at++];
      int count;
      if ((code & 0x80) != 0) {
        count = Math.Min(code & 0x7F, line.Length - filled);
        line.Slice(filled, count).Clear();
      } else if ((code & 0x40) != 0) {
        if (at >= data.Length)
          return false;

        count = Math.Min(code & 0x3F, line.Length - filled);
        line.Slice(filled, count).Fill(data[at++]);
      } else {
        // PyMS takes what bytes there are of a final literal run; only the ones the row needs must exist.
        count = Math.Min(code, line.Length - filled);
        if (at + count > data.Length)
          return false;

        data.Slice(at, count).CopyTo(line[filled..]);
        at += code;
      }

      filled += count;
    }

    return true;
  }

  private static byte[]? _FindPalette(FileInfo file) {
    foreach (var (extension, stride) in ((string, int)[])[(".pal", 3), (".PAL", 3), (".wpe", 4), (".WPE", 4)]) {
      var candidate = new FileInfo(Path.ChangeExtension(file.FullName, extension));
      if (!candidate.Exists || candidate.Length != 256 * stride)
        continue;

      var bytes = File.ReadAllBytes(candidate.FullName);
      var palette = new byte[768];
      for (var i = 0; i < 256; ++i)
        bytes.AsSpan(i * stride, 3).CopyTo(palette.AsSpan(i * 3));

      return palette;
    }

    return null;
  }
}
