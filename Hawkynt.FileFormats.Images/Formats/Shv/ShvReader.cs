using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Text;
using FileFormat.Dst;

namespace FileFormat.Shv;

/// <summary>Reads Husqvarna Viking SHV embroidery files.</summary>
/// <remarks>
/// Converted from pyembroidery's <c>ShvReader.py</c> (MIT), whose stitch list it reproduces entry
/// for entry. A record is two bytes, a signed X and Y step, sewn or, after a jump marker, moved.
/// <c>80 01</c> is followed by an absolute-sized 16-bit big-endian X and Y move and starts jumping;
/// <c>80 02</c> stops jumping; <c>80 03</c> does nothing. The colour table says how many records
/// each thread owns (a jump marker and its move count three), and a colour change is inserted each
/// time a thread's count is used up. Where pyembroidery would stop with a Python error — no colour
/// table, a jump cut short by the end of the file — this refuses the file.
/// </remarks>
public static class ShvReader {

  public static ShvFile FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    if (!file.Exists)
      throw new FileNotFoundException("SHV file not found.", file.FullName);

    return FromSpan(File.ReadAllBytes(file.FullName));
  }

  public static ShvFile FromStream(Stream stream) => FromSpan(StreamBytes.ReadAll(stream));

  public static ShvFile FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return FromSpan(data);
  }

  /// <summary>Whether the first 86 bytes are printable ASCII opening with a known banner sentence.</summary>
  internal static bool LooksLikeBanner(ReadOnlySpan<byte> header) {
    if (header.Length < ShvFile.BannerLength)
      return false;

    foreach (var b in header[..ShvFile.BannerLength])
      if (b is < 0x20 or > 0x7E)
        return false;

    var text = Encoding.ASCII.GetString(header[..ShvFile.BannerLength]);
    foreach (var opening in ShvFile.BannerOpenings)
      if (text.StartsWith(opening, StringComparison.Ordinal))
        return true;

    return false;
  }

  public static ShvFile FromSpan(ReadOnlySpan<byte> data) {
    if (!LooksLikeBanner(data))
      throw new InvalidDataException("Not an SHV: the file does not open with an SHV text banner.");

    var at = ShvFile.BannerLength;
    var nameLength = _Byte(data, at++);
    if (at + nameLength + 2 > data.Length)
      throw new InvalidDataException("SHV name runs past the end of the file.");

    var name = Encoding.Latin1.GetString(data.Slice(at, nameLength));
    at += nameLength;
    var previewWidth = data[at++];
    var previewHeight = data[at++];
    at += 4 + (previewHeight + 1) / 2 * previewWidth;

    var colorCount = _Byte(data, at++);
    if (colorCount == 0)
      throw new InvalidDataException("SHV has an empty colour table.");

    at += 18;
    if (at + colorCount * 14L > data.Length)
      throw new InvalidDataException("SHV colour table runs past the end of the file.");

    var threads = new DstThread[colorCount];
    var counts = new long[colorCount];
    for (var i = 0; i < colorCount; ++i) {
      counts[i] = BinaryPrimitives.ReadUInt32BigEndian(data[at..]);
      threads[i] = ShvThreadChart.Threads[data[at + 4] % ShvThreadChart.Threads.Length];
      at += 14;
    }

    at -= 2;
    var stitches = _Records(data, at, counts);
    if (!DstRenderer.Sews(stitches))
      throw new InvalidDataException("SHV carries no stitches.");

    StitchPicture.RequireDrawable(stitches, "SHV");
    return new ShvFile {
      Banner = Encoding.ASCII.GetString(data[..ShvFile.BannerLength]),
      Name = name,
      PreviewSize = (previewWidth, previewHeight),
      StitchesPerThread = counts,
      Stitches = stitches,
      Threads = threads,
    };
  }

  private static List<DstStitch> _Records(ReadOnlySpan<byte> data, int at, long[] counts) {
    var stitches = new List<DstStitch>();
    var x = 0;
    var y = 0;
    var jumping = false;
    var sinceChange = 0L;
    var thread = 0;
    var budget = counts[0];

    while (at + 1 < data.Length) {
      var b0 = data[at];
      var b1 = data[at + 1];
      at += 2;

      if (sinceChange >= budget) {
        stitches.Add(new(x, y, DstCommand.ColorChange));
        sinceChange = 0;
        ++thread;
        budget = thread < counts.Length ? counts[thread] : uint.MaxValue;
      }

      if (b0 == 0x80) {
        ++sinceChange;
        if (b1 == 3)
          continue;

        if (b1 == 2) {
          jumping = false;
          continue;
        }

        if (b1 == 1) {
          if (at + 4 > data.Length)
            throw new InvalidDataException("SHV jump runs past the end of the file.");

          sinceChange += 2;
          x += BinaryPrimitives.ReadInt16BigEndian(data[at..]);
          y += BinaryPrimitives.ReadInt16BigEndian(data[(at + 2)..]);
          at += 4;
          jumping = true;
          stitches.Add(new(x, y, DstCommand.Jump));
          continue;
        }
      }

      ++sinceChange;
      x += (sbyte)b0;
      y += (sbyte)b1;
      stitches.Add(new(x, y, jumping ? DstCommand.Jump : DstCommand.Stitch));
    }

    stitches.Add(new(x, y, DstCommand.End));
    return stitches;
  }

  private static int _Byte(ReadOnlySpan<byte> data, int at)
    => at < data.Length ? data[at] : throw new InvalidDataException("SHV header runs past the end of the file.");
}
