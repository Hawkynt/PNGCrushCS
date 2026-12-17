using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace FileFormat.CameraRaw;

/// <summary>Pentax TIFF sensor IFDs with predictive Huffman compression.</summary>
internal static class PefSensorDecoder {

  private const ushort _Compression = 65535;
  private const ushort _Exif = 0x8769;
  private const ushort _MakerNote = 0x927c;
  private const ushort _HuffmanTable = 0x0220;
  private const int _MaxDirectories = 64;

  internal sealed record Frame(CameraRawSensor Sensor, uint Offset, uint Length);
  internal sealed record Header(string Model, Frame[] Frames, ushort[] Table);

  internal static bool Claims(ReadOnlySpan<byte> data) {
    if (!_IsTiff(data))
      return false;
    // Ordinary TIFFs reach this signature check too. Avoid copying their entire raster.
    var window = data[..Math.Min(data.Length, 1 << 20)].ToArray();
    if (Claims(window))
      return true;
    if (window.Length == data.Length)
      return false;

    try {
      using var directories = _Directories(window).GetEnumerator();
      return directories.MoveNext() && !directories.Current.Has(RawTiffParser.TAG_DNG_VERSION)
        && _IsPentax(directories.Current.Text(RawTiffParser.TAG_MAKE)) && Claims(data.ToArray());
    } catch (InvalidDataException) {
      return false;
    }
  }

  internal static bool Claims(byte[] data) {
    if (!_IsTiff(data))
      return false;
    try {
      using var directories = _Directories(data).GetEnumerator();
      if (!directories.MoveNext())
        return false;
      var root = directories.Current;
      if (root.Has(RawTiffParser.TAG_DNG_VERSION) || !_IsPentax(root.Text(RawTiffParser.TAG_MAKE)))
        return false;

      do {
        if (directories.Current.Value(RawTiffParser.TAG_COMPRESSION) == _Compression)
          return true;
      } while (directories.MoveNext());
    } catch (InvalidDataException) {
      // A prefix can legitimately end before the sensor directory; it cannot establish a signature.
    }
    return false;
  }

  private static bool _IsTiff(ReadOnlySpan<byte> data)
    => data.Length >= 8 && (data.StartsWith("II*\0"u8) || data.StartsWith("MM\0*"u8));

  private static bool _IsPentax(string make)
    => make.StartsWith("PENTAX", StringComparison.OrdinalIgnoreCase)
       || make.StartsWith("RICOH", StringComparison.OrdinalIgnoreCase)
       || make.Equals("SAMSUNG TECHWIN", StringComparison.OrdinalIgnoreCase);

  // The same bounded TIFF directory reader used for Olympus. Normal TIFF offsets are relative
  // to the file, but Pentax's two MakerNote variants can choose their own byte order and base.
  private static IEnumerable<OrfDirectory> _Directories(byte[] data) {
    var little = data[0] == 'I';
    var pending = new Stack<uint>();
    var visited = new HashSet<uint>();
    pending.Push(RawTiffParser.ReadUInt32(data, 4, little));
    while (pending.TryPop(out var offset)) {
      if (offset == 0)
        continue;
      if (offset < 8 || offset > (uint)(data.Length - 2) || !visited.Add(offset) || visited.Count > _MaxDirectories)
        throw new InvalidDataException("Pentax TIFF directory offset, cycle or count is invalid.");

      var directory = new OrfDirectory(data, (int)offset, little, 0);
      yield return directory;
      if (directory.Next != 0)
        pending.Push((uint)directory.Next);
      if (directory.TryGet(RawTiffParser.TAG_SUB_IFDS, out var sub)) {
        if (sub.Count > _MaxDirectories)
          throw new InvalidDataException("Pentax TIFF has too many SubIFDs.");
        var offsets = directory.Values(RawTiffParser.TAG_SUB_IFDS);
        for (var i = offsets.Length - 1; i >= 0; --i)
          pending.Push(offsets[i]);
      }
    }
  }

