using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Text;
using FileFormat.Dst;
using FileFormat.Pes;

namespace FileFormat.Phb;

/// <summary>Reads Brother PHB embroidery files.</summary>
/// <remarks>
/// Converted from pyembroidery's <c>PhbReader.py</c> (MIT). The thread count is a 16-bit value at
/// 0x71 followed by one chart index per thread. The PEC block is found by a chain of lengths: start
/// at 0x52 and add the 32-bit value at 0x54; at that position add the 32-bit value there plus two;
/// at that position add the 32-bit value there. Fourteen bytes on is the PEC colour count, and the
/// stitches start that count plus 0x15 bytes after it. Where pyembroidery would seek past the end of
/// the file, this refuses it; stitches that run to the end of the file without an end marker end
/// there, as in pyembroidery (Star.phb, the one public PHB, ends that way).
/// </remarks>
public static class PhbReader {

  public static PhbFile FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    if (!file.Exists)
      throw new FileNotFoundException("PHB file not found.", file.FullName);

    return FromSpan(File.ReadAllBytes(file.FullName));
  }

  public static PhbFile FromStream(Stream stream) => FromSpan(StreamBytes.ReadAll(stream));

  public static PhbFile FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return FromSpan(data);
  }

  public static PhbFile FromSpan(ReadOnlySpan<byte> data) {
    if (data.Length < 0x73)
      throw new InvalidDataException("Data too small for a PHB header.");
    if (data[0] != (byte)'#' || data[1] != (byte)'P' || data[2] != (byte)'H' || data[3] != (byte)'B')
      throw new InvalidDataException("Not a PHB: the file does not begin with #PHB.");

    var colorCount = BinaryPrimitives.ReadUInt16LittleEndian(data[0x71..]);
    if (0x73 + colorCount > data.Length)
      throw new InvalidDataException("PHB thread list runs past the end of the file.");

    var threads = new List<DstThread>(colorCount);
    for (var i = 0; i < colorCount; ++i)
      threads.Add(PecDesign.Thread(data[0x73 + i] % 65));

    long offset = 0x52 + (long)_U32(data, 0x54);
    offset += _U32(data, offset) + 2L;
    offset += _U32(data, offset);
    var pecColorsAt = offset + 14;
    if (pecColorsAt >= data.Length)
      throw new InvalidDataException("PHB section chain leads past the end of the file.");

    var stitchesAt = pecColorsAt + 1 + data[(int)pecColorsAt] + 0x15;
    if (stitchesAt >= data.Length)
      throw new InvalidDataException("PHB PEC stitches start past the end of the file.");

    var stitches = PesReader.ReadPecStitches(data, (int)stitchesAt, "PHB", endAtEndOfData: true);
    PecDesign.DuplicateColorsAsStops(stitches, threads);
    if (!DstRenderer.Sews(stitches))
      throw new InvalidDataException("PHB carries no stitches.");

    StitchPicture.RequireDrawable(stitches, "PHB");
    return new PhbFile {
      Version = Encoding.ASCII.GetString(data.Slice(4, 4)),
      Stitches = stitches,
      Threads = threads,
    };
  }

  private static uint _U32(ReadOnlySpan<byte> data, long at)
    => at >= 0 && at + 4 <= data.Length
      ? BinaryPrimitives.ReadUInt32LittleEndian(data[(int)at..])
      : throw new InvalidDataException("PHB section chain leads past the end of the file.");
}
