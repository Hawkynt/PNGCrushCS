using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace FileFormat.Pec;

/// <summary>The PEC section: the stitch-and-icon block of a stand-alone PEC and of every PES.</summary>
/// <remarks>
/// Layout and record syntax as pyembroidery 1.5.1 <c>PecReader.py</c>/<c>PecWriter.py</c> (MIT)
/// read and write them; see SPEC.md beside this file.
/// </remarks>
internal static class PecSection {

  public const int HeaderSize = 512;
  public const int StitchHeaderSize = 16;
  public const int LabelLength = 16;
  public const int ColorCountOffset = 48;
  public const int IconStride = 6;
  public const int IconHeight = 38;
  public const int IconSize = IconStride * IconHeight;
  public const int MaximumBlocks = 256;
  public const int MaximumStitchBlockLength = 0x00FF_FFFF;

  /// <summary>Everything a PEC section states, except the decoded stitches.</summary>
  /// <param name="Label">The <c>LA:</c> field, trailing spaces removed.</param>
  /// <param name="IconStride">Bytes per icon row.</param>
  /// <param name="IconHeight">Icon rows.</param>
  /// <param name="ColorIndices">One chart index per colour block.</param>
  /// <param name="StitchStart">Where the first stitch record is.</param>
  /// <param name="StitchEnd">Where the stitch block ends.</param>
  /// <param name="Width">The design width the stitch header states.</param>
  /// <param name="Height">The design height the stitch header states.</param>
  /// <param name="Icons">The icons present after the stitch block, design first.</param>
  public sealed record Header(
    string Label, int IconStride, int IconHeight, byte[] ColorIndices,
    int StitchStart, int StitchEnd, int Width, int Height, IReadOnlyList<byte[]> Icons);

  /// <summary>One decoded stitch record.</summary>
  public enum RecordKind { Move, ColorChange, End }

  /// <summary>A stitch record: a move by (<paramref name="Dx"/>, <paramref name="Dy"/>), a colour change or the end.</summary>
  public readonly record struct Record(RecordKind Kind, int Dx, int Dy, bool Jump, bool Trim);

  /// <summary>Parses the section starting at <paramref name="at"/>.</summary>
  public static Header Parse(ReadOnlySpan<byte> data, int at, string formatName) {
    if (at < 0 || at > data.Length - HeaderSize - StitchHeaderSize)
      throw new InvalidDataException($"{formatName} PEC section is too short to contain a stitch block.");

    var label = Encoding.ASCII.GetString(data.Slice(at + 3, LabelLength)).TrimEnd(' ', '\0');
    var stride = data[at + 34];
    var height = data[at + 35];
    var colorCount = data[at + ColorCountOffset] + 1;
    var colors = data.Slice(at + ColorCountOffset + 1, colorCount).ToArray();

    var stitchBlockAt = at + HeaderSize;
    var stitchBlockLength = data[stitchBlockAt + 2] | (data[stitchBlockAt + 3] << 8) | (data[stitchBlockAt + 4] << 16);
    if (stitchBlockLength < StitchHeaderSize || stitchBlockLength > data.Length - stitchBlockAt)
      throw new InvalidDataException($"{formatName} PEC stitch block runs past the end of the file.");

    var width = BinaryPrimitives.ReadUInt16LittleEndian(data[(stitchBlockAt + 8)..]);
    var designHeight = BinaryPrimitives.ReadUInt16LittleEndian(data[(stitchBlockAt + 10)..]);
    var stitchEnd = stitchBlockAt + stitchBlockLength;

    // The icons are previews; a file that stops short of them still has every stitch.
    var icons = new List<byte[]>();
    var iconSize = stride * height;
    if (iconSize > 0)
      for (var i = 0; i <= colorCount && stitchEnd + (long)(i + 1) * iconSize <= data.Length; ++i)
        icons.Add(data.Slice(stitchEnd + i * iconSize, iconSize).ToArray());

    return new(label, stride, height, colors, stitchBlockAt + StitchHeaderSize, stitchEnd, width, designHeight, icons);
  }