  internal static Header ReadHeader(byte[] data) {
    if (!_IsTiff(data))
      throw new InvalidDataException("Not a Pentax TIFF raw file.");

    var directories = _Directories(data).ToArray();
    if (directories.Length == 0)
      throw new InvalidDataException("Pentax raw has no TIFF directories.");

    var root = directories[0];
    if (!_IsPentax(root.Text(RawTiffParser.TAG_MAKE)) || root.Has(RawTiffParser.TAG_DNG_VERSION))
      throw new InvalidDataException("Not a Pentax PEF raw file.");

    var candidates = directories.Where(d => d.Value(RawTiffParser.TAG_COMPRESSION) == _Compression).ToArray();
    if (candidates.Length is not (1 or 4))
      throw new InvalidDataException($"Pentax raw has {candidates.Length} compressed sensor frames; expected one or four.");

    var note = _FindMakerNote(data, directories);
    if (note?.Value(0x0008) == 7 && candidates.Length != 4)
      throw new InvalidDataException("Pentax pixel-shift raw must contain four sensor frames.");

    ushort[] table;
    if (note != null && note.TryGet(_HuffmanTable, out var entry)) {
      if (entry.Type != 7 || (long)entry.ValueAt + entry.Count > data.Length)
        throw new InvalidDataException("Pentax MakerNote Huffman table is invalid or truncated.");
      table = PentaxHuffman.Table(data.AsSpan(entry.ValueAt, (int)entry.Count), note.LittleEndian, true);
    } else
      table = PentaxHuffman.Table([], false, false);

    var frames = candidates.Select(d => _Frame(d, note)).ToArray();
    var first = frames[0].Sensor;
    if (frames.Any(f => f.Sensor.Width != first.Width || f.Sensor.Height != first.Height || f.Sensor.BitsPerSample != first.BitsPerSample))
      throw new InvalidDataException("Pentax pixel-shift sensor frames have inconsistent geometry or precision.");

    return new(root.Text(RawTiffParser.TAG_MODEL), frames, table);
  }

  private static OrfDirectory? _FindMakerNote(byte[] data, OrfDirectory[] directories) {
    foreach (var directory in directories) {
      var exif = directory.Value(_Exif);
      var source = directory;
      if (exif is > 0) {
        if (exif > (uint)(data.Length - 2))
          throw new InvalidDataException("Pentax EXIF directory is outside the file.");
        source = new(data, (int)exif.Value, directory.LittleEndian, 0);
      }

      if (!source.TryGet(_MakerNote, out var note))
        continue;

      if (note.Count < 6 || (long)note.ValueAt + note.Count > data.Length)
        throw new InvalidDataException("Pentax MakerNote is truncated.");
      var bytes = data.AsSpan(note.ValueAt, (int)note.Count);
      if (bytes.StartsWith("AOC\0"u8))
        return _NoteDirectory(data, note.ValueAt, bytes, 4, 6, 0);
      if (bytes.StartsWith("PENTAX"u8))
        return _NoteDirectory(data, note.ValueAt, bytes, 8, 10, note.ValueAt);

      throw new InvalidDataException("Unsupported Pentax MakerNote header.");
    }
    return null;
  }

  private static OrfDirectory _NoteDirectory(byte[] data, int offset, ReadOnlySpan<byte> note, int orderAt, int ifdAt, int baseOffset) {
    if (note.Length < ifdAt + 2)
      throw new InvalidDataException("Pentax MakerNote directory is truncated.");
    var little = note[orderAt..].StartsWith("II"u8);
    if (!little && !note[orderAt..].StartsWith("MM"u8))
      throw new InvalidDataException("Pentax MakerNote byte order is invalid.");
    var count = RawTiffParser.ReadUInt16(data, offset + ifdAt, little);
    if (ifdAt + 2L + 12L * count + 4 > note.Length)
      throw new InvalidDataException("Pentax MakerNote directory overruns its declared length.");
    // A bad offset on the Huffman entry must not turn it into an absent table and trigger
    // the legacy fallback. Validate its range even if the generic directory reader would skip it.
    for (var i = 0; i < count; ++i) {
      var at = offset + ifdAt + 2 + i * 12;
      if (RawTiffParser.ReadUInt16(data, at, little) != _HuffmanTable)
        continue;
      var length = RawTiffParser.ReadUInt32(data, at + 4, little);
      var valueAt = length <= 4 ? at + 8L : (long)baseOffset + RawTiffParser.ReadUInt32(data, at + 8, little);
      var end = baseOffset == 0 ? data.Length : offset + (long)note.Length;
      if (valueAt + length > end)
        throw new InvalidDataException("Pentax Huffman table points outside its container.");
    }
    return new(data, offset + ifdAt, little, baseOffset);
  }

