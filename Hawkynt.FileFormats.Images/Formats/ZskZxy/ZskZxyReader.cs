using System;
using System.IO;
using FileFormat.Core;
using FileFormat.Embroidery;

namespace FileFormat.ZskZxy;

/// <summary>Reads the stitches out of a ZSK ZXY embroidery file.</summary>
/// <remarks>
/// Converted from pyembroidery 1.5.1's <c>ZxyReader.py</c> (MIT; see THIRD-PARTY-NOTICE.pyembroidery.txt in
/// Formats/Embroidery), so the stitch list read here is the one pyembroidery reads from the same bytes.
/// Control values and bit positions are copied exactly.
/// pyembroidery skips the first block only. The EmbroidePy samples written by Wilcom and by the
/// "-me" producer follow it with one thread block per needle (<c>F0 00 49</c>, then <c>02 00</c>, the
/// needle and its RGB colour), which pyembroidery reads as stitches: their designs come out up to five
/// times their size and unlike the DSB and TBF of the same names. This reader skips every
/// <c>0xF0</c> block before the records, which leaves files without thread blocks read exactly as
/// pyembroidery reads them, and takes each needle's colour from its block; those colours are the
/// ones the TBF of the same design names.
/// </remarks>
public static class ZskZxyReader {

  private const byte _BlockMarker = 0xF0;

  public static ZskZxyFile FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    if (!file.Exists)
      throw new FileNotFoundException("ZSK ZXY file not found.", file.FullName);

    return FromSpan(File.ReadAllBytes(file.FullName));
  }

  public static ZskZxyFile FromStream(Stream stream) => FromSpan(StreamBytes.ReadAll(stream));

  public static ZskZxyFile FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return FromSpan(data);
  }

  public static ZskZxyFile FromSpan(ReadOnlySpan<byte> data) {
    if (data.Length < 3 || data[0] != _BlockMarker)
      throw new InvalidDataException("Not a ZSK ZXY: the file does not begin with a 0xF0 header block.");

    var threads = new System.Collections.Generic.SortedDictionary<int, EmbroideryThread>();
    var at = 0;
    while (at + 3 <= data.Length && data[at] == _BlockMarker) {
      var length = data[at + 1] << 8 | data[at + 2];
      var payload = data.Slice(at + 3, Math.Min(length, data.Length - at - 3));
      if (payload.Length >= 6 && payload[0] == 0x02 && payload[1] == 0x00 && payload[2] >= 1)
        threads[payload[2]] = new(payload[3] << 16 | payload[4] << 8 | payload[5]);
      at += 3 + length;
    }

    var output = new StitchListBuilder();
    for (; at + 3 <= data.Length; at += 3) {
      var control = data[at];
      long x = data[at + 1];
      long y = -data[at + 2];
      if ((control & 0x08) != 0)
        x = -x;
      if ((control & 0x04) != 0)
        y = -y;

      control &= unchecked((byte)~0x0C);
      if (control == 0) {
        output.Stitch(x, y);
        continue;
      }

      if ((control & 0x02) != 0) {
        output.Move(x, y);
        continue;
      }

      if ((control & 0x20) != 0) {
        if (data[at + 1] == 0xFF)
          break;

        output.NeedleChange(data[at + 2]);
      }
    }

    output.End();

    // Needles are numbered from one; a gap in the numbering keeps its place with a black thread.
    var list = new System.Collections.Generic.List<EmbroideryThread>();
    foreach (var (needle, thread) in threads) {
      while (list.Count < needle - 1)
        list.Add(new(0));
      list.Add(thread);
    }

    return new ZskZxyFile { Pattern = new EmbroideryPattern { Stitches = output.Stitches, Threads = list }.Validated("ZSK ZXY") };
  }
}
