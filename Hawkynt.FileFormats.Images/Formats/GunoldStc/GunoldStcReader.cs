using System;
using System.IO;
using FileFormat.Core;
using FileFormat.Embroidery;

namespace FileFormat.GunoldStc;

/// <summary>Reads the stitches out of a Gunold STC embroidery file.</summary>
/// <remarks>
/// Converted from pyembroidery 1.5.1's <c>StcReader.py</c> (MIT; see THIRD-PARTY-NOTICE.pyembroidery.txt in
/// Formats/Embroidery), so the stitch list read here is the one pyembroidery reads from the same bytes.
/// Control values and bit positions are copied exactly.
/// Every control other than stitch (1), move (0) and end (25) is a needle change to
/// control minus 2, as it is there.
/// </remarks>
public static class GunoldStcReader {

  /// <summary>Where the stitch records start.</summary>
  public const int HeaderSize = 0x28;

  public static GunoldStcFile FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    if (!file.Exists)
      throw new FileNotFoundException("Gunold STC file not found.", file.FullName);

    return FromSpan(File.ReadAllBytes(file.FullName));
  }

  public static GunoldStcFile FromStream(Stream stream) => FromSpan(StreamBytes.ReadAll(stream));

  public static GunoldStcFile FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return FromSpan(data);
  }

  public static GunoldStcFile FromSpan(ReadOnlySpan<byte> data) {
    if (data.Length < HeaderSize || !data[..7].SequenceEqual("DESIGN:"u8))
      throw new InvalidDataException("Not a Gunold STC: the file does not begin with DESIGN:.");

    var output = new StitchListBuilder();
    for (var at = HeaderSize; at + 3 <= data.Length; at += 3) {
      long x = (sbyte)data[at];
      long y = -(sbyte)data[at + 1];
      var control = data[at + 2];
      if (control == 0x01) {
        output.Stitch(x, y);
        continue;
      }

      if (control == 0x00) {
        output.Move(x, y);
        continue;
      }

      if (control == 25)
        break;

      output.NeedleChange(control - 2);
    }

    output.End();
    return new GunoldStcFile { Pattern = new EmbroideryPattern { Stitches = output.Stitches }.Validated("Gunold STC") };
  }
}
