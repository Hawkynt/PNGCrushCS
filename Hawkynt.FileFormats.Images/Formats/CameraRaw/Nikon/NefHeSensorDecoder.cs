using System;
using System.Collections.Generic;
using System.IO;

namespace FileFormat.CameraRaw;

/// <summary>Decodes the sensor data of Nikon NEF files written in the High Efficiency (HE / HE★) modes.</summary>
/// <remarks>
/// An HE NEF is an ordinary NEF — a TIFF whose SubIFD holds the full-resolution mosaic with Nikon's
/// compression number 34713 — except that the strip is a TicoRAW codestream rather than Nikon's
/// lossless or lossy Huffman coding. As LibRaw does, the file is recognised by the camera model and the
/// JPEG XS start-of-codestream and capabilities markers at the start of the strip; the maker note's
/// compression value (13 and 14 in the files seen) is not relied upon. The black level (maker note
/// tag 0x003D) and the white balance (0x000C, red and blue multipliers) come from the Nikon maker note,
/// the colour filter layout from the raw directory's CFAPattern, and the white point is the codestream's
/// own bit depth.
/// <para/>
/// Sourcing: rung 1. The choice of decoder follows LibRaw's <c>src/metadata/tiff.cpp</c> (LGPL-2.1);
/// the maker-note tag numbers are the ones ExifTool's Nikon table documents (rung 4).
/// </remarks>
internal static class NefHeSensorDecoder {

  private const int _NikonCompression = 34713;
  private const ushort _Exif = 0x8769;
  private const ushort _MakerNote = 0x927c;
  private const ushort _WhiteBalanceLevels = 0x000c;
  private const ushort _BlackLevel = 0x003d;
  private const int _MaxDirectories = 64;

  /// <summary>The camera models LibRaw sends to its High Efficiency decoder; an exact name, or a prefix where it ends in a space-free model family.</summary>
  private static readonly string[] _ModelPrefixes = ["NIKON Z 9", "NIKON Z 8"];
  private static readonly string[] _Models = ["NIKON Z f", "NIKON Z6_3", "NIKON Z50_2", "NIKON Z5_2", "NIKON ZR"];

  private sealed record Header(string Model, int Width, int Height, int Offset, int Length, byte[] Pattern, int[] Black, float[]? Balance);

  /// <summary>Whether these bytes (all or the start of a file) are a High Efficiency NEF whose strip lies within them.</summary>
  internal static bool Claims(ReadOnlySpan<byte> data) {
    if (data.Length < 8 || !(data.StartsWith("II*\0"u8) || data.StartsWith("MM\0*"u8)))
      return false;

    // Every TIFF reaches this signature check; one whose first directories never name Nikon is
    // turned away without copying or walking it.
    if (data[..Math.Min(data.Length, 1 << 16)].IndexOf("NIKON"u8) < 0)
      return false;
    try {
      return _TryReadHeader(data.ToArray()) != null;
    } catch (Exception ex) when (ex is InvalidDataException or ArgumentException or IndexOutOfRangeException or OverflowException) {
      return false;
    }
  }

  /// <summary>Everything about the sensor except its samples, which are left empty.</summary>
  /// <exception cref="InvalidDataException">The file is not a High Efficiency NEF or its codestream header does not hold.</exception>
  internal static CameraRawSensor ReadHeader(byte[] data) {
    var header = _ReadHeader(data);
    var depth = NikonHeDecoder.ReadGeometry(data.AsSpan(header.Offset, header.Length).ToArray()).Depth;
    return _Sensor(header, [], depth);
  }

  /// <summary>The sensor with its samples decoded.</summary>
  /// <exception cref="InvalidDataException">The file is truncated, corrupt, or its codestream disagrees with the NEF.</exception>
  internal static CameraRawSensor Decode(byte[] data) {
    var header = _ReadHeader(data);
    var strip = data.AsSpan(header.Offset, header.Length).ToArray();
    var depth = NikonHeDecoder.ReadGeometry(strip).Depth;
    return _Sensor(header, NikonHeDecoder.Decode(strip, header.Width, header.Height), depth);
  }

  private static CameraRawSensor _Sensor(Header header, ushort[] samples, int depth) => new() {
    Width = header.Width,
    Height = header.Height,
    Samples = samples,
    BitsPerSample = depth,
    CfaWidth = 2,
    CfaHeight = 2,
    CfaPattern = header.Pattern,
    BlackLevels = header.Black,
    WhiteLevel = (1 << depth) - 1,
    WhiteBalance = header.Balance,
    Codec = $"Nikon High Efficiency {depth}-bit",
  };

  private static Header _ReadHeader(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    var header = _TryReadHeader(data) ?? throw new InvalidDataException("Not a Nikon NEF with a High Efficiency (TicoRAW) sensor strip.");
    if ((long)header.Offset + header.Length > data.Length)
      throw new InvalidDataException($"The NEF's High Efficiency strip needs {header.Length} bytes from offset {header.Offset}; the file ends at {data.Length}.");
    return header;
  }

