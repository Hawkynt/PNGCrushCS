using System;
using System.Buffers.Binary;
using System.IO;
using FileFormat.Dst;

namespace FileFormat.Hus;

/// <summary>Reads Husqvarna Viking HUS embroidery files.</summary>
/// <remarks>
/// Converted from pyembroidery's <c>HusReader.py</c> (MIT). Where pyembroidery would fail with a
/// Python exception or read past what the file holds, this refuses the file instead: a wrong magic
/// number, stream offsets out of order or past the end, a colour index outside the chart.
/// </remarks>
public static class HusReader {

  public static HusFile FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    if (!file.Exists)
      throw new FileNotFoundException("HUS file not found.", file.FullName);

    return FromSpan(File.ReadAllBytes(file.FullName));
  }

  public static HusFile FromStream(Stream stream) => FromSpan(StreamBytes.ReadAll(stream));

  public static HusFile FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return FromSpan(data);
  }

  public static HusFile FromSpan(ReadOnlySpan<byte> data) {
    if (data.Length < HusFile.HeaderSize)
      throw new InvalidDataException("Data too small for a HUS header.");
    if (BinaryPrimitives.ReadUInt32LittleEndian(data) != HusFile.Magic)
      throw new InvalidDataException("Not a HUS: the file does not begin with 5D FC C8 00.");

    var recordCount = BinaryPrimitives.ReadInt32LittleEndian(data[4..]);
    var colorCount = BinaryPrimitives.ReadInt32LittleEndian(data[8..]);
    var extents = (
      BinaryPrimitives.ReadInt16LittleEndian(data[12..]), BinaryPrimitives.ReadInt16LittleEndian(data[14..]),
      BinaryPrimitives.ReadInt16LittleEndian(data[16..]), BinaryPrimitives.ReadInt16LittleEndian(data[18..]));
    var attributeOffset = BinaryPrimitives.ReadInt32LittleEndian(data[20..]);
    var xOffset = BinaryPrimitives.ReadInt32LittleEndian(data[24..]);
    var yOffset = BinaryPrimitives.ReadInt32LittleEndian(data[28..]);

    if (colorCount < 0 || colorCount > (data.Length - HusFile.HeaderSize) / 2)
      throw new InvalidDataException($"HUS states {colorCount} colours, more than the file has room for.");

    var threads = new DstThread[colorCount];
    for (var i = 0; i < colorCount; ++i) {
      var index = BinaryPrimitives.ReadUInt16LittleEndian(data[(HusFile.HeaderSize + i * 2)..]);
      if (index >= HusThreadChart.Threads.Length)
        throw new InvalidDataException($"HUS colour {i} names thread {index}; the Husqvarna chart has {HusThreadChart.Threads.Length}.");
      threads[i] = HusThreadChart.Threads[index];
    }

    var stitches = ReadStreams(data, recordCount, attributeOffset, xOffset, yOffset, HusFile.HeaderSize + colorCount * 2, "HUS");

    return new HusFile {
      Stitches = stitches,
      Threads = threads,
      StatedRecordCount = recordCount,
      StatedExtents = extents,
      Reserved = data.Slice(32, 8).ToArray(),
      Unknown = BinaryPrimitives.ReadUInt16LittleEndian(data[40..]),
    };
  }

  /// <summary>Checks the three stream offsets and reads the records; shared with VIP.</summary>
  internal static System.Collections.Generic.List<DstStitch> ReadStreams(
    ReadOnlySpan<byte> data, int recordCount, int attributeOffset, int xOffset, int yOffset, int streamsFrom, string format) {
    if (attributeOffset < streamsFrom || xOffset < attributeOffset || yOffset < xOffset || yOffset > data.Length)
      throw new InvalidDataException($"{format} stream offsets {attributeOffset}, {xOffset}, {yOffset} are out of order or outside the {data.Length}-byte file.");

    var stitches = HusStitchStreams.Decode(
      data[attributeOffset..xOffset], data[xOffset..yOffset], data[yOffset..], recordCount, format);
    if (!DstRenderer.Sews(stitches))
      throw new InvalidDataException($"{format} carries no stitches.");

    StitchPicture.RequireDrawable(stitches, format);
    return stitches;
  }
}
