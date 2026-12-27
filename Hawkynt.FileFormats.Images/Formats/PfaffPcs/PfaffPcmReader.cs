using System;
using System.Buffers.Binary;
using System.IO;
using FileFormat.Dst;

namespace FileFormat.PfaffPcs;

/// <summary>Reads Pfaff PCM embroidery files.</summary>
/// <remarks>
/// Converted from pyembroidery's <c>PcmReader.py</c> (MIT): the stitch list is pyembroidery's before
/// its 5/3 scaling, records read to the end of the file. Where pyembroidery would fail on a colour
/// index past its table, this refuses the file.
/// </remarks>
public static class PfaffPcmReader {

  private const int _HeaderSize = 4;

  public static PfaffPcmFile FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    if (!file.Exists)
      throw new FileNotFoundException("PCM file not found.", file.FullName);

    return FromSpan(File.ReadAllBytes(file.FullName));
  }

  public static PfaffPcmFile FromStream(Stream stream) => FromSpan(StreamBytes.ReadAll(stream));

  public static PfaffPcmFile FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return FromSpan(data);
  }

  /// <summary>Version <c>'2'</c>, a hoop of 0–3, one to sixteen table indices below 16, and records with control bytes 0, 1, 3 or 4.</summary>
  internal static bool LooksLikeHeader(ReadOnlySpan<byte> data) {
    if (data.Length < _HeaderSize + 2 + 2 + PfaffRecords.RecordSize || data[0] != (byte)'2' || data[1] > 3)
      return false;

    var colors = BinaryPrimitives.ReadUInt16BigEndian(data[2..]);
    if (colors is 0 or > 16)
      return false;

    var recordsAt = _HeaderSize + colors * 2 + 2;
    if (recordsAt + PfaffRecords.RecordSize > data.Length)
      return false;

    for (var i = 0; i < colors; ++i)
      if (BinaryPrimitives.ReadUInt16BigEndian(data[(_HeaderSize + i * 2)..]) >= PfaffPcmFile.Table.Count)
        return false;

    for (var at = recordsAt; at + PfaffRecords.RecordSize <= data.Length && at < recordsAt + 8 * PfaffRecords.RecordSize; at += PfaffRecords.RecordSize)
      if (data[at + 8] is not (0 or 1 or 3 or 4))
        return false;

    return true;
  }

  public static PfaffPcmFile FromSpan(ReadOnlySpan<byte> data) {
    if (!LooksLikeHeader(data))
      throw new InvalidDataException("Not a Pfaff PCM: the header is not version '2' with a hoop, table indices and stitch records.");

    var count = BinaryPrimitives.ReadUInt16BigEndian(data[2..]);
    var indices = new int[count];
    for (var i = 0; i < count; ++i)
      indices[i] = BinaryPrimitives.ReadUInt16BigEndian(data[(_HeaderSize + i * 2)..]);

    var stitchCountAt = _HeaderSize + count * 2;
    var (stitches, colors) = PfaffRecords.Read(data, stitchCountAt + 2, bigEndian: true, "PCM");

    var threads = new DstThread[colors.Count + 1];
    threads[0] = new DstThread(PfaffPcmFile.Table[indices[0]]);
    for (var i = 0; i < colors.Count; ++i) {
      if (colors[i] >= PfaffPcmFile.Table.Count)
        throw new InvalidDataException($"PCM colour change {i} names colour {colors[i]}; the table has {PfaffPcmFile.Table.Count}.");
      threads[i + 1] = new DstThread(PfaffPcmFile.Table[colors[i]]);
    }

    return new PfaffPcmFile {
      Version = data[0],
      Hoop = data[1],
      ColorIndices = indices,
      StatedStitchCount = BinaryPrimitives.ReadUInt16BigEndian(data[stitchCountAt..]),
      Stitches = stitches,
      Threads = threads,
    };
  }
}
