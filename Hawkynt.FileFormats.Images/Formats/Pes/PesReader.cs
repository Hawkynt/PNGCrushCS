using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using FileFormat.Pec;

namespace FileFormat.Pes;

/// <summary>Reads the stitches out of a Brother PES embroidery file.</summary>
/// <remarks>
/// A PES is a needle path, not a raster. The file header gives an absolute offset to an embedded
/// PEC section. PEC carries the thread-chart indices and a delta-coded stream of stitches, jumps,
/// colour changes and an end marker.
/// </remarks>
public static class PesReader {

  private const int _PecColorCountOffset = PecSection.ColorCountOffset;

  // Files written by this library before PES became a registry writer used ImageMagick's historical
  // offset arithmetic and stated a zero PEC offset. Keep them readable, but never emit that layout.
  private const int _LegacyStitchOffset = 560;

  public static PesFile FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    if (!file.Exists)
      throw new FileNotFoundException("PES file not found.", file.FullName);

    return FromSpan(File.ReadAllBytes(file.FullName));
  }

  public static PesFile FromStream(Stream stream) => FromSpan(StreamBytes.ReadAll(stream));

  public static PesFile FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return FromSpan(data);
  }

  public static PesFile FromSpan(ReadOnlySpan<byte> data) {
    if (data.Length < 12)
      throw new InvalidDataException("Data too small for a PES header.");
    if (data[0] != (byte)'#' || data[1] != (byte)'P' || data[2] != (byte)'E' || data[3] != (byte)'S')
      throw new InvalidDataException("Not a PES: the file does not begin with #PES.");

    var version = System.Text.Encoding.ASCII.GetString(data.Slice(4, 4));
    var pecOffset = BinaryPrimitives.ReadInt32LittleEndian(data[8..]);
    if (pecOffset < 0)
      throw new InvalidDataException($"PES states a PEC section at {pecOffset}.");

    if (pecOffset != 0 && (pecOffset < 12 || pecOffset > data.Length - _PecColorCountOffset - 1))
      throw new InvalidDataException("PES PEC section starts outside the file.");

    var colorCountAt = pecOffset == 0 ? _PecColorCountOffset : pecOffset + _PecColorCountOffset;
    if ((uint)colorCountAt >= (uint)data.Length)
      throw new InvalidDataException("PES PEC colour table starts past the end of the file.");

    var colorCount = data[colorCountAt] + 1;
    var colorTableAt = colorCountAt + 1;
    if (colorTableAt > data.Length - colorCount)
      throw new InvalidDataException("PES colour table runs past the end of the file.");

    var threadIndices = new int[colorCount];
    for (var i = 0; i < colorCount; ++i)
      threadIndices[i] = data[colorTableAt + i];

    int at;
    int stitchEnd;

    if (pecOffset == 0) {
      if (_LegacyStitchOffset >= data.Length)
        throw new InvalidDataException("PES stitch data starts outside the file.");
      at = _LegacyStitchOffset;
      stitchEnd = data.Length;
    } else {
      var section = PecSection.Parse(data, pecOffset, "PES");
      at = section.StitchStart;
      stitchEnd = section.StitchEnd;
    }

    var blocks = new List<PesStitchBlock>();
    var points = new List<(int X, int Y)>();
    var jumpIndices = new List<int>();
    var blockIndex = 0;
    var x = 0;
    var y = 0;

    void CloseBlock() {
      if (points.Count == 0)
        return;

      var index = blockIndex < threadIndices.Length ? threadIndices[blockIndex] : 0;
      blocks.Add(new PesStitchBlock {
        ThreadIndex = index,
        Color = PesThreadChart.Colors[index & 0xFF],
        Points = points.ToArray(),
        JumpIndices = jumpIndices.ToArray(),
      });
      points = new List<(int X, int Y)>();
      jumpIndices = new List<int>();
    }

    foreach (var record in PecSection.Decode(data, at, stitchEnd, "PES")) {
      if (record.Kind == PecSection.RecordKind.End)
        break;

      if (record.Kind == PecSection.RecordKind.ColorChange) {
        CloseBlock();
        ++blockIndex;
        continue;
      }

      var nextX = (long)x + record.Dx;
      var nextY = (long)y + record.Dy;
      if (nextX is < int.MinValue or > int.MaxValue || nextY is < int.MinValue or > int.MaxValue)
        throw new InvalidDataException("PES stitch coordinates overflow the supported integer range.");

      x = (int)nextX;
      y = (int)nextY;
      if (record.Jump || record.Trim)
        jumpIndices.Add(points.Count);
      points.Add((x, y));
    }

    CloseBlock();
    if (blocks.Count == 0)
      throw new InvalidDataException("PES carries no stitches.");

    var minX = int.MaxValue;
    var minY = int.MaxValue;
    var maxX = int.MinValue;
    var maxY = int.MinValue;
    foreach (var block in blocks)
    foreach (var point in block.Points) {
      if (point.X < minX) minX = point.X;
      if (point.X > maxX) maxX = point.X;
      if (point.Y < minY) minY = point.Y;
      if (point.Y > maxY) maxY = point.Y;
    }

    return new PesFile {
      Version = version,
      Blocks = blocks,
      MinX = minX,
      MinY = minY,
      MaxX = maxX,
      MaxY = maxY,
    };
  }

  /// <summary>
  /// Reads the stitches of a PEC block the way pyembroidery's <c>read_pec_stitches</c> does, into the
  /// DST stitch model: the formats that embed a PEC block (PHB, PHC) share this.
  /// </summary>
  /// <remarks>
  /// <c>FE B0 xx</c> changes colour, <c>FF 00</c> ends. Otherwise an X and a Y follow, each one byte
  /// (seven-bit signed) or, with the top bit set, two (twelve-bit signed) whose bit 0x10 marks a jump
  /// and 0x20 a trim. A trim is recorded where the needle is, then the move as a jump. pyembroidery
  /// also stops, without complaint, where the data runs out; <paramref name="endAtEndOfData"/> asks
  /// for that, for the containers whose only sample ends that way.
  /// </remarks>
  /// <exception cref="InvalidDataException">The block ends before its end marker and <paramref name="endAtEndOfData"/> is not set.</exception>
  internal static List<FileFormat.Dst.DstStitch> ReadPecStitches(ReadOnlySpan<byte> data, int at, string format, bool endAtEndOfData = false) {
    var stitches = new List<FileFormat.Dst.DstStitch>();
    var x = 0;
    var y = 0;
    while (true) {
      if (at + 1 >= data.Length) {
        if (endAtEndOfData)
          break;
        throw new InvalidDataException($"{format} PEC stitches end without an end marker; the file is truncated.");
      }

      if (data[at] == 0xFF && data[at + 1] == 0x00)
        break;

      if (data[at] == 0xFE && data[at + 1] == 0xB0) {
        at += 3;
        stitches.Add(new(x, y, FileFormat.Dst.DstCommand.ColorChange));
        continue;
      }

      if (endAtEndOfData && !_HoldsWholeStitch(data, at))
        break;

      var flags = 0;
      var dx = PecSection.ReadAxis(data, ref at, data.Length, ref flags, format);
      var dy = PecSection.ReadAxis(data, ref at, data.Length, ref flags, format);
      if ((flags & 0x10) == 0 && (flags & 0x20) != 0)
        stitches.Add(new(x, y, FileFormat.Dst.DstCommand.Trim));

      x += dx;
      y += dy;
      stitches.Add(new(x, y, (flags & 0x30) == 0 ? FileFormat.Dst.DstCommand.Stitch : FileFormat.Dst.DstCommand.Jump));
    }

    stitches.Add(new(x, y, FileFormat.Dst.DstCommand.End));
    return stitches;
  }

  /// <summary>Whether an X and a Y, each one or two bytes, fit before the end of the data.</summary>
  private static bool _HoldsWholeStitch(ReadOnlySpan<byte> data, int at) {
    for (var axis = 0; axis < 2; ++axis) {
      if (at >= data.Length)
        return false;
      at += (data[at] & 0x80) == 0 ? 1 : 2;
    }

    return at <= data.Length;
  }
}
