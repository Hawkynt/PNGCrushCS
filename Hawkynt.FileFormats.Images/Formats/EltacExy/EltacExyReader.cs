using System;
using System.IO;
using FileFormat.Core;
using FileFormat.Embroidery;

namespace FileFormat.EltacExy;

/// <summary>Reads the stitches out of an Eltac EXY embroidery file.</summary>
/// <remarks>
/// Converted from pyembroidery 1.5.1's <c>ExyReader.py</c> (MIT; see THIRD-PARTY-NOTICE.pyembroidery.txt in
/// Formats/Embroidery), so the stitch list read here is the one pyembroidery reads from the same bytes.
/// Control values and bit positions are copied exactly.
/// The records are decoded by <see cref="StitchRecords.ReadTajima"/>, the DST reading with its
/// trim recovery.
/// </remarks>
public static class EltacExyReader {

  /// <summary>Where the stitch records start.</summary>
  public const int HeaderSize = 0x100;

  /// <summary>Whether the bytes begin with the run of ASCII zeros EXY and FXY headers begin with.</summary>
  internal static bool LooksLikeHeader(ReadOnlySpan<byte> header) {
    var length = Math.Min(header.Length, 0x80);
    if (length < 8)
      return false;

    foreach (var b in header[..length])
      if (b != (byte)'0')
        return false;

    return true;
  }

  public static EltacExyFile FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    if (!file.Exists)
      throw new FileNotFoundException("Eltac EXY file not found.", file.FullName);

    return FromSpan(File.ReadAllBytes(file.FullName));
  }

  public static EltacExyFile FromStream(Stream stream) => FromSpan(StreamBytes.ReadAll(stream));

  public static EltacExyFile FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return FromSpan(data);
  }

  public static EltacExyFile FromSpan(ReadOnlySpan<byte> data) {
    if (data.Length < HeaderSize)
      throw new InvalidDataException($"Data too small for the {HeaderSize}-byte EXY header.");

    var stitches = StitchRecords.ReadTajima(data[HeaderSize..]);
    return new EltacExyFile { Pattern = new EmbroideryPattern { Stitches = stitches }.Validated("Eltac EXY") };
  }
}
