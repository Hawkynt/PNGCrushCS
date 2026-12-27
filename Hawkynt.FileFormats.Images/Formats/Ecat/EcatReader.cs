using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace FileFormat.Ecat;

/// <summary>Reads ECAT 7 image files.</summary>
/// <remarks>
/// The directory is a chain of blocks, the first at block 2 (blocks count from 1). A directory block holds 32 rows
/// of four big-endian 32-bit numbers: first the free rows, the next directory block, the previous one and the rows
/// in use, then a row per matrix: its number, the block of its subheader, its last block and its status. The chain
/// ends where the next block is 2 again (or 0 or 1). A row's voxels start in the block after its subheader.
/// </remarks>
public static class EcatReader {

  /// <summary>The most directory blocks followed; a longer chain is taken for a loop.</summary>
  private const int _MOST_DIRECTORIES = 4096;

  public static EcatFile FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    if (!file.Exists)
      throw new FileNotFoundException("ECAT file not found.", file.FullName);
    if (file.Length > int.MaxValue - 64)
      throw new InvalidDataException("The file is larger than this reader holds.");

    return FromSpan(File.ReadAllBytes(file.FullName));
  }

  public static EcatFile FromStream(Stream stream) {
    ArgumentNullException.ThrowIfNull(stream);
    using var copy = new MemoryStream();
    stream.CopyTo(copy);
    return FromSpan(copy.GetBuffer().AsSpan(0, (int)copy.Length));
  }

  public static EcatFile FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return FromSpan(data);
  }

  public static EcatFile FromSpan(ReadOnlySpan<byte> data) => FromSpan(data, false);

  /// <param name="data">The file.</param>
  /// <param name="headersOnly">Whether to stop at the subheaders, for <see cref="EcatFile.ReadImageInfo"/>.</param>
  internal static EcatFile FromSpan(ReadOnlySpan<byte> data, bool headersOnly) {
    const int block = EcatFile.BlockSize;
    if (data.Length < block || !data.StartsWith("MATRIX7"u8))
      throw new InvalidDataException(data.Length >= block && data.StartsWith("MATRIX"u8)
        ? "Only ECAT 7 files (MATRIX7…) are read."
        : "An ECAT 7 file starts with a 512-byte main header and \"MATRIX7\".");

    var main = data[..block];
    var fileType = (EcatFileType)BinaryPrimitives.ReadUInt16BigEndian(main[50..]);
    if (fileType is not (EcatFileType.Image16 or EcatFileType.Volume8 or EcatFileType.Volume16 or EcatFileType.Image8))
      throw new InvalidDataException($"This ECAT 7 file holds {fileType}, not images; only image files (types 2, 6, 7, 10) are read.");

    var rows = new List<(int Id, int Start, int End)>();
    var seen = new HashSet<int>();
    var directory = 2;
    while (true) {
      if (!seen.Add(directory) || seen.Count > _MOST_DIRECTORIES)
        throw new InvalidDataException("The directory blocks run in a loop.");

      var at = (long)(directory - 1) * block;
      if (at + block > data.Length)
        throw new InvalidDataException($"Directory block {directory} lies beyond the end of the file.");

      var table = data.Slice((int)at, block);
      var free = BinaryPrimitives.ReadInt32BigEndian(table);
      var next = BinaryPrimitives.ReadInt32BigEndian(table[4..]);
      var used = BinaryPrimitives.ReadInt32BigEndian(table[12..]);
      if (used is < 0 or > 31 || free + used != 31)
        throw new InvalidDataException($"Directory block {directory} says {free} rows are free and {used} used, of 31.");

      for (var i = 1; i <= used; ++i) {
        var row = table[(i * 16)..];
        var id = BinaryPrimitives.ReadInt32BigEndian(row);
        var start = BinaryPrimitives.ReadInt32BigEndian(row[4..]);
        var end = BinaryPrimitives.ReadInt32BigEndian(row[8..]);
        if (start == 0)
          break;
        if (id > 0)
          rows.Add((id, start, end));
      }

      if (next <= 2)
        break;

      directory = next;
    }

    if (rows.Count == 0)
      throw new InvalidDataException("The directory lists no matrices.");

    var frames = new List<EcatFrame>();
    foreach (var (id, start, _) in rows.OrderBy(static r => r.Id)) {
      var subheaderAt = (long)(start - 1) * block;
      if (start < 2 || subheaderAt + block > data.Length)
        throw new InvalidDataException($"The subheader of matrix {id} lies beyond the end of the file.");

      var frame = EcatFrame.Parse(data.Slice((int)subheaderAt, block), id);
      if (!Enum.IsDefined(frame.DataType))
        throw new InvalidDataException($"Matrix {id} has data type {(int)frame.DataType}, which ECAT 7 does not define.");
      if (frame.Width < 1 || frame.Height < 1 || frame.Depth < 1)
        throw new InvalidDataException($"Matrix {id} is {frame.Width} × {frame.Height} × {frame.Depth} voxels.");

      var bytes = frame.VoxelCount * EcatFrame.BytesPer(frame.DataType);
      var dataAt = subheaderAt + block;
      if (headersOnly) {
        frames.Add(frame);
        continue;
      }

      if (dataAt + bytes > data.Length)
        throw new InvalidDataException($"Matrix {id} wants {bytes} bytes of voxels, and {Math.Max(0, data.Length - dataAt)} are left.");

      frames.Add(frame with { Data = data.Slice((int)dataAt, (int)bytes).ToArray() });
    }

    return new() {
      MainHeader = main.ToArray(),
      Magic = EcatFile.Text(main[..14]),
      SoftwareVersion = BinaryPrimitives.ReadUInt16BigEndian(main[46..]),
      SystemType = BinaryPrimitives.ReadUInt16BigEndian(main[48..]),
      FileType = fileType,
      IsotopeName = EcatFile.Text(main.Slice(66, 8)),
      IsotopeHalfLife = BinaryPrimitives.ReadSingleBigEndian(main[74..]),
      CalibrationFactor = BinaryPrimitives.ReadSingleBigEndian(main[144..]),
      PatientId = EcatFile.Text(main.Slice(166, 16)),
      PatientName = EcatFile.Text(main.Slice(182, 32)),
      PatientOrientation = BinaryPrimitives.ReadUInt16BigEndian(main[330..]),
      Frames = frames,
    };
  }
}
