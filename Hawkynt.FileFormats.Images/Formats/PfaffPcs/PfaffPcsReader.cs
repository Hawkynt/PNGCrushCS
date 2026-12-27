using System;
using System.Buffers.Binary;
using System.IO;
using FileFormat.Dst;

namespace FileFormat.PfaffPcs;

/// <summary>Reads Pfaff PCS, PCD and PCQ embroidery files.</summary>
/// <remarks>
/// Converted from pyembroidery's <c>PcsReader.py</c> (MIT; <c>PcdReader.py</c> and <c>PcqReader.py</c>
/// are the same code): the stitch list is pyembroidery's before its 5/3 scaling. Records are read to
/// the end of the file whatever the stitch count says, as pyembroidery reads them; trailing zero
/// records therefore sew back to the origin in both.
/// </remarks>
public static class PfaffPcsReader {

  private const int _HeaderSize = 4;

  public static PfaffPcsFile FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    if (!file.Exists)
      throw new FileNotFoundException("PCS file not found.", file.FullName);

    return FromSpan(File.ReadAllBytes(file.FullName));
  }

  public static PfaffPcsFile FromStream(Stream stream) => FromSpan(StreamBytes.ReadAll(stream));

  public static PfaffPcsFile FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return FromSpan(data);
  }

  /// <summary>
  /// Version <c>'2'</c>, a hoop of 0–3, one to sixteen colours each padded with a zero byte, room for
  /// the stitch count, and the records the header reaches all carrying a control byte of 0, 1, 3 or 4.
  /// </summary>
  internal static bool LooksLikeHeader(ReadOnlySpan<byte> data) {
    if (data.Length < _HeaderSize + 4 + 2 + PfaffRecords.RecordSize || data[0] != (byte)'2' || data[1] > 3)
      return false;

    var colors = BinaryPrimitives.ReadUInt16LittleEndian(data[2..]);
    if (colors is 0 or > PfaffPcsFile.ColorSlots)
      return false;

    var recordsAt = _HeaderSize + colors * 4 + 2;
    if (recordsAt + PfaffRecords.RecordSize > data.Length)
      return false;

    for (var i = 0; i < colors; ++i)
      if (data[_HeaderSize + i * 4 + 3] != 0)
        return false;

    for (var at = recordsAt; at + PfaffRecords.RecordSize <= data.Length && at < recordsAt + 8 * PfaffRecords.RecordSize; at += PfaffRecords.RecordSize)
      if (data[at + 8] is not (0 or 1 or 3 or 4))
        return false;

    return true;
  }

  public static PfaffPcsFile FromSpan(ReadOnlySpan<byte> data) {
    if (!LooksLikeHeader(data))
      throw new InvalidDataException("Not a Pfaff PCS: the header is not version '2' with a hoop, a padded colour table and stitch records.");

    var count = BinaryPrimitives.ReadUInt16LittleEndian(data[2..]);
    var palette = new int[count];
    for (var i = 0; i < count; ++i) {
      var at = _HeaderSize + i * 4;
      palette[i] = data[at] << 16 | data[at + 1] << 8 | data[at + 2];
    }

    var stitchCountAt = _HeaderSize + count * 4;
    var (stitches, colors) = PfaffRecords.Read(data, stitchCountAt + 2, bigEndian: false, "PCS");

    var threads = new DstThread[colors.Count + 1];
    threads[0] = new DstThread(palette[0]);
    for (var i = 0; i < colors.Count; ++i) {
      if (colors[i] >= count)
        throw new InvalidDataException($"PCS colour change {i} names slot {colors[i]}; the table has {count}.");
      threads[i + 1] = new DstThread(palette[colors[i]]);
    }

    return new PfaffPcsFile {
      Version = data[0],
      Hoop = data[1],
      Palette = palette,
      StatedStitchCount = BinaryPrimitives.ReadUInt16LittleEndian(data[stitchCountAt..]),
      Stitches = stitches,
      Threads = threads,
    };
  }
}
