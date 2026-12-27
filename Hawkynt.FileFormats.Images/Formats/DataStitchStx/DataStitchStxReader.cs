using System;
using System.IO;
using FileFormat.Core;
using FileFormat.Embroidery;

namespace FileFormat.DataStitchStx;

/// <summary>Reads the stitches out of a Data Stitch STX embroidery file.</summary>
/// <remarks>
/// Converted from pyembroidery 1.5.1's <c>StxReader.py</c> (MIT; see THIRD-PARTY-NOTICE.pyembroidery.txt in
/// Formats/Embroidery), so the stitch list read here is the one pyembroidery reads from the same bytes.
/// Control values and bit positions are copied exactly.
/// Only the stitch block is read, through the EXP record decoder (<see cref="FileFormat.Exp.ExpReader"/>,
/// lenient as pyembroidery's <c>read_exp_stitches</c>); pyembroidery
/// leaves the colour block unread too.
/// </remarks>
public static class DataStitchStxReader {

  private const int _StitchOffsetPosition = 0x14;

  public static DataStitchStxFile FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    if (!file.Exists)
      throw new FileNotFoundException("Data Stitch STX file not found.", file.FullName);

    return FromSpan(File.ReadAllBytes(file.FullName));
  }

  public static DataStitchStxFile FromStream(Stream stream) => FromSpan(StreamBytes.ReadAll(stream));

  public static DataStitchStxFile FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return FromSpan(data);
  }

  public static DataStitchStxFile FromSpan(ReadOnlySpan<byte> data) {
    if (data.Length < _StitchOffsetPosition + 4 || !data[..5].SequenceEqual("STX1."u8))
      throw new InvalidDataException("Not a Data Stitch STX: the file does not begin with STX1.");

    var start = System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(data[_StitchOffsetPosition..]);
    if (start > (uint)data.Length)
      throw new InvalidDataException($"STX stitch block offset {start} lies past the end of the {data.Length}-byte file.");

    var stitches = FileFormat.Exp.ExpReader.ReadStitches(data[(int)start..], lenient: true);
    return new DataStitchStxFile { Pattern = new EmbroideryPattern { Stitches = stitches }.Validated("Data Stitch STX") };
  }
}
