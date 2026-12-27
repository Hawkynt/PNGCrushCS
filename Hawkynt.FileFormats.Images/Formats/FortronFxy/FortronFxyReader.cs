using System;
using System.IO;
using FileFormat.Core;
using FileFormat.Embroidery;

namespace FileFormat.FortronFxy;

/// <summary>Reads the stitches out of a Fortron FXY embroidery file.</summary>
/// <remarks>
/// Converted from pyembroidery 1.5.1's <c>FxyReader.py</c> (MIT; see THIRD-PARTY-NOTICE.pyembroidery.txt in
/// Formats/Embroidery), so the stitch list read here is the one pyembroidery reads from the same bytes.
/// Control values and bit positions are copied exactly.
/// The records are decoded by <see cref="StitchRecords.ReadZ"/>, shared with DSZ.
/// </remarks>
public static class FortronFxyReader {

  /// <summary>Where the stitch records start.</summary>
  public const int HeaderSize = 0x100;

  public static FortronFxyFile FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    if (!file.Exists)
      throw new FileNotFoundException("Fortron FXY file not found.", file.FullName);

    return FromSpan(File.ReadAllBytes(file.FullName));
  }

  public static FortronFxyFile FromStream(Stream stream) => FromSpan(StreamBytes.ReadAll(stream));

  public static FortronFxyFile FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return FromSpan(data);
  }

  public static FortronFxyFile FromSpan(ReadOnlySpan<byte> data) {
    if (data.Length < HeaderSize)
      throw new InvalidDataException($"Data too small for the {HeaderSize}-byte FXY header.");

    var stitches = StitchRecords.ReadZ(data[HeaderSize..]);
    return new FortronFxyFile { Pattern = new EmbroideryPattern { Stitches = stitches }.Validated("Fortron FXY") };
  }
}
