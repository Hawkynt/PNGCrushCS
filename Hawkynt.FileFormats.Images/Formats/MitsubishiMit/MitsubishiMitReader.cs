using System;
using System.IO;
using FileFormat.Core;
using FileFormat.Embroidery;

namespace FileFormat.MitsubishiMit;

/// <summary>Reads the stitches out of a Mitsubishi MIT embroidery file.</summary>
/// <remarks>
/// Converted from pyembroidery 1.5.1's <c>MitReader.py</c> (MIT; see THIRD-PARTY-NOTICE.pyembroidery.txt in
/// Formats/Embroidery), so the stitch list read here is the one pyembroidery reads from the same bytes.
/// Control values and bit positions are copied exactly.
/// The units are doubled into tenths of a millimetre as pyembroidery does. Its quirks are kept:
/// a colour change counts only after a run of control 0b0111, and control 0 ends the design where it
/// stands without ending the reading, so a file may carry more than one end.
/// </remarks>
public static class MitsubishiMitReader {

  public static MitsubishiMitFile FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    if (!file.Exists)
      throw new FileNotFoundException("Mitsubishi MIT file not found.", file.FullName);

    return FromSpan(File.ReadAllBytes(file.FullName));
  }

  public static MitsubishiMitFile FromStream(Stream stream) => FromSpan(StreamBytes.ReadAll(stream));

  public static MitsubishiMitFile FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return FromSpan(data);
  }

  public static MitsubishiMitFile FromSpan(ReadOnlySpan<byte> data) {
    var output = new StitchListBuilder();
    var previous = -1;
    for (var at = 0; at + 2 <= data.Length; at += 2) {
      var b0 = data[at];
      var b1 = data[at + 1];
      long x = (b0 & 0x1F) * 2;
      long y = -(b1 & 0x1F) * 2;
      if ((b0 & 0x80) != 0)
        x = -x;
      if ((b1 & 0x80) != 0)
        y = -y;

      var control = ((b0 & 0x60) >> 3) | ((b1 & 0x60) >> 5);
      switch (control) {
        case 0b1100:
          output.Move(x, y);
          break;
        case 0b1000:
          if (previous == 0b0111)
            output.ColorChange();
          break;
        case 0b0000:
          output.End();
          break;
        default:
          output.Stitch(x, y);
          break;
      }

      previous = control;
    }

    output.End();
    return new MitsubishiMitFile { Pattern = new EmbroideryPattern { Stitches = output.Stitches }.Validated("Mitsubishi MIT") };
  }
}
