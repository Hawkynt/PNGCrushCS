using System;
using System.IO;
using FileFormat.Core;
using FileFormat.Embroidery;

namespace FileFormat.AmecoNew;

/// <summary>Reads the stitches out of an Ameco NEW embroidery file.</summary>
/// <remarks>
/// Converted from pyembroidery 1.5.1's <c>NewReader.py</c> (MIT; see THIRD-PARTY-NOTICE.pyembroidery.txt in
/// Formats/Embroidery), so the stitch list read here is the one pyembroidery reads from the same bytes.
/// Control values and bit positions are copied exactly.
/// As there, a record whose control is not understood is skipped rather than ending the design.
/// </remarks>
public static class AmecoNewReader {

  public static AmecoNewFile FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    if (!file.Exists)
      throw new FileNotFoundException("Ameco NEW file not found.", file.FullName);

    return FromSpan(File.ReadAllBytes(file.FullName));
  }

  public static AmecoNewFile FromStream(Stream stream) => FromSpan(StreamBytes.ReadAll(stream));

  public static AmecoNewFile FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return FromSpan(data);
  }

  public static AmecoNewFile FromSpan(ReadOnlySpan<byte> data) {
    if (data.Length < 2)
      throw new InvalidDataException("Data too small for the NEW stitch count.");

    var output = new StitchListBuilder();
    for (var at = 2; at + 3 <= data.Length; at += 3) {
      long x = data[at];
      long y = -data[at + 1];
      var control = data[at + 2];
      if ((control & 0b0100_0000) != 0)
        x = -x;
      if ((control & 0b0010_0000) != 0)
        y = -y;

      control &= 0b0001_1111;
      if (control == 0) {
        output.Stitch(x, y);
        continue;
      }

      if (control == 0b0001_0001)
        break;

      if ((control & 0b0000_0010) != 0)
        output.ColorChange();
      else if ((control & 0b0000_0001) != 0)
        output.Move(x, y);
    }

    output.End();
    return new AmecoNewFile { Pattern = new EmbroideryPattern { Stitches = output.Stitches }.Validated("Ameco NEW") };
  }
}
