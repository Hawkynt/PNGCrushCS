using System;
using System.IO;
using FileFormat.Core;
using FileFormat.Embroidery;

namespace FileFormat.Toyota100;

/// <summary>Reads the stitches out of a Toyota 100 embroidery file.</summary>
/// <remarks>
/// Converted from pyembroidery 1.5.1's <c>A100Reader.py</c> (MIT; see THIRD-PARTY-NOTICE.pyembroidery.txt in
/// Formats/Embroidery), so the stitch list read here is the one pyembroidery reads from the same bytes.
/// Control values and bit positions are copied exactly.
/// Its sign-and-magnitude reading is kept exactly: a magnitude byte above 0x80 is negative, so
/// 0x80 itself reads as +128.
/// </remarks>
public static class Toyota100Reader {

  public static Toyota100File FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    if (!file.Exists)
      throw new FileNotFoundException("Toyota 100 file not found.", file.FullName);

    return FromSpan(File.ReadAllBytes(file.FullName));
  }

  public static Toyota100File FromStream(Stream stream) => FromSpan(StreamBytes.ReadAll(stream));

  public static Toyota100File FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return FromSpan(data);
  }

  public static Toyota100File FromSpan(ReadOnlySpan<byte> data) {
    var output = new StitchListBuilder();
    for (var at = 0; at + 4 <= data.Length; at += 4) {
      int x = data[at + 2];
      int y = data[at + 3];
      if (x > 0x80)
        x = -(x - 0x80);
      if (y > 0x80)
        y = -(y - 0x80);

      if (data[at] == 0x61)
        output.Stitch(x, -y);
      else if ((data[at] & 0x01) != 0)
        output.Move(x, -y);
      else
        output.ColorChange();
    }

    output.End();
    return new Toyota100File { Pattern = new EmbroideryPattern { Stitches = output.Stitches }.Validated("Toyota 100") };
  }
}