  private static Header? _TryReadHeader(byte[] data) {
    if (data.Length < 8 || !(data[0] == 'I' && data[1] == 'I' && data[2] == 42 && data[3] == 0 || data[0] == 'M' && data[1] == 'M' && data[2] == 0 && data[3] == 42))
      return null;

    var directories = _Directories(data);
    if (directories.Count == 0)
      return null;

    var root = directories[0];
    var model = root.Text(RawTiffParser.TAG_MODEL);
    if (root.Has(RawTiffParser.TAG_DNG_VERSION) || !root.Text(RawTiffParser.TAG_MAKE).StartsWith("NIKON", StringComparison.OrdinalIgnoreCase)
        || !(Array.Exists(_ModelPrefixes, prefix => model.StartsWith(prefix, StringComparison.Ordinal)) || Array.IndexOf(_Models, model) >= 0))
      return null;

    foreach (var directory in directories) {
      if (directory.Value(RawTiffParser.TAG_COMPRESSION) != _NikonCompression)
        continue;

      var offset = directory.Value(RawTiffParser.TAG_STRIP_OFFSETS);
      var length = directory.Value(RawTiffParser.TAG_STRIP_BYTE_COUNTS);
      var width = directory.Value(RawTiffParser.TAG_IMAGE_WIDTH);
      var height = directory.Value(RawTiffParser.TAG_IMAGE_LENGTH);
      if (offset is not { } at || length is not { } size || width is not { } w || height is not { } h || at == 0)
        continue;
      // Only the markers decide what the strip is; a strip cut short by a truncated file is then refused by name.
      if (size < 4 || (long)at + 4 > data.Length || !NikonHeCodestream.StartsCodestream(data.AsSpan((int)at, 4)))
        continue;
      if (w is 0 or > 65535 || h is 0 or > 65535)
        throw new InvalidDataException($"A Nikon raw directory states a {w}×{h} sensor.");

      var pattern = _Pattern(directory);
      var (black, balance) = _MakerNoteLevels(data, directories);
      return new(model, (int)w, (int)h, (int)at, (int)Math.Min(size, int.MaxValue), pattern, black, balance);
    }

    return null;
  }

  /// <summary>The raw directory's 2×2 CFAPattern, RGGB where it states none.</summary>
  private static byte[] _Pattern(OrfDirectory directory) {
    var dims = directory.Values(RawTiffParser.TAG_CFA_REPEAT_PATTERN_DIM);
    var pattern = directory.Values(RawTiffParser.TAG_CFA_PATTERN);
    if (dims is [2, 2] && pattern.Length == 4 && Array.TrueForAll(pattern, static v => v <= 2))
      return [(byte)pattern[0], (byte)pattern[1], (byte)pattern[2], (byte)pattern[3]];
    return [0, 1, 1, 2];
  }

  private static List<OrfDirectory> _Directories(byte[] data) {
    var little = data[0] == 'I';
    var result = new List<OrfDirectory>();
    var pending = new Stack<uint>();
    var visited = new HashSet<uint>();
    pending.Push(RawTiffParser.ReadUInt32(data, 4, little));
    while (pending.TryPop(out var offset)) {
      if (offset == 0)
        continue;
      if (offset < 8 || offset > (uint)(data.Length - 2) || !visited.Add(offset) || visited.Count > _MaxDirectories)
        throw new InvalidDataException("A NEF directory offset, cycle or count is invalid.");

      var directory = new OrfDirectory(data, (int)offset, little, 0);
      result.Add(directory);
      if (directory.Next != 0)
        pending.Push((uint)directory.Next);
      var subs = directory.Values(RawTiffParser.TAG_SUB_IFDS);
      if (subs.Length > _MaxDirectories)
        throw new InvalidDataException("A NEF states too many SubIFDs.");
      for (var i = subs.Length - 1; i >= 0; --i)
        pending.Push(subs[i]);
    }

    return result;
  }

  /// <summary>The black level per filter position and the red/blue white balance from Nikon's maker note, where present.</summary>
  private static (int[] Black, float[]? Balance) _MakerNoteLevels(byte[] data, List<OrfDirectory> directories) {
    foreach (var directory in directories) {
      if (directory.Value(_Exif) is not { } exifAt || exifAt == 0 || exifAt > (uint)(data.Length - 2))
        continue;
      var exif = new OrfDirectory(data, (int)exifAt, directory.LittleEndian, 0);
      if (!exif.TryGet(_MakerNote, out var entry) || entry.Count < 18 || (long)entry.ValueAt + entry.Count > data.Length)
        continue;

      var start = entry.ValueAt;
      if (!data.AsSpan(start, 6).SequenceEqual("Nikon\0"u8))
        continue;

      // Version 2 maker notes carry a TIFF header of their own ten bytes in, and state offsets from it.
      var tiff = start + 10;
      var little = data[tiff] == 'I';
      var first = RawTiffParser.ReadUInt32(data, tiff + 4, little);
      if (first > entry.Count)
        continue;
      var note = new OrfDirectory(data, tiff + (int)first, little, tiff);

      var black = note.Values(_BlackLevel);
      int[] levels = black.Length == 4 ? [(int)black[0], (int)black[1], (int)black[2], (int)black[3]] : [0];

      float[]? balance = null;
      if (note.TryGet(_WhiteBalanceLevels, out var wb) && wb.Type == 5 && wb.Count >= 2 && (long)wb.ValueAt + 16 <= data.Length) {
        float Rational(int i) {
          var numerator = note.U32(wb.ValueAt + 8 * i);
          var denominator = note.U32(wb.ValueAt + 8 * i + 4);
          return denominator == 0 ? 0 : (float)numerator / denominator;
        }

        var red = Rational(0);
        var blue = Rational(1);
        if (red > 0 && blue > 0)
          balance = [red, 1f, blue];
      }

      return (levels, balance);
    }

    return ([0], null);
  }
}
