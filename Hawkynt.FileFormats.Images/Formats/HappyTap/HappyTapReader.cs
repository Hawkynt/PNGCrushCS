using System;
using System.IO;
using FileFormat.Core;
using FileFormat.Embroidery;

namespace FileFormat.HappyTap;

/// <summary>Reads the stitches out of a Happy TAP embroidery file.</summary>
/// <remarks>
/// Converted from pyembroidery 1.5.1's <c>TapReader.py</c> (MIT; see THIRD-PARTY-NOTICE.pyembroidery.txt
/// in Formats/Embroidery), which is its DST record reader from the first byte. The records are
/// decoded by <see cref="StitchRecords.ReadTajima"/>, trim recovery included.
/// </remarks>
public static class HappyTapReader {

  /// <summary>The most bytes a TAP is seen to carry after its end record.</summary>
  private const int _MaximumTail = 8;

  public static HappyTapFile FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    if (!file.Exists)
      throw new FileNotFoundException("Happy TAP file not found.", file.FullName);

    return FromSpan(File.ReadAllBytes(file.FullName));
  }

  public static HappyTapFile FromStream(Stream stream) => FromSpan(StreamBytes.ReadAll(stream));

  public static HappyTapFile FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return FromSpan(data);
  }

  public static HappyTapFile FromSpan(ReadOnlySpan<byte> data) {
    var stitches = StitchRecords.ReadTajima(data);
    return new HappyTapFile { Pattern = new EmbroideryPattern { Stitches = stitches }.Validated("Happy TAP") };
  }

  /// <summary>
  /// Whether the data is DST records up to an end record no more than a few bytes from its end,
  /// every record before it carrying DST's two set bits or being all zero (Wilcom starts with those).
  /// </summary>
  internal static bool LooksLikeRecords(ReadOnlySpan<byte> data) {
    var sewn = false;
    for (var at = 0; at + 3 <= data.Length; at += 3) {
      var b2 = data[at + 2];
      if ((b2 & 0b1111_0011) == 0b1111_0011)
        return sewn && data.Length - at - 3 <= _MaximumTail;

      if ((b2 & 0b11) == 0b11)
        sewn |= (b2 & 0b1100_0000) == 0;
      else if (data[at] != 0 || data[at + 1] != 0 || b2 != 0)
        return false;
    }

    return false;
  }
}
