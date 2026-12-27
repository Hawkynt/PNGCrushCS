using System;
using System.IO;
using FileFormat.Core;
using FileFormat.Embroidery;

namespace FileFormat.Toyota10o;

/// <summary>Reads the stitches out of a Toyota 10o embroidery file.</summary>
/// <remarks>
/// Converted from pyembroidery 1.5.1's <c>A10oReader.py</c> (MIT; see THIRD-PARTY-NOTICE.pyembroidery.txt in
/// Formats/Embroidery), so the stitch list read here is the one pyembroidery reads from the same bytes.
/// Control values and bit positions are copied exactly.
/// A record with an unknown control ends the design, as it does there.
/// </remarks>
public static class Toyota10oReader {

  public static Toyota10oFile FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    if (!file.Exists)
      throw new FileNotFoundException("Toyota 10o file not found.", file.FullName);

    return FromSpan(File.ReadAllBytes(file.FullName));
  }

  public static Toyota10oFile FromStream(Stream stream) => FromSpan(StreamBytes.ReadAll(stream));

  public static Toyota10oFile FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return FromSpan(data);
  }

  public static Toyota10oFile FromSpan(ReadOnlySpan<byte> data) {
    var output = new StitchListBuilder();
    for (var at = 0; at + 3 <= data.Length; at += 3) {
      var control = data[at];
      long y = -data[at + 1];
      long x = data[at + 2];
      if ((control & 0x20) != 0)
        x = -x;
      if ((control & 0x40) != 0)
        y = -y;

      if ((control & 0b1_1111) == 0) {
        output.Stitch(x, y);
        continue;
      }

      if ((control & 0b1_1111) == 0x10) {
        output.Move(x, y);
        continue;
      }

      if (control == 0x8A) // the start record
        continue;

      if (control == 0x85) {
        output.ColorChange();
        continue;
      }

      if (control == 0x82) {
        output.Stop();
        continue;
      }

      if (control == 0x81) {
        output.Trim();
        continue;
      }

      break; // 0x87 is the end record; anything else is not understood.
    }

    output.End();
    return new Toyota10oFile { Pattern = new EmbroideryPattern { Stitches = output.Stitches }.Validated("Toyota 10o") };
  }
}
