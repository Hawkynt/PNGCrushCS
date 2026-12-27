using System;
using System.IO;
using FileFormat.Core;
using FileFormat.Embroidery;

namespace FileFormat.JanomeJpx;

/// <summary>Reads the stitches out of a Janome JPX embroidery file.</summary>
/// <remarks>
/// Converted from pyembroidery 1.5.1's <c>JpxReader.py</c> (MIT; see THIRD-PARTY-NOTICE.pyembroidery.txt in
/// Formats/Embroidery), so the stitch list read here is the one pyembroidery reads from the same bytes.
/// Control values and bit positions are copied exactly.
/// A colour change moves on only when both its X and its Y are non-zero, as it does there.
/// </remarks>
public static class JanomeJpxReader {

  private const int _ColorCountPosition = 0x20;
  private const int _ColorListPosition = 0x3C;

  public static JanomeJpxFile FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    if (!file.Exists)
      throw new FileNotFoundException("Janome JPX file not found.", file.FullName);

    return FromSpan(File.ReadAllBytes(file.FullName));
  }

  public static JanomeJpxFile FromStream(Stream stream) => FromSpan(StreamBytes.ReadAll(stream));

  public static JanomeJpxFile FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return FromSpan(data);
  }

  internal static bool LooksLikeJpx(ReadOnlySpan<byte> data) {
    if (data.Length < _ColorListPosition)
      return false;

    var start = System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(data);
    var colors = System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(data[_ColorCountPosition..]);
    return start >= _ColorListPosition + colors * 4L && start < (uint)data.Length && colors < 256;
  }

  public static JanomeJpxFile FromSpan(ReadOnlySpan<byte> data) {
    if (!LooksLikeJpx(data))
      throw new InvalidDataException("Not a Janome JPX: the header's stitch offset and colour count do not fit the file.");

    var start = (int)System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(data);
    var count = (int)System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(data[_ColorCountPosition..]);
    var indices = new int[count];
    for (var i = 0; i < count; ++i)
      indices[i] = System.Buffers.Binary.BinaryPrimitives.ReadInt32LittleEndian(data[(_ColorListPosition + i * 4)..]);

    var output = new StitchListBuilder();
    var at = start;
    while (at + 2 <= data.Length) {
      var b0 = data[at];
      var b1 = data[at + 1];
      at += 2;
      if (b0 != 0x80) {
        output.Stitch((sbyte)b0, -(sbyte)b1);
        continue;
      }

      if (at + 2 > data.Length)
        break;

      long x = (sbyte)data[at];
      long y = -(sbyte)data[at + 1];
      at += 2;
      if (b1 == 0x02) {
        output.Move(x, y);
        continue;
      }

      if (b1 == 0x01) {
        output.ColorChange();
        if (x != 0 && y != 0)
          output.Move(x, y);
        continue;
      }

      break; // 0x10 is the end; anything else is not understood.
    }

    output.End();
    return new JanomeJpxFile {
      Pattern = new EmbroideryPattern { Stitches = output.Stitches }.Validated("Janome JPX"),
      ColorIndices = indices,
    };
  }
}
