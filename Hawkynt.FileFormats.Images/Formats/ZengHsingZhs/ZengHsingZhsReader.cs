using System;
using System.IO;
using FileFormat.Core;
using FileFormat.Embroidery;

namespace FileFormat.ZengHsingZhs;

/// <summary>Reads the stitches out of a Zeng Hsing ZHS embroidery file.</summary>
/// <remarks>
/// Converted from pyembroidery 1.5.1's <c>ZhsReader.py</c> (MIT; see THIRD-PARTY-NOTICE.pyembroidery.txt in
/// Formats/Embroidery), so the stitch list read here is the one pyembroidery reads from the same bytes.
/// Control values and bit positions are copied exactly.
/// The bit interleaving of the moves, the widening of a move of 63 or more by one, and the
/// record kinds pyembroidery leaves unmapped (which accumulate their move into the next) are kept
/// as they are there.
/// </remarks>
public static class ZengHsingZhsReader {

  public static ZengHsingZhsFile FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    if (!file.Exists)
      throw new FileNotFoundException("Zeng Hsing ZHS file not found.", file.FullName);

    return FromSpan(File.ReadAllBytes(file.FullName));
  }

  public static ZengHsingZhsFile FromStream(Stream stream) => FromSpan(StreamBytes.ReadAll(stream));

  public static ZengHsingZhsFile FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return FromSpan(data);
  }

  public static ZengHsingZhsFile FromSpan(ReadOnlySpan<byte> data) {
    if (data.Length < 0x17 || !data[..7].SequenceEqual("HSING11"u8))
      throw new InvalidDataException("Not a Zeng Hsing ZHS: the file does not begin with HSING11.");

    var stitchStart = System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(data[0x0F..]);
    var headerStart = System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(data[0x13..]);
    if (stitchStart > (uint)data.Length || headerStart > (uint)data.Length)
      throw new InvalidDataException("ZHS block offsets lie past the end of the file.");

    var threads = _ReadThreads(data[(int)headerStart..]);
    var stitches = _ReadStitches(data[(int)stitchStart..]);
    return new ZengHsingZhsFile { Pattern = new EmbroideryPattern { Stitches = stitches, Threads = threads }.Validated("Zeng Hsing ZHS") };
  }

  private static System.Collections.Generic.List<EmbroideryThread> _ReadThreads(ReadOnlySpan<byte> block) {
    var threads = new System.Collections.Generic.List<EmbroideryThread>();
    if (block.Length < 1)
      return threads;

    var count = block[0];
    var at = 1;
    for (var i = 0; i < count && at + 3 <= block.Length; ++i, at += 3)
      threads.Add(new(block[at] << 16 | block[at + 1] << 8 | block[at + 2]));

    if (at + 2 > block.Length)
      return threads;

    var length = block[at] | block[at + 1] << 8;
    at += 2;
    if (at + length > block.Length)
      return threads;

    string text;
    try {
      text = new System.Text.UTF8Encoding(false, true).GetString(block.Slice(at, length));
    } catch (System.Text.DecoderFallbackException) {
      return threads;
    }

    // "&$" opens each thread's entry and "&#" separates its chart, description and catalogue
    // number; the catalogue number carries two trailing characters that are not part of it.
    var entries = text.Split("&$");
    for (var i = 1; i < entries.Length && i - 1 < threads.Count; ++i) {
      var parts = entries[i].Split("&#");
      var thread = threads[i - 1];
      if (parts[0].Length > 0)
        thread = thread with { Chart = parts[0] };
      if (parts.Length > 1 && parts[1].Length > 0)
        thread = thread with { Description = parts[1] };
      if (parts.Length > 2 && parts[2].Length > 3)
        thread = thread with { Catalog = parts[2][..^2] };
      threads[i - 1] = thread;
    }

    return threads;
  }

  private static System.Collections.Generic.List<EmbroideryStitch> _ReadStitches(ReadOnlySpan<byte> data) {
    var output = new StitchListBuilder();
    long xx = 0, yy = 0;
    for (var at = 0; at + 3 <= data.Length; at += 3) {
      var control = data[at];
      if (control == 0x10) // a checksum
        continue;

      var b1 = data[at + 1];
      var b2 = data[at + 2];
      var x = _Move((b1 & 0b0101_0101) | (b2 & 0b1010_1010));
      var y = _Move((b2 & 0b0101_0101) | (b1 & 0b1010_1010));
      xx += x;
      yy += y;

      switch (control) {
        case 0x02:
          output.Stitch(xx, -yy);
          xx = yy = 0;
          continue;
        case 0x01:
          output.Move(xx, -yy);
          xx = yy = 0;
          continue;
        case 0x04:
          xx = yy = 0;
          output.ColorChange();
          continue;
        case 0x80:
          goto end;
      }
    }

  end:
    output.End();
    return output.Stitches;
  }

  private static int _Move(int bits) {
    int value = (sbyte)bits;
    if (value >= 63)
      ++value;
    if (value <= -63)
      --value;
    return value;
  }
}
