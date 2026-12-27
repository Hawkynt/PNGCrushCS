using System;
using FileFormat.Dst;
using FileFormat.Embroidery;

namespace FileFormat.HappyTap;

/// <summary>Serializes a Happy TAP embroidery file.</summary>
/// <remarks>
/// A TAP is the record part of a DST, so this is <see cref="DstWriter"/> without the header, which
/// libembroidery's <c>format-tap.c</c> (zlib licence) confirms: its <c>writeTap</c> is its DST
/// record encoder with no header in front. Needle changes and stops become colour changes, the only
/// change a DST record can say.
/// </remarks>
public static class HappyTapWriter {

  public static byte[] ToBytes(HappyTapFile file) {
    ArgumentNullException.ThrowIfNull(file);
    if (!file.Pattern.Sews)
      throw new ArgumentException("TAP requires at least one stitch.", nameof(file));

    var dst = EmbroideryDigitizer.ToDst(file.Pattern);
    // The thread lines would only enlarge a header that is thrown away, and could overflow it.
    var written = DstWriter.ToBytes(new DstFile { Stitches = dst.Stitches });
    return written[DstFile.HeaderSize..];
  }
}
