using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Text;
using FileFormat.Dst;
using FileFormat.Pes;
using FileFormat.Phb;

namespace FileFormat.Phc;

/// <summary>Reads Brother PHC embroidery files.</summary>
/// <remarks>
/// Converted from pyembroidery's <c>PhcReader.py</c> (MIT). The thread count is a 16-bit value at
/// 0x4D followed by one chart index per thread. The byte at 0x2B is added to the 16-bit offset at
/// 0x30; there a 16-bit length is skipped, then a 32-bit length plus ten bytes, then the PEC colour
/// count, and the stitches start that count plus 0x1D bytes after it. Where pyembroidery would seek
/// past the end of the file, this refuses it; stitches that run to the end of the file without an
/// end marker end there, as in pyembroidery.
/// </remarks>
public static class PhcReader {

  public static PhcFile FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    if (!file.Exists)
      throw new FileNotFoundException("PHC file not found.", file.FullName);

    return FromSpan(File.ReadAllBytes(file.FullName));
  }

  public static PhcFile FromStream(Stream stream) => FromSpan(StreamBytes.ReadAll(stream));

  public static PhcFile FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return FromSpan(data);
  }

  public static PhcFile FromSpan(ReadOnlySpan<byte> data) {
    if (data.Length < 0x4F)
      throw new InvalidDataException("Data too small for a PHC header.");
    if (data[0] != (byte)'#' || data[1] != (byte)'P' || data[2] != (byte)'H' || data[3] != (byte)'C')
      throw new InvalidDataException("Not a PHC: the file does not begin with #PHC.");

    var colorCount = BinaryPrimitives.ReadUInt16LittleEndian(data[0x4D..]);
    if (0x4F + colorCount > data.Length)
      throw new InvalidDataException("PHC thread list runs past the end of the file.");

    var threads = new List<DstThread>(colorCount);
    for (var i = 0; i < colorCount; ++i)
      threads.Add(PecDesign.Thread(data[0x4F + i] % 65));

    long offset = BinaryPrimitives.ReadUInt16LittleEndian(data[0x30..]) + (long)data[0x2B];
    offset += 2 + _U16(data, offset);
    offset += 4 + 10 + (long)_U32(data, offset);
    if (offset < 0 || offset >= data.Length)
      throw new InvalidDataException("PHC section chain leads past the end of the file.");

    var stitchesAt = offset + 1 + data[(int)offset] + 0x1D;
    if (stitchesAt >= data.Length)
      throw new InvalidDataException("PHC PEC stitches start past the end of the file.");

    var stitches = PesReader.ReadPecStitches(data, (int)stitchesAt, "PHC", endAtEndOfData: true);
    PecDesign.DuplicateColorsAsStops(stitches, threads);
    if (!DstRenderer.Sews(stitches))
      throw new InvalidDataException("PHC carries no stitches.");

    StitchPicture.RequireDrawable(stitches, "PHC");
    return new PhcFile {
      Version = Encoding.ASCII.GetString(data.Slice(4, 4)),
      Stitches = stitches,
      Threads = threads,
    };
  }

  private static int _U16(ReadOnlySpan<byte> data, long at)
    => at >= 0 && at + 2 <= data.Length
      ? BinaryPrimitives.ReadUInt16LittleEndian(data[(int)at..])
      : throw new InvalidDataException("PHC section chain leads past the end of the file.");

  private static uint _U32(ReadOnlySpan<byte> data, long at)
    => at >= 0 && at + 4 <= data.Length
      ? BinaryPrimitives.ReadUInt32LittleEndian(data[(int)at..])
      : throw new InvalidDataException("PHC section chain leads past the end of the file.");
}
