using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FileFormat.Core;
using Hawkynt.FileFormats.Images;

namespace Crush.Viewer.Tests;

/// <summary>A small picture written in every format the registry can write, and broken copies of it.</summary>
/// <remarks>
/// The picture is four flat quadrants of different colours — red, green, blue and white from the top
/// left — so a thumbnail that comes out mirrored, turned, squeezed or with its channels swapped shows
/// it in the mean colour of each quarter, whatever the format did to the detail.
/// </remarks>
internal static class FormatSamples {

  /// <summary>The colours of the quadrants, top left, top right, bottom left, bottom right, as (R, G, B).</summary>
  internal static readonly (byte R, byte G, byte B)[] Quadrants = [(220, 40, 40), (40, 200, 40), (40, 40, 220), (240, 240, 240)];

  /// <summary>Every format with a writer, in a stable order.</summary>
  internal static IEnumerable<FormatEntry> Writable() => FormatRegistry.SupportedWriteFormats.OrderBy(e => e.Format.ToString());

  /// <summary>The quadrant picture at <paramref name="width"/> by <paramref name="height"/>, indexed when the format takes fewer than 256 colours.</summary>
  internal static RawImage Picture(int width, int height, int colours = int.MaxValue) {
    var quadrant = new byte[width * height];
    for (var y = 0; y < height; ++y)
    for (var x = 0; x < width; ++x)
      quadrant[y * width + x] = (byte)((y * 2 >= height ? 2 : 0) + (x * 2 >= width ? 1 : 0));

    if (colours < 256) {
      // Two colours cannot hold four quadrants; black and white on the diagonals still shows a turn.
      var palette = colours >= 4
        ? Quadrants.SelectMany(c => new[] { c.R, c.G, c.B }).ToArray()
        : [255, 255, 255, 0, 0, 0];
      var pixels = colours >= 4 ? quadrant : quadrant.Select(q => (byte)(q is 0 or 3 ? 0 : 1)).ToArray();
      return new() {
        Width = width, Height = height, Format = PixelFormat.Indexed8, PixelData = pixels,
        Palette = palette, PaletteCount = palette.Length / 3,
      };
    }

    var rgba = new byte[width * height * 4];
    for (var i = 0; i < quadrant.Length; ++i) {
      var (r, g, b) = Quadrants[quadrant[i]];
      rgba[i * 4] = r;
      rgba[i * 4 + 1] = g;
      rgba[i * 4 + 2] = b;
      rgba[i * 4 + 3] = 255;
    }

    return new() { Width = width, Height = height, Format = PixelFormat.Rgba32, PixelData = rgba };
  }

  /// <summary>Sizes and colour counts to try for a format, the one it most likely takes first.</summary>
  /// <param name="entry">The format.</param>
  /// <param name="width">The width to try where the format takes any.</param>
  /// <param name="height">The height to try where the format takes any.</param>
  internal static IEnumerable<(int Width, int Height, int Colours)> Cases(FormatEntry entry, int width = 64, int height = 40) {
    var seen = new HashSet<(int, int, int)>();
    foreach (var mode in entry.VideoModes ?? [])
    foreach (var (widths, heights) in mode.Dimensions)
    foreach (var w in _Candidates(widths, width))
    foreach (var h in _Candidates(heights, height)) {
      if ((long)w * h is <= 0 or > 4096L * 4096L)
        continue;

      var colours = mode.MaxColourCount;
      if (seen.Add((w, h, colours)))
        yield return (w, h, colours);
    }

    if (seen.Add((width, height, int.MaxValue)))
      yield return (width, height, int.MaxValue);
    if (seen.Add((320, 200, int.MaxValue)))
      yield return (320, 200, int.MaxValue);
  }

  private static IEnumerable<int> _Candidates(IntegerRange range, int whenUnbounded) {
    if (range.Min == 1 && range.Max == int.MaxValue) {
      yield return whenUnbounded;
      yield break;
    }

    var preferred = range.SnapToValid(whenUnbounded);
    yield return preferred;
    if (range.Min != preferred)
      yield return range.Min;
  }

