using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using FileFormat.Dst;

namespace FileFormat.PfaffMax;

/// <summary>Reads Pfaff MAX embroidery files.</summary>
/// <remarks>
/// Converted from pyembroidery's <c>MaxReader.py</c> (MIT): the stitch count at 0xD5, then that many
/// records of X (24-bit little-endian, signed), a byte, Y and a byte, each an absolute stitch.
/// Where pyembroidery would fail with a Python error on a count the file cannot hold, this refuses
/// the file.
/// </remarks>
public static class PfaffMaxReader {

  private const int _RecordSize = 8;

  public static PfaffMaxFile FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    if (!file.Exists)
      throw new FileNotFoundException("MAX file not found.", file.FullName);

    return FromSpan(File.ReadAllBytes(file.FullName));
  }

  public static PfaffMaxFile FromStream(Stream stream) => FromSpan(StreamBytes.ReadAll(stream));

  public static PfaffMaxFile FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return FromSpan(data);
  }

  public static PfaffMaxFile FromSpan(ReadOnlySpan<byte> data) {
    if (data.Length < PfaffMaxFile.StitchCountOffset + 4)
      throw new InvalidDataException("Data too small for a MAX header.");
    if (data[0] != (byte)'V' || data[1] != (byte)'C' || data[2] != (byte)'S' || data[3] != (byte)'M')
      throw new InvalidDataException("Not a Pfaff MAX: the file does not begin with VCSM.");

    var count = BinaryPrimitives.ReadUInt32LittleEndian(data[PfaffMaxFile.StitchCountOffset..]);
    var recordsAt = PfaffMaxFile.StitchCountOffset + 4;
    if (count > (uint)((data.Length - recordsAt) / _RecordSize))
      throw new InvalidDataException($"MAX states {count} stitches; the file holds {(data.Length - recordsAt) / _RecordSize}. It is truncated.");

    var stitches = new List<DstStitch>((int)count + 1);
    var x = 0;
    var y = 0;
    for (var i = 0; i < (int)count; ++i) {
      var at = recordsAt + i * _RecordSize;
      x = _Signed24(data[at] | data[at + 1] << 8 | data[at + 2] << 16);
      y = _Signed24(data[at + 4] | data[at + 5] << 8 | data[at + 6] << 16);
      stitches.Add(new(x, y, DstCommand.Stitch));
    }

    stitches.Add(new(x, y, DstCommand.End));
    if (!DstRenderer.Sews(stitches))
      throw new InvalidDataException("MAX carries no stitches.");

    StitchPicture.RequireDrawable(stitches, "MAX");
    return new PfaffMaxFile { Header = data[..PfaffMaxFile.StitchCountOffset].ToArray(), Stitches = stitches };
  }

  private static int _Signed24(int value) => (value & 0x800000) != 0 ? value - 0x1000000 : value;
}
