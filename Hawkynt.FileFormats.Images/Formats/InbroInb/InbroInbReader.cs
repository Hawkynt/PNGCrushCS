using System;
using System.IO;
using FileFormat.Core;
using FileFormat.Embroidery;

namespace FileFormat.InbroInb;

/// <summary>Reads the stitches out of an Inbro INB embroidery file.</summary>
/// <remarks>
/// Converted from pyembroidery 1.5.1's <c>InbReader.py</c> (MIT; see THIRD-PARTY-NOTICE.pyembroidery.txt in
/// Formats/Embroidery), so the stitch list read here is the one pyembroidery reads from the same bytes.
/// Control values and bit positions are copied exactly.
/// </remarks>
public static class InbroInbReader {

  /// <summary>Where the stitch records start.</summary>
  public const int HeaderSize = 0x2000;

  public static InbroInbFile FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    if (!file.Exists)
      throw new FileNotFoundException("Inbro INB file not found.", file.FullName);

    return FromSpan(File.ReadAllBytes(file.FullName));
  }

  public static InbroInbFile FromStream(Stream stream) => FromSpan(StreamBytes.ReadAll(stream));

  public static InbroInbFile FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return FromSpan(data);
  }

  public static InbroInbFile FromSpan(ReadOnlySpan<byte> data) {
    if (data.Length < HeaderSize)
      throw new InvalidDataException($"Data too small for the {HeaderSize}-byte INB header.");

    var output = new StitchListBuilder();
    for (var at = HeaderSize; at + 3 <= data.Length; at += 3) {
      long x = data[at];
      long y = -data[at + 1];
      var control = data[at + 2];
      if ((control & 0x20) != 0)
        y = -y;
      if ((control & 0x40) != 0)
        x = -x;

      switch (control & 0b1111) {
        case 0x00:
          output.Stitch(x, y);
          continue;
        case 0x01:
          output.ColorChange(x, y);
          continue;
        case 0x02:
          output.Move(x, y);
          continue;
      }

      break; // 0x04 is the end; anything else is not understood.
    }

    output.End();
    return new InbroInbFile { Pattern = new EmbroideryPattern { Stitches = output.Stitches }.Validated("Inbro INB") };
  }
}