  /// <summary>Writes the quadrant picture as <paramref name="entry"/>'s format into <paramref name="folder"/>.</summary>
  /// <returns>The file and the picture written into it, or <c>null</c> when the writer took none of the cases.</returns>
  internal static (FileInfo File, RawImage Source)? Write(FormatEntry entry, DirectoryInfo folder, string stem = "sample", int width = 64, int height = 40) {
    folder.Create();
    foreach (var (w, h, colours) in Cases(entry, width, height).Take(4)) {
      var source = Picture(w, h, colours);
      var file = new FileInfo(Path.Combine(folder.FullName, stem + entry.PrimaryExtension));
      try {
        if (FormatRegistry.Write(source, entry.Format, file)) {
          file.Refresh();
          if (file.Exists && file.Length > 0)
            return (file, source);
        }
      } catch (Exception) {
        // The writer did not take this size or colour count; the next case may suit it.
      }
    }

    return null;
  }

  /// <summary>Broken copies of a well-formed file: cut short, bits flipped, regions zeroed, header fields made absurd.</summary>
  internal static IEnumerable<(string Name, byte[] Bytes)> Corruptions(byte[] good, int width, int height, int seed) {
    yield return ("empty", []);
    if (good.Length > 16)
      yield return ("header-only", good[..16]);
    yield return ("half", good[..(good.Length / 2)]);
    if (good.Length > 1)
      yield return ("last-byte-missing", good[..^1]);

    var random = new Random(seed);
    for (var trial = 0; trial < 3; ++trial) {
      var flipped = (byte[])good.Clone();
      for (var i = 0; i < 8; ++i) {
        var at = random.Next(flipped.Length);
        flipped[at] ^= (byte)(1 << random.Next(8));
      }

      yield return ($"bit-flips-{trial}", flipped);
    }

    if (good.Length > 8) {
      var zeroed = (byte[])good.Clone();
      Array.Clear(zeroed, good.Length / 3, Math.Max(1, good.Length / 4));
      yield return ("zeroed-middle", zeroed);
    }

    // A size field wherever the picture's width or height turns up near the start, in any of the
    // usual encodings, set to nothing, to the largest value and to minus one.
    var head = Math.Min(good.Length, 1024);
    var fields = 0;
    foreach (var (value, label) in new[] { (width, "width"), (height, "height") })
    foreach (var (size, bigEndian) in new[] { (2, false), (2, true), (4, false), (4, true) }) {
      for (var at = 0; at + size <= head && fields < 8; ++at) {
        if (_ReadAt(good, at, size, bigEndian) != value)
          continue;

        foreach (var (absurd, what) in new[] { (0L, "0"), (size == 2 ? 0x7FFFL : 0x7FFFFFFFL, "max"), (-1L, "minus-1") }) {
          var bytes = (byte[])good.Clone();
          _WriteAt(bytes, at, size, bigEndian, absurd);
          yield return ($"{label}-{what}@{at}/{size}{(bigEndian ? "be" : "le")}", bytes);
        }

        ++fields;
        break;
      }
    }

    // Every early word set to all ones: counts, lengths and offsets that run far past the end.
    for (var at = 0; at + 4 <= Math.Min(good.Length, 32); at += 4) {
      var bytes = (byte[])good.Clone();
      bytes.AsSpan(at, 4).Fill(0xFF);
      yield return ($"ones@{at}", bytes);
    }
  }

  private static long _ReadAt(byte[] data, int at, int size, bool bigEndian) => size == 2
    ? bigEndian ? BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(at)) : BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(at))
    : bigEndian ? BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(at)) : BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(at));

  private static void _WriteAt(byte[] data, int at, int size, bool bigEndian, long value) {
    if (size == 2) {
      if (bigEndian)
        BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(at), (ushort)value);
      else
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(at), (ushort)value);
    } else if (bigEndian)
      BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(at), (uint)value);
    else
      BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(at), (uint)value);
  }
}
