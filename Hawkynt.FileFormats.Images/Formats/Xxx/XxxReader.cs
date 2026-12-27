using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;
using FileFormat.MachineEmbroidery;

namespace FileFormat.Xxx;

/// <summary>Reads the stitches and palette out of a Singer / Compucon XXX embroidery file.</summary>
/// <remarks>
/// Converted from pyembroidery's <c>XxxReader.py</c> (MIT, see THIRD-PARTY-NOTICE.pyembroidery.txt),
/// so the stitch list and palette read here are the ones pyembroidery reads from the same bytes. It
/// is stricter where pyembroidery would fail or guess: stitches that run out before an end escape
/// (<c>7F 7F</c> or <c>7F 18</c>) are refused as truncated rather than raising an error.
/// </remarks>
public static class XxxReader {

  public static XxxFile FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    if (!file.Exists)
      throw new FileNotFoundException("XXX file not found.", file.FullName);

    return FromSpan(File.ReadAllBytes(file.FullName));
  }

  public static XxxFile FromStream(Stream stream) => FromSpan(StreamBytes.ReadAll(stream));

  public static XxxFile FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return FromSpan(data);
  }

  public static XxxFile FromSpan(ReadOnlySpan<byte> data) {
    if (data.Length < XxxFile.HeaderSize)
      throw new InvalidDataException($"Data too small for the {XxxFile.HeaderSize}-byte XXX header.");

    var colorCount = BinaryPrimitives.ReadUInt16LittleEndian(data[0x27..]);
    var stitches = _ReadStitches(data, out var at);
    if (!EmbroideryRenderer.Sews(stitches))
      throw new InvalidDataException("XXX carries no stitches.");

    // pyembroidery skips two bytes after the end escape, then reads big-endian 0x00RRGGBB entries
    // until it has the header's count or the file runs out.
    at += 2;
    var threads = new List<EmbroideryThread>();
    for (var i = 0; i < colorCount && at + 4 <= data.Length; ++i, at += 4)
      threads.Add(new EmbroideryThread((int)(BinaryPrimitives.ReadUInt32BigEndian(data[at..]) & 0xFFFFFF)));

    return new XxxFile {
      Stitches = stitches,
      Threads = threads,
      StatedStitchCount = BinaryPrimitives.ReadInt32LittleEndian(data[0x17..]),
    };
  }

  /// <summary>Whether the bytes are an XXX: true for a whole file that parses, false where the header cannot be one, null otherwise.</summary>
  /// <remarks>
  /// The format has no magic. Every sample and pyembroidery's writer leave header bytes 0x00-0x16
  /// and 0x1B-0x26 zero, which rules files out but cannot by itself rule one in. A whole file is
  /// claimed when its stitches reach an end escape, the header's stitch count is within
  /// <see cref="_CountSlack"/> of the entries read (writers disagree by a few on what they count),
  /// and the end offset at 0xFC is either the end escape's or zero (Wilcom writes zero).
  /// </remarks>
  internal static bool? Recognises(ReadOnlySpan<byte> data) {
    var zeros = Math.Min(data.Length, 0x27);
    for (var i = 0; i < zeros; ++i)
      if (i is < 0x17 or >= 0x1B && data[i] != 0)
        return false;

    if (data.Length < XxxFile.HeaderSize)
      return null;

    try {
      var stitches = _ReadStitches(data, out var at);
      var stated = BinaryPrimitives.ReadInt32LittleEndian(data[0x17..]);
      var endOffset = BinaryPrimitives.ReadInt32LittleEndian(data[0xFC..]);
      var sewn = 0;
      foreach (var stitch in stitches)
        if (stitch.Command == EmbroideryCommand.Stitch)
          ++sewn;

      return sewn > 0
             && Math.Abs((long)stated - (stitches.Count - 1)) <= _CountSlack
             && (endOffset == 0 || endOffset == at - 4)
        ? true : null;
    } catch (InvalidDataException) {
      return null;
    }
  }

  private const int _CountSlack = 8;

  /// <summary>pyembroidery's stitch loop from 0x100; <paramref name="end"/> is where the end escape finished.</summary>
  private static List<EmbroideryStitch> _ReadStitches(ReadOnlySpan<byte> data, out int end) {
    var stitches = new List<EmbroideryStitch>();
    var x = 0;
    var y = 0;
    var at = XxxFile.HeaderSize;

    void Add(EmbroideryCommand command, int dx, int dy) {
      x += dx;
      y += dy;
      stitches.Add(new(x, y, command));
    }

    void Need(ReadOnlySpan<byte> bytes, int position, int count) {
      if (position + count > bytes.Length)
        throw new InvalidDataException("XXX stitches are truncated: they run out before an end escape.");
    }

    while (true) {
      Need(data, at, 1);
      var b1 = data[at++];
      if (b1 is 0x7D or 0x7E) {
        // A long move; pyembroidery has only seen 0x7D.
        Need(data, at, 4);
        Add(EmbroideryCommand.Jump, BinaryPrimitives.ReadInt16LittleEndian(data[at..]), -BinaryPrimitives.ReadInt16LittleEndian(data[(at + 2)..]));
        at += 4;
        continue;
      }

      Need(data, at, 1);
      var b2 = data[at++];
      if (b1 != 0x7F) {
        Add(EmbroideryCommand.Stitch, (sbyte)b1, -(sbyte)b2);
        continue;
      }

      Need(data, at, 2);
      var dx = (int)(sbyte)data[at];
      var dy = -(sbyte)data[at + 1];
      at += 2;
      switch (b2) {
        case 0x01:
          Add(EmbroideryCommand.Jump, dx, dy);
          break;
        case 0x03:
          Add(EmbroideryCommand.Trim, 0, 0);
          if (dx != 0 || dy != 0)
            Add(EmbroideryCommand.Jump, dx, dy);
          break;
        case 0x08 or (>= 0x0A and <= 0x17):
          // The escape's distance is ignored, as pyembroidery ignores it.
          Add(EmbroideryCommand.ColorChange, 0, 0);
          break;
        case 0x7F or 0x18:
          Add(EmbroideryCommand.End, 0, 0);
          end = at;
          return stitches;
      }

      // Any other escape is skipped, as in pyembroidery.
    }
  }
}
