using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using FileFormat.Core;
using FileFormat.Embroidery;

namespace FileFormat.TajimaTbf;

/// <summary>Reads the stitches out of a Tajima TBF embroidery file.</summary>
/// <remarks>
/// Converted from pyembroidery 1.5.1's <c>TbfReader.py</c> (MIT; see THIRD-PARTY-NOTICE.pyembroidery.txt
/// in Formats/Embroidery), so the stitch list read here is the one pyembroidery reads from the same
/// bytes. Offsets and command values are copied exactly. As there, a jump of no distance is a trim,
/// and a needle change whose entry in the needle order is zero is a stop.
/// </remarks>
public static class TajimaTbfReader {

  /// <summary>Where the stitch records start.</summary>
  public const int HeaderSize = 0x600;

  internal const int NamePosition = 0x83;
  internal const int NameLength = 0x10;
  internal const int NeedleOrderPosition = 0x10A;
  internal const int NeedleOrderLength = 0x100;
  internal const int ThreadsPosition = 0x20E;
  internal const byte ThreadMarker = 0x45;

  private static readonly UTF8Encoding _StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

  public static TajimaTbfFile FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    if (!file.Exists)
      throw new FileNotFoundException("Tajima TBF file not found.", file.FullName);

    return FromSpan(File.ReadAllBytes(file.FullName));
  }

  public static TajimaTbfFile FromStream(Stream stream) => FromSpan(StreamBytes.ReadAll(stream));

  public static TajimaTbfFile FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return FromSpan(data);
  }

  /// <summary>Whether the bytes begin with a TBF version: <c>3.00</c> and a space, or <c>03.00</c>.</summary>
  internal static bool LooksLikeHeader(ReadOnlySpan<byte> header)
    => header.Length >= 5 && (header[..5].SequenceEqual("3.00 "u8) || header[..5].SequenceEqual("03.00"u8));

  public static TajimaTbfFile FromSpan(ReadOnlySpan<byte> data) {
    if (data.Length < HeaderSize)
      throw new InvalidDataException($"Data too small for the {HeaderSize}-byte TBF header.");
    if (!LooksLikeHeader(data))
      throw new InvalidDataException("Not a Tajima TBF: the header does not begin with the version 3.00.");

    var label = "Untitled";
    try {
      label = _StrictUtf8.GetString(data.Slice(NamePosition, NameLength)).Trim();
    } catch (DecoderFallbackException) {
      // pyembroidery leaves the name unset when it is not UTF-8.
    }

    var order = data.Slice(NeedleOrderPosition, NeedleOrderLength);
    var threads = new List<EmbroideryThread>();
    for (var at = ThreadsPosition; at + 5 <= HeaderSize && data[at] == ThreadMarker; at += 5)
      threads.Add(new(data[at + 1] << 16 | data[at + 2] << 8 | data[at + 3]));

    var output = new StitchListBuilder();
    var changes = 0;
    for (var at = HeaderSize; at + 3 <= data.Length; at += 3) {
      var x = (sbyte)data[at];
      var y = (sbyte)data[at + 1];
      var command = data[at + 2];
      if (command == 0x80) {
        output.Stitch(x, -y);
        continue;
      }

      if (command == 0x81) {
        if (changes >= NeedleOrderLength)
          throw new InvalidDataException($"TBF changes needle more than the {NeedleOrderLength} times its needle order holds.");

        var needle = order[changes++];
        if (needle == 0)
          output.Stop();
        else
          output.NeedleChange(needle);
        continue;
      }

      if (command == 0x90) {
        if (x == 0 && y == 0)
          output.Trim();
        else
          output.Move(x, -y);
        continue;
      }

      if (command == 0x40) {
        output.Stop();
        continue;
      }

      if (command == 0x86) {
        output.Trim();
        continue;
      }

      break; // 0x8F is the end; anything else is not understood.
    }

    output.End();
    return new TajimaTbfFile { Pattern = new EmbroideryPattern { Label = label, Stitches = output.Stitches, Threads = threads }.Validated("Tajima TBF") };
  }
}
