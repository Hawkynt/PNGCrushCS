using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace FileFormat.Nitf;

/// <summary>Reads NITF and NSIF files from bytes, streams or files.</summary>
public static class NitfReader {

  /// <summary>Where the length of the file is, unless the file says when it will be downgraded.</summary>
  private const int _LENGTH_OFFSET = 342;

  /// <summary>How long the event is at which a file is downgraded, and what announces it.</summary>
  private const int _DOWNGRADE_EVENT = 40;
  private const string _HAS_DOWNGRADE_EVENT = "999998";

  /// <summary>What a file that was still being written gives as its length.</summary>
  private const string _UNKNOWN_LENGTH = "999999999999";

  public static NitfFile FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    return file.Exists ? FromBytes(File.ReadAllBytes(file.FullName)) : throw new FileNotFoundException("NITF file not found.", file.FullName);
  }

  public static NitfFile FromStream(Stream stream) => FromBytes(StreamBytes.ReadAll(stream));

  public static NitfFile FromSpan(ReadOnlySpan<byte> data) => FromBytes(data.ToArray());

  public static NitfFile FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return _Read(data, false);
  }

  /// <summary>Reads the headers of a file of which only the beginning may be there.</summary>
  internal static NitfFile? TryReadHeaders(ReadOnlySpan<byte> data) {
    try {
      return _Read(data.ToArray(), true);
    } catch (Exception e) when (e is InvalidDataException or NotSupportedException) {
      return null;
    }
  }

  /// <summary>Which version a file starts with, or <c>null</c> where it is none.</summary>
  internal static NitfVersion? VersionOf(ReadOnlySpan<byte> data) => data.Length < 9 ? null : Encoding.Latin1.GetString(data[..9]) switch {
    "NITF01.10" => NitfVersion.Nitf11,
    "NITF02.00" => NitfVersion.Nitf20,
    "NITF02.10" => NitfVersion.Nitf21,
    "NSIF01.00" => NitfVersion.Nsif10,
    _ => null,
  };

  internal static bool IsNew(NitfVersion version) => version is NitfVersion.Nitf21 or NitfVersion.Nsif10;

  private static NitfFile _Read(byte[] data, bool isPart) {
    if (VersionOf(data) is not { } version) {
      if (data.Length < 9)
        throw new InvalidDataException($"A NITF file has at least 9 bytes, and this one has {data.Length}.");

      var name = Encoding.Latin1.GetString(data, 0, 9);
      throw new InvalidDataException(name.StartsWith("NITF", StringComparison.Ordinal) || name.StartsWith("NSIF", StringComparison.Ordinal)
        ? $"{name} is not a version of NITF that is read: these are NITF01.10, NITF02.00, NITF02.10 and NSIF01.00."
        : "This is not a NITF file.");
    }

    var start = 0;
    if (!isPart && _LengthField(data, version) == _UNKNOWN_LENGTH)
      start = _FindStreamingHeader(data);

    var fields = new NitfFields(data, start, data.Length);
    fields.Skip(9);
    fields.Skip(2 + 4);
    var station = fields.Text(10);
    var date = fields.Text(14);
    var title = fields.Text(80);
    var classification = SkipSecurity(fields, version);
    fields.Skip(5 + 5 + 1);
    if (IsNew(version))
      fields.Skip(3 + 24 + 18);
    else
      fields.Skip(27 + 18);

    fields.Skip(12);
    var headerLength = fields.Int(6);

    // The segments follow the header in the order in which it lists them.
    long next = headerLength;
    var images = new List<NitfImage>();
    var imageSegments = _Segments(fields, 6, 10, ref next);
    var graphics = _Segments(fields, 4, 6, ref next).Count;
    var labels = _Segments(fields, 4, 3, ref next).Count;
    var texts = _Segments(fields, 4, 5, ref next).Count;
    var extensionSegments = _Segments(fields, 4, 9, ref next).Count;
    _Segments(fields, 4, 7, ref next);
    if (!isPart && next > data.Length)
      throw new InvalidDataException($"The NITF file ends after {data.Length} of {next} bytes.");

    var extensions = new List<NitfExtension>();
    if (fields.Position - start + 5 <= headerLength)
      fields.Extensions(extensions);
    if (fields.Position - start + 5 <= headerLength)
      fields.Extensions(extensions);

    foreach (var (offset, subheader, length) in imageSegments) {
      // The first picture is all that a look at the beginning of a file asks for.
      if (isPart && offset + subheader > data.Length)
        break;

      images.Add(NitfImage.Read(data, version, (int)offset, subheader, length));
    }

    return new(data) {
      Version = version,
      Title = title,
      Classification = classification,
      Date = date,
      OriginatingStation = station,
      Extensions = extensions,
      Images = images,
      ImageSegmentCount = imageSegments.Count,
      OtherSegmentCount = graphics + labels + texts + extensionSegments,
    };
  }

  /// <summary>Steps over the security fields, which all headers have, and returns the first: the classification.</summary>
  internal static char SkipSecurity(NitfFields fields, NitfVersion version) {
    var classification = fields.Text(1) is [var c, ..] ? c : ' ';
    if (IsNew(version)) {
      fields.Skip(2 + 11 + 2 + 20 + 2 + 8 + 4 + 1 + 8 + 43 + 1 + 40 + 1 + 8 + 15);
      return classification;
    }

    fields.Skip(40 + 40 + 40 + 20 + 20);
    if (fields.Text(6) == _HAS_DOWNGRADE_EVENT)
      fields.Skip(_DOWNGRADE_EVENT);

    return classification;
  }

  private static string? _LengthField(byte[] data, NitfVersion version) {
    var offset = _LENGTH_OFFSET;
    if (!IsNew(version) && data.Length > 286 && Encoding.Latin1.GetString(data, 280, 6) == _HAS_DOWNGRADE_EVENT)
      offset += _DOWNGRADE_EVENT;

    return data.Length >= offset + 12 ? Encoding.Latin1.GetString(data, offset, 12) : null;
  }

  /// <summary>Finds the header at the end of a file whose length was not known when the first one was written.</summary>
  /// <remarks>MIL-STD-2500C, 5.8.3.2: STREAMING_FILE_HEADER, enclosed by its length and one delimiter on either side.</remarks>
  private static int _FindStreamingHeader(ReadOnlySpan<byte> data) {
    ReadOnlySpan<byte> before = [0x0A, 0x6E, 0x1D, 0x97], after = [0x0E, 0xCA, 0x14, 0xBF];
    if (data.Length > 22 && data[^11..^7].SequenceEqual(after)
        && int.TryParse(Encoding.Latin1.GetString(data[^7..]), NumberStyles.None, CultureInfo.InvariantCulture, out var length)
        && data.Length - 22 >= length) {
      var start = data.Length - 11 - length;
      if (data[(start - 4)..start].SequenceEqual(before) && data[(start - 11)..(start - 4)].SequenceEqual(data[^7..]))
        return start;
    }

    throw new InvalidDataException("The NITF file does not know its length, and the header that would is not at its end.");
  }

  /// <summary>Reads how long the segments of one kind are and moves the end of the file behind them.</summary>
  private static List<(long Offset, int Subheader, long Length)> _Segments(NitfFields fields, int subheaderDigits, int lengthDigits, ref long next) {
    var count = fields.Int(3);
    var result = new List<(long, int, long)>(count);
    for (var i = 0; i < count; ++i) {
      var (subheader, length) = (fields.Int(subheaderDigits), fields.Number(lengthDigits));
      result.Add((next, subheader, length));
      next += subheader + length;
    }

    return result;
  }
}
