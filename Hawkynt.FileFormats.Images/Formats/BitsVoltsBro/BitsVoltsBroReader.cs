using System;
using System.IO;
using FileFormat.Core;
using FileFormat.Embroidery;

namespace FileFormat.BitsVoltsBro;

/// <summary>Reads the stitches out of a Bits & Volts BRO embroidery file.</summary>
/// <remarks>
/// Converted from pyembroidery 1.5.1's <c>BroReader.py</c> (MIT; see THIRD-PARTY-NOTICE.pyembroidery.txt in
/// Formats/Embroidery), so the stitch list read here is the one pyembroidery reads from the same bytes.
/// Control values and bit positions are copied exactly.
/// </remarks>
public static class BitsVoltsBroReader {

  /// <summary>Where the stitch records start.</summary>
  public const int HeaderSize = 0x100;

  public static BitsVoltsBroFile FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    if (!file.Exists)
      throw new FileNotFoundException("Bits & Volts BRO file not found.", file.FullName);

    return FromSpan(File.ReadAllBytes(file.FullName));
  }

  public static BitsVoltsBroFile FromStream(Stream stream) => FromSpan(StreamBytes.ReadAll(stream));

  public static BitsVoltsBroFile FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return FromSpan(data);
  }

  public static BitsVoltsBroFile FromSpan(ReadOnlySpan<byte> data) {
    if (data.Length < HeaderSize)
      throw new InvalidDataException($"Data too small for the {HeaderSize}-byte BRO header.");

    var output = new StitchListBuilder();
    var at = HeaderSize;
    while (at + 2 <= data.Length) {
      var b0 = data[at];
      var b1 = data[at + 1];
      at += 2;
      if (b0 != 0x80) {
        output.Stitch((sbyte)b0, -(sbyte)b1);
        continue;
      }

      if (at >= data.Length)
        break;

      var control = data[at++];
      if (control == 0x00)
        continue;
      if (control is 0x02 or 0xE0)
        break;

      if (control is 0x7E or 0x03 or (> 0xE0 and < 0xF0)) {
        if (at + 4 > data.Length)
          break;

        if (control > 0xE0)
          output.NeedleChange(control - 0xE0);

        long x = (short)(data[at] | data[at + 1] << 8);
        long y = (short)(data[at + 2] | data[at + 3] << 8);
        at += 4;
        output.Move(x, -y);
        continue;
      }

      break;
    }

    output.End();
    return new BitsVoltsBroFile { Pattern = new EmbroideryPattern { Stitches = output.Stitches }.Validated("BRO") };
  }
}
