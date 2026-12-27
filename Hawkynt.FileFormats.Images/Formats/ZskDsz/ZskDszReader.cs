using System;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;
using FileFormat.Dst;
using FileFormat.Embroidery;

namespace FileFormat.ZskDsz;

/// <summary>Reads the stitches out of a ZSK DSZ (or Gold Thread GT) embroidery file.</summary>
/// <remarks>
/// Converted from pyembroidery 1.5.1's <c>DszReader.py</c> and <c>GtReader.py</c> (MIT; see
/// THIRD-PARTY-NOTICE.pyembroidery.txt in Formats/Embroidery), so the stitch list read here is the
/// one pyembroidery reads from the same bytes. The header is read by <see cref="DstReader"/>, the
/// records by <see cref="StitchRecords.ReadZ"/>.
/// </remarks>
public static class ZskDszReader {

  /// <summary>Which record encoding follows a DST header.</summary>
  internal enum RecordKind {

    /// <summary>Not a DST header, or too few records shown to say.</summary>
    Unknown,

    /// <summary>Tajima's own balanced-ternary records: a DST.</summary>
    Tajima,

    /// <summary>ZSK "Z" records: a DSZ or GT.</summary>
    Z,

    /// <summary>ZSK "B" records: a DSB.</summary>
    B,
  }

  /// <summary>How many records the classification wants to see, unless the file is shorter.</summary>
  private const int _RecordsToClassify = 32;

  public static ZskDszFile FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    if (!file.Exists)
      throw new FileNotFoundException("ZSK DSZ file not found.", file.FullName);

    return FromSpan(File.ReadAllBytes(file.FullName));
  }

  public static ZskDszFile FromStream(Stream stream) => FromSpan(StreamBytes.ReadAll(stream));

  public static ZskDszFile FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return FromSpan(data);
  }

  public static ZskDszFile FromSpan(ReadOnlySpan<byte> data) {
    var fields = ReadHeader(data, "ZSK DSZ");
    var stitches = StitchRecords.ReadZ(data[DstFile.HeaderSize..]);
    return new ZskDszFile {
      Pattern = new EmbroideryPattern { Label = LabelOf(fields), Stitches = stitches }.Validated("ZSK DSZ"),
      HeaderFields = fields,
    };
  }

  /// <summary>Reads the DST text header a DSZ or DSB begins with.</summary>
  internal static List<KeyValuePair<string, string>> ReadHeader(ReadOnlySpan<byte> data, string formatName) {
    if (data.Length < DstFile.HeaderSize)
      throw new InvalidDataException($"Data too small for the {DstFile.HeaderSize}-byte {formatName} header.");
    if (!DstReader.LooksLikeHeader(data))
      throw new InvalidDataException($"Not a {formatName}: the header does not begin with an LA: label line followed by an ST: line.");

    return DstReader.ReadHeaderFields(data[..DstFile.HeaderSize]);
  }

  /// <summary>The <c>LA:</c> field, or pyembroidery's default name where there is none.</summary>
  internal static string LabelOf(IReadOnlyList<KeyValuePair<string, string>> fields) {
    foreach (var (key, value) in fields)
      if (key == "LA")
        return value;

    return "Untitled";
  }

  /// <summary>Says which record encoding follows a DST header, from the first records after it.</summary>
  /// <remarks>
  /// Every DST record sets the two low bits of its third byte. A "Z" record is two magnitudes and a
  /// control, a "B" record a control and two magnitudes; in every sample seen the magnitudes stay
  /// below 128 and the control has bit 7 set. So a Z record has bit 7 set in its third byte and
  /// clear in its first, and a control whose low five bits are 0 or 1 or which is one of
  /// 0x82–0x9B; a B record the other way round, with low five bits 0–2 or 7–24. The answer is the
  /// one encoding all of the first records fit, and <see cref="RecordKind.Unknown"/> when none or
  /// both do or too few records are shown. Where the whole file is shown and it is shorter than the
  /// sample, its last record is left out: writers end with padding.
  /// </remarks>
  internal static RecordKind ClassifyRecords(ReadOnlySpan<byte> data) {
    if (data.Length < DstFile.HeaderSize + 3 || !DstReader.LooksLikeHeader(data))
      return RecordKind.Unknown;

    var records = data[DstFile.HeaderSize..];
    var available = records.Length / 3;
    var count = available > _RecordsToClassify ? _RecordsToClassify : available - 1;
    if (count < 4)
      return RecordKind.Unknown;

    bool tajima = true, z = true, b = true;
    for (var i = 0; i < count; ++i) {
      var r0 = records[i * 3];
      var r2 = records[i * 3 + 2];
      if ((r2 & 0b11) != 0b11)
        tajima = false;
      if ((r2 & 0x80) == 0 || (r0 & 0x80) != 0 || !((r2 & 0b1_1111) <= 1 || r2 is >= 0x82 and <= 0x9B))
        z = false;
      if ((r0 & 0x80) == 0 || (r2 & 0x80) != 0 || (r0 & 0b1_1111) is not (<= 2 or (>= 7 and <= 0x18)))
        b = false;
    }

    return tajima ? RecordKind.Tajima
      : z && !b ? RecordKind.Z
      : b && !z ? RecordKind.B
      : RecordKind.Unknown;
  }
}
