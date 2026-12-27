using System;
using System.IO;
using FileFormat.Core;
using FileFormat.Embroidery;

namespace FileFormat.SpxEmbroidery;

/// <summary>Reads the stitches out of a SPX embroidery file.</summary>
/// <remarks>
/// Converted from pyembroidery 1.5.1's <c>SpxReader.py</c> (MIT; see THIRD-PARTY-NOTICE.pyembroidery.txt in
/// Formats/Embroidery), so the stitch list read here is the one pyembroidery reads from the same bytes.
/// Control values and bit positions are copied exactly.
/// Each record is two bytes not understood, Y and X as signed big-endian words, a signed byte
/// subtracted from Y, and two more bytes not understood. A record cut short at the end of the file
/// is dropped, and no end is appended, exactly as there.
/// </remarks>
public static class SpxEmbroideryReader {

  /// <summary>Where the stitch records start.</summary>
  public const int HeaderSize = 0x11E;

  private const int _RecordSize = 9;

  public static SpxEmbroideryFile FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    if (!file.Exists)
      throw new FileNotFoundException("SPX file not found.", file.FullName);

    return FromSpan(File.ReadAllBytes(file.FullName));
  }

  public static SpxEmbroideryFile FromStream(Stream stream) => FromSpan(StreamBytes.ReadAll(stream));

  public static SpxEmbroideryFile FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return FromSpan(data);
  }

  public static SpxEmbroideryFile FromSpan(ReadOnlySpan<byte> data) {
    if (data.Length < HeaderSize || !data[..5].SequenceEqual("%spx%"u8))
      throw new InvalidDataException("Not an SPX design: the file does not begin with %spx%.");

    var output = new StitchListBuilder();
    for (var at = HeaderSize; at + _RecordSize <= data.Length; at += _RecordSize) {
      long dy = -(short)(data[at + 2] << 8 | data[at + 3]);
      long dx = (short)(data[at + 4] << 8 | data[at + 5]);
      dy -= (sbyte)data[at + 6];
      output.Stitch(dx, dy);
    }

    return new SpxEmbroideryFile { Pattern = new EmbroideryPattern { Stitches = output.Stitches }.Validated("SPX") };
  }
}
