using System;
using System.IO;
using FileFormat.Core;
using FileFormat.Embroidery;

namespace FileFormat.ZskDsb;

/// <summary>Reads the stitches out of a ZSK DSB embroidery file.</summary>
/// <remarks>
/// Converted from pyembroidery 1.5.1's <c>DsbReader.py</c> (MIT; see THIRD-PARTY-NOTICE.pyembroidery.txt in
/// Formats/Embroidery), so the stitch list read here is the one pyembroidery reads from the same bytes.
/// Control values and bit positions are copied exactly.
/// The header is read by <see cref="FileFormat.Dst.DstReader"/>, the records by
/// <see cref="StitchRecords.ReadB"/>, whose remarks say where it reads more files than pyembroidery.
/// </remarks>
public static class ZskDsbReader {

  public static ZskDsbFile FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    if (!file.Exists)
      throw new FileNotFoundException("ZSK DSB file not found.", file.FullName);

    return FromSpan(File.ReadAllBytes(file.FullName));
  }

  public static ZskDsbFile FromStream(Stream stream) => FromSpan(StreamBytes.ReadAll(stream));

  public static ZskDsbFile FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return FromSpan(data);
  }

  public static ZskDsbFile FromSpan(ReadOnlySpan<byte> data) {
    var fields = FileFormat.ZskDsz.ZskDszReader.ReadHeader(data, "ZSK DSB");
    var stitches = StitchRecords.ReadB(data[FileFormat.Dst.DstFile.HeaderSize..]);
    return new ZskDsbFile {
      Pattern = new EmbroideryPattern { Label = FileFormat.ZskDsz.ZskDszReader.LabelOf(fields), Stitches = stitches }.Validated("ZSK DSB"),
      HeaderFields = fields,
    };
  }
}
