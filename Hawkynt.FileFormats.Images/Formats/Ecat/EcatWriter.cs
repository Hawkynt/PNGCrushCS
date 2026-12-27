using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using System.Text;

namespace FileFormat.Ecat;

/// <summary>Writes ECAT 7 image files: the main header, the directory from block 2 on, then every frame's subheader and voxels.</summary>
public static class EcatWriter {

  public static byte[] ToBytes(EcatFile file) {
    ArgumentNullException.ThrowIfNull(file);
    const int block = EcatFile.BlockSize;
    if (file.Frames.Count == 0)
      throw new ArgumentException("An ECAT file has at least one frame.", nameof(file));
    if (file.FileType is not (EcatFileType.Image16 or EcatFileType.Volume8 or EcatFileType.Volume16 or EcatFileType.Image8))
      throw new ArgumentException($"Only image files are written, not {file.FileType}.", nameof(file));
    if (!file.Magic.StartsWith("MATRIX7", StringComparison.Ordinal) || file.Magic.Length > 14)
      throw new ArgumentException($"\"{file.Magic}\" is no ECAT 7 magic.", nameof(file));
    if (file.Frames.Select(static f => f.MatrixId).Distinct().Count() != file.Frames.Count || file.Frames.Any(static f => f.MatrixId <= 0))
      throw new ArgumentException("Every frame needs a matrix number of its own, above 0.", nameof(file));

    foreach (var frame in file.Frames) {
      if (!Enum.IsDefined(frame.DataType))
        throw new ArgumentException($"Data type {(int)frame.DataType} is not ECAT's.", nameof(file));
      if (frame.Width is < 1 or > ushort.MaxValue || frame.Height is < 1 or > ushort.MaxValue || frame.Depth is < 1 or > ushort.MaxValue)
        throw new ArgumentException($"A frame of {frame.Width} × {frame.Height} × {frame.Depth} voxels cannot be stated.", nameof(file));
      if (frame.Data.LongLength != frame.VoxelCount * EcatFrame.BytesPer(frame.DataType))
        throw new ArgumentException($"Matrix {frame.MatrixId} holds {frame.Data.Length} bytes, not the {frame.VoxelCount * EcatFrame.BytesPer(frame.DataType)} its voxels want.", nameof(file));
      if (frame.PixelSize.Length != 3 || frame.Offset.Length != 3)
        throw new ArgumentException("PixelSize and Offset have three numbers each.", nameof(file));
    }

    var directories = (file.Frames.Count + 30) / 31;
    var blocks = 1 + directories + file.Frames.Sum(static f => 1 + (int)((f.Data.LongLength + block - 1) / block));
    var output = new byte[checked((long)blocks * block)];
    var span = output.AsSpan();

    // Main header: the one read, with what the file says put in.
    file.MainHeader?.AsSpan(0, Math.Min(block, file.MainHeader.Length)).CopyTo(span);
    _Text(span[..14], file.Magic);
    BinaryPrimitives.WriteUInt16BigEndian(span[46..], file.SoftwareVersion);
    BinaryPrimitives.WriteUInt16BigEndian(span[48..], file.SystemType);
    BinaryPrimitives.WriteUInt16BigEndian(span[50..], (ushort)file.FileType);
    _Text(span.Slice(66, 8), file.IsotopeName);
    BinaryPrimitives.WriteSingleBigEndian(span[74..], file.IsotopeHalfLife);
    BinaryPrimitives.WriteSingleBigEndian(span[144..], file.CalibrationFactor);
    _Text(span.Slice(166, 16), file.PatientId);
    _Text(span.Slice(182, 32), file.PatientName);
    BinaryPrimitives.WriteUInt16BigEndian(span[330..], file.PatientOrientation);
    BinaryPrimitives.WriteUInt16BigEndian(span[352..], (ushort)file.Frames.Max(static f => f.Depth));
    BinaryPrimitives.WriteUInt16BigEndian(span[354..], (ushort)file.Frames.Count);
    if (BinaryPrimitives.ReadUInt16BigEndian(span[356..]) == 0)
      BinaryPrimitives.WriteUInt16BigEndian(span[356..], 1);

    var next = 1 + directories; // counted from 0; the directory rows count blocks from 1
    for (var d = 0; d < directories; ++d) {
      var table = span.Slice((1 + d) * block, block);
      var rows = Math.Min(31, file.Frames.Count - d * 31);
      BinaryPrimitives.WriteInt32BigEndian(table, 31 - rows);
      BinaryPrimitives.WriteInt32BigEndian(table[4..], d + 1 < directories ? 3 + d : 2);
      BinaryPrimitives.WriteInt32BigEndian(table[8..], d > 0 ? 1 + d : 0);
      BinaryPrimitives.WriteInt32BigEndian(table[12..], rows);
      for (var r = 0; r < rows; ++r) {
        var frame = file.Frames[d * 31 + r];
        var dataBlocks = (int)((frame.Data.LongLength + block - 1) / block);
        var row = table[((r + 1) * 16)..];
        BinaryPrimitives.WriteInt32BigEndian(row, frame.MatrixId);
        BinaryPrimitives.WriteInt32BigEndian(row[4..], next + 1);
        BinaryPrimitives.WriteInt32BigEndian(row[8..], next + 1 + dataBlocks);
        BinaryPrimitives.WriteInt32BigEndian(row[12..], 1);
        frame.BuildSubheader().CopyTo(span[(next * block)..]);
        frame.Data.CopyTo(span[((next + 1) * block)..]);
        next += 1 + dataBlocks;
      }
    }

    return output;
  }

  private static void _Text(Span<byte> field, string text) {
    field.Clear();
    Encoding.Latin1.GetBytes(text.AsSpan(0, Math.Min(field.Length, text.Length)), field);
  }
}
