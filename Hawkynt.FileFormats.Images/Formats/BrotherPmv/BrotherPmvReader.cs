using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using FileFormat.Dst;

namespace FileFormat.BrotherPmv;

/// <summary>Reads Brother PMV stitch patterns.</summary>
/// <remarks>
/// Converted from pyembroidery's <c>PmvReader.py</c> (MIT). From 0x64, blocks of a 16-bit point count
/// and a 16-bit length; a length of 256 or more ends the points, a count of zero skips to the next
/// block header. Each point is an X byte, a six-bit signed step added to the running X, and a Y byte,
/// a five-bit signed offset from the seam (17–31 are negative, 16 is +16), stored pointing up. Where
/// pyembroidery would fail on a point cut short by the end of the file, this refuses the file.
/// </remarks>
public static class BrotherPmvReader {

  public static BrotherPmvFile FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    if (!file.Exists)
      throw new FileNotFoundException("PMV file not found.", file.FullName);

    return FromSpan(File.ReadAllBytes(file.FullName));
  }

  public static BrotherPmvFile FromStream(Stream stream) => FromSpan(StreamBytes.ReadAll(stream));

  public static BrotherPmvFile FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return FromSpan(data);
  }

  public static BrotherPmvFile FromSpan(ReadOnlySpan<byte> data) {
    if (data.Length < BrotherPmvFile.HeaderSize)
      throw new InvalidDataException("Data too small for a PMV header.");
    if (data[0] != (byte)'#' || data[1] != (byte)'P' || data[2] != (byte)'M' || data[3] != (byte)'V')
      throw new InvalidDataException("Not a PMV: the file does not begin with #PMV.");

    var stitches = new List<DstStitch>();
    var at = BrotherPmvFile.HeaderSize;
    var runningX = 0;
    var terminated = false;
    while (at + 4 <= data.Length) {
      var count = BinaryPrimitives.ReadUInt16LittleEndian(data[at..]);
      var length = BinaryPrimitives.ReadUInt16LittleEndian(data[(at + 2)..]);
      at += 4;
      if (length >= 256) {
        terminated = true;
        break;
      }

      if (at + count * 2L > data.Length)
        throw new InvalidDataException("PMV points run past the end of the file.");

      for (var i = 0; i < count; ++i) {
        int x = data[at++];
        int y = data[at++];
        if (y > 16)
          y -= 32;
        if (x > 32)
          x -= 64;

        stitches.Add(new(runningX + x, -y, DstCommand.Stitch));
        runningX += x;
      }
    }

    if (terminated)
      stitches.Add(new(stitches.Count == 0 ? 0 : stitches[^1].X, stitches.Count == 0 ? 0 : stitches[^1].Y, DstCommand.End));

    if (!DstRenderer.Sews(stitches))
      throw new InvalidDataException("PMV carries no stitches.");

    StitchPicture.RequireDrawable(stitches, "PMV");
    return new BrotherPmvFile { Stitches = stitches };
  }
}
