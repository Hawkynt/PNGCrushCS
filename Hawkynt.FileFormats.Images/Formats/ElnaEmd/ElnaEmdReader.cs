using System;
using System.IO;
using FileFormat.Core;
using FileFormat.Embroidery;

namespace FileFormat.ElnaEmd;

/// <summary>Reads the stitches out of an Elna EMD embroidery file.</summary>
/// <remarks>
/// Converted from pyembroidery 1.5.1's <c>EmdReader.py</c> (MIT; see THIRD-PARTY-NOTICE.pyembroidery.txt in
/// Formats/Embroidery), so the stitch list read here is the one pyembroidery reads from the same bytes.
/// Control values and bit positions are copied exactly.
/// </remarks>
public static class ElnaEmdReader {

  /// <summary>Where the stitch records start.</summary>
  public const int HeaderSize = 0x30;

  public static ElnaEmdFile FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    if (!file.Exists)
      throw new FileNotFoundException("Elna EMD file not found.", file.FullName);

    return FromSpan(File.ReadAllBytes(file.FullName));
  }

  public static ElnaEmdFile FromStream(Stream stream) => FromSpan(StreamBytes.ReadAll(stream));

  public static ElnaEmdFile FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return FromSpan(data);
  }

  public static ElnaEmdFile FromSpan(ReadOnlySpan<byte> data) {
    if (data.Length < HeaderSize || !data[..5].SequenceEqual("JEMD0"u8))
      throw new InvalidDataException("Not an Elna EMD: the file does not begin with JEMD0.");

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

      if (b1 == 0x80) {
        if (at + 2 > data.Length)
          break;

        output.Move((sbyte)data[at], -(sbyte)data[at + 1]);
        at += 2;
        continue;
      }

      if (b1 == 0x2A) {
        output.ColorChange();
        continue;
      }

      if (b1 == 0x7D) // seen at the start; meaning unknown
        continue;

      if (b1 is 0xAD or 0x90) { // 0x90 is the last command before the return to the start
        output.Trim();
        continue;
      }

      break; // 0xFD is the end; anything else is not understood.
    }

    output.End();
    return new ElnaEmdFile { Pattern = new EmbroideryPattern { Stitches = output.Stitches }.Validated("Elna EMD") };
  }
}