  /// <summary>Decodes the stitch records between <paramref name="at"/> and <paramref name="end"/>.</summary>
  /// <remarks>The list always ends in <see cref="RecordKind.End"/>; a block without one is refused.</remarks>
  public static List<Record> Decode(ReadOnlySpan<byte> data, int at, int end, string formatName) {
    var records = new List<Record>();
    while (at < end) {
      // The end marker's zero may be the first byte after the block (pyembroidery writes FF alone).
      if (at + 1 < data.Length && data[at] == 0xFF && data[at + 1] == 0x00) {
        records.Add(new(RecordKind.End, 0, 0, false, false));
        return records;
      }

      if (at + 1 < end && data[at] == 0xFE && data[at + 1] == 0xB0) {
        if (at + 2 >= end)
          throw new InvalidDataException($"{formatName} colour change runs past the end of the stitch block.");
        at += 3;
        records.Add(new(RecordKind.ColorChange, 0, 0, false, false));
        continue;
      }

      var flags = 0;
      var dx = ReadAxis(data, ref at, end, ref flags, formatName);
      var dy = ReadAxis(data, ref at, end, ref flags, formatName);
      records.Add(new(RecordKind.Move, dx, dy, (flags & 0x10) != 0, (flags & 0x20) != 0));
    }

    throw new InvalidDataException($"{formatName} stitch block has no end marker.");
  }

  /// <summary>Reads one axis value: seven bits signed, or twelve with the top bit set, whose bits 0x30 go to <paramref name="flags"/>.</summary>
  internal static int ReadAxis(ReadOnlySpan<byte> data, ref int at, int end, ref int flags, string formatName) {
    if (at >= end)
      throw new InvalidDataException($"{formatName} stitch axis runs past the end of the stitch block.");

    var first = data[at++];
    if ((first & 0x80) == 0)
      return (first & 0x40) == 0 ? first : first - 0x80;

    if (at >= end)
      throw new InvalidDataException($"{formatName} long stitch axis runs past the end of the stitch block.");

    flags |= first & 0x30;
    var value = ((first & 0x0F) << 8) | data[at++];
    return (value & 0x800) == 0 ? value : value - 0x1000;
  }