  private static Frame _Frame(OrfDirectory directory, OrfDirectory? note) {
    var width = directory.Value(RawTiffParser.TAG_IMAGE_WIDTH) ?? 0;
    var height = directory.Value(RawTiffParser.TAG_IMAGE_LENGTH) ?? 0;
    var bits = directory.Value(RawTiffParser.TAG_BITS_PER_SAMPLE) ?? 0;
    if (width is 0 or > 8384 || height is 0 or > 6208 || bits is not (12 or 14)
        || (directory.Value(RawTiffParser.TAG_SAMPLES_PER_PIXEL) ?? 1) != 1)
      throw new InvalidDataException($"Invalid Pentax sensor geometry or precision: {width} x {height}, {bits} bits.");

    if (!directory.TryGet(RawTiffParser.TAG_STRIP_OFFSETS, out var offsets) || offsets.Count != 1
        || !directory.TryGet(RawTiffParser.TAG_STRIP_BYTE_COUNTS, out var counts) || counts.Count != 1)
      throw new InvalidDataException("Pentax compression 65535 requires exactly one strip per frame.");

    var offset = directory.Value(RawTiffParser.TAG_STRIP_OFFSETS) ?? 0;
    var length = directory.Value(RawTiffParser.TAG_STRIP_BYTE_COUNTS) ?? 0;
    if (offset < 8 || length == 0 || (ulong)width * height > 8UL * length)
      throw new InvalidDataException("Invalid Pentax sensor strip offset or length.");

    var photo = directory.Value(RawTiffParser.TAG_PHOTOMETRIC_INTERPRETATION);
    var monochrome = (photo is 1 or 34892) || note?.Value(0x0008) == 9;
    byte[] cfa = monochrome ? [] : [0, 1, 1, 2];
    if (!monochrome && directory.TryGet(RawTiffParser.TAG_CFA_PATTERN, out var pattern)) {
      if (pattern.Count != 4 || pattern.Type is not (1 or 7))
        throw new InvalidDataException("Unsupported Pentax CFA pattern.");
      if (directory.TryGet(RawTiffParser.TAG_CFA_REPEAT_PATTERN_DIM, out var dimensions)
          && (dimensions.Count != 2 || directory.Value(RawTiffParser.TAG_CFA_REPEAT_PATTERN_DIM, 0) != 2
              || directory.Value(RawTiffParser.TAG_CFA_REPEAT_PATTERN_DIM, 1) != 2))
        throw new InvalidDataException("Unsupported Pentax CFA repeat dimensions.");

      cfa = directory.Values(RawTiffParser.TAG_CFA_PATTERN).Select(v => (byte)v).ToArray();
      if (cfa.Count(v => v == 0) != 1 || cfa.Count(v => v == 1) != 2 || cfa.Count(v => v == 2) != 1)
        throw new InvalidDataException("Invalid Pentax CFA colour.");
    }

    var black = note != null && note.TryGet(0x0200, out var levels) && levels.Count == 4
      ? note.Values(0x0200).Select(v => (int)v).ToArray() : new[] { 0 };
    float[]? balance = null;
    if (note != null && note.TryGet(0x0201, out var wb) && wb.Count == 4) {
      var coefficients = note.Values(0x0201);
      if (coefficients[0] > 0 && coefficients[1] > 0 && coefficients[3] > 0)
        balance = [coefficients[0] / (float)coefficients[1], 1f, coefficients[3] / (float)coefficients[1]];
    }

    return new(new() {
      Width = (int)width, Height = (int)height, BitsPerSample = (int)bits,
      CfaWidth = monochrome ? 0 : 2, CfaHeight = monochrome ? 0 : 2, CfaPattern = cfa,
      BlackLevels = black, WhiteLevel = (1 << (int)bits) - 1, WhiteBalance = balance,
      Codec = $"Pentax Huffman {bits}-bit",
    }, offset, length);
  }

  internal static CameraRawSensor Decode(byte[] data, Header header, int index) {
    var frame = header.Frames[index];
    if ((ulong)frame.Offset + frame.Length > (ulong)data.Length)
      throw new InvalidDataException("Pentax sensor strip is truncated or outside the file.");

    var sensor = frame.Sensor;
    var samples = PentaxHuffman.Decode(data.AsSpan((int)frame.Offset, (int)frame.Length),
      sensor.Width, sensor.Height, sensor.BitsPerSample, header.Table);
    return new() {
      Width = sensor.Width, Height = sensor.Height, BitsPerSample = sensor.BitsPerSample,
      Samples = samples, CfaWidth = sensor.CfaWidth, CfaHeight = sensor.CfaHeight, CfaPattern = sensor.CfaPattern,
      BlackLevels = sensor.BlackLevels, WhiteLevel = sensor.WhiteLevel, WhiteBalance = sensor.WhiteBalance,
      Codec = sensor.Codec,
    };
  }
}