  /// <summary>Writes a section: header, stitch block and icons.</summary>
  /// <param name="output">Where to.</param>
  /// <param name="label">At most 16 ASCII characters.</param>
  /// <param name="colorIndices">One chart index per colour block, 1 to 256 of them.</param>
  /// <param name="records">The stitch records, end marker included.</param>
  /// <param name="width">The design width.</param>
  /// <param name="height">The design height.</param>
  /// <param name="icons">Blocks + 1 icons of <see cref="IconSize"/> bytes.</param>
  public static void Write(Stream output, string label, ReadOnlySpan<byte> colorIndices, ReadOnlySpan<byte> records, int width, int height, IReadOnlyList<byte[]> icons) {
    if (colorIndices.Length is < 1 or > MaximumBlocks)
      throw new ArgumentException($"PEC holds between 1 and {MaximumBlocks} colour blocks.", nameof(colorIndices));
    if (width is < 0 or > ushort.MaxValue || height is < 0 or > ushort.MaxValue)
      throw new ArgumentOutOfRangeException(nameof(width), "PEC design extents may not exceed 65535 units per axis.");

    var stitchBlockLength = StitchHeaderSize + records.Length;
    if (stitchBlockLength > MaximumStitchBlockLength)
      throw new ArgumentException("PEC stitch data exceeds the 24-bit block length.", nameof(records));

    var header = new byte[HeaderSize];
    header.AsSpan().Fill(0x20);
    "LA:"u8.CopyTo(header);
    var labelBytes = Encoding.ASCII.GetBytes(label);
    if (labelBytes.Length > LabelLength)
      throw new ArgumentException($"PEC labels hold at most {LabelLength} characters.", nameof(label));
    labelBytes.CopyTo(header, 3);
    header[19] = 0x0D;
    header[32] = 0xFF;
    header[33] = 0x00;
    header[34] = IconStride;
    header[35] = IconHeight;
    header[ColorCountOffset] = (byte)(colorIndices.Length - 1);
    colorIndices.CopyTo(header.AsSpan(ColorCountOffset + 1));
    output.Write(header);

    Span<byte> stitchHeader = stackalloc byte[StitchHeaderSize];
    stitchHeader.Clear();
    stitchHeader[2] = (byte)stitchBlockLength;
    stitchHeader[3] = (byte)(stitchBlockLength >> 8);
    stitchHeader[4] = (byte)(stitchBlockLength >> 16);
    stitchHeader[5] = 0x31;
    stitchHeader[6] = 0xFF;
    stitchHeader[7] = 0xF0;
    BinaryPrimitives.WriteUInt16LittleEndian(stitchHeader[8..10], (ushort)width);
    BinaryPrimitives.WriteUInt16LittleEndian(stitchHeader[10..12], (ushort)height);
    BinaryPrimitives.WriteUInt16LittleEndian(stitchHeader[12..14], 0x01E0);
    BinaryPrimitives.WriteUInt16LittleEndian(stitchHeader[14..16], 0x01B0);
    output.Write(stitchHeader);
    output.Write(records);

    foreach (var icon in icons) {
      if (icon.Length != IconSize)
        throw new ArgumentException($"PEC icons are {IconSize} bytes.", nameof(icons));
      output.Write(icon);
    }
  }

  /// <summary>pyembroidery's blank icon: a rounded frame.</summary>
  public static byte[] BlankIcon() => (byte[])_Blank.Clone();

  private static readonly byte[] _Blank = Convert.FromHexString(
    "000000000000f0ffffffff0f080000000010040000000020"
    + string.Concat(System.Linq.Enumerable.Repeat("020000000040", 30))
    + "040000000020080000000010f0ffffffff0f000000000000");

  /// <summary>Marks the points of <paramref name="points"/> scaled into <paramref name="icon"/>, as pyembroidery's draw_scaled does.</summary>
  /// <param name="bounds">The design bounds the points are scaled from.</param>
  /// <param name="points">The positions to mark.</param>
  /// <param name="icon">The icon to mark in.</param>
  /// <param name="buffer">The margin, in icon pixels, kept free in total.</param>
  public static void DrawScaled((double MinX, double MinY, double MaxX, double MaxY) bounds, IEnumerable<(double X, double Y)> points, byte[] icon, int buffer) {
    var diagramWidth = bounds.MaxX - bounds.MinX;
    var diagramHeight = bounds.MaxY - bounds.MinY;
    const int graphicWidth = IconStride * 8;
    var graphicHeight = icon.Length / (double)IconStride;
    if (diagramWidth == 0)
      diagramWidth = 1;
    if (diagramHeight == 0)
      diagramHeight = 1;

    var scale = Math.Min((graphicWidth - buffer) / diagramWidth, (graphicHeight - buffer) / diagramHeight);
    var translateX = -(bounds.MaxX + bounds.MinX) / 2 * scale + graphicWidth / 2.0;
    var translateY = -(bounds.MaxY + bounds.MinY) / 2 * scale + graphicHeight / 2;

    foreach (var (px, py) in points) {
      var x = (long)Math.Floor(px * scale + translateX);
      var y = (long)Math.Floor(py * scale + translateY);
      // pyembroidery marks byte y * stride + x / 8 and skips what falls outside the list.
      var index = y * IconStride + x / 8;
      if (x < 0 || y < 0 || index >= icon.Length)
        continue;
      icon[index] |= (byte)(1 << (int)(x % 8));
    }
  }
}
