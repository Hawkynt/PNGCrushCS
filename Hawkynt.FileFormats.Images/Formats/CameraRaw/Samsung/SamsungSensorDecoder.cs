using System;
using System.Collections.Generic;
using System.IO;

namespace FileFormat.CameraRaw;

/// <summary>Reads Samsung SRW TIFF directories and dispatches their sensor strips.</summary>
internal static class SamsungSensorDecoder {

  private const ushort _RowOffsets = 40976;
  private const int _ClaimWindow = 1 << 20;
  private const int _MaxDirectories = 256;

  private sealed record Header(CameraRawSensor Sensor, int Compression, uint Offset, uint Count, uint? Rows, bool Msb);

  internal static bool Claims(ReadOnlySpan<byte> data) {
    if (!_HasTiffMagic(data))
      return false;

    // Most TIFFs are not Samsung. Inspect only the bounded initial directory
    // window first; inspect the full span only for a matching make.
    var window = data[..Math.Min(data.Length, _ClaimWindow)].ToArray();
    try {
      var root = _Root(window);
      if (!_IsSamsung(root))
        return false;
      return data.Length == window.Length ? Claims(window) : Claims(data.ToArray());
    } catch (InvalidDataException) {
      return false;
    }
  }

  internal static bool Claims(byte[] data) {
    if (!_HasTiffMagic(data))
      return false;
    try {
      var root = _Root(data);
      if (!_IsSamsung(root))
        return false;

      // A regular TIFF from a Samsung camera is not an SRW.
      foreach (var directory in _Directories(data, root))
        if (_IsSensor(directory))
          return true;
      return false;
    } catch (InvalidDataException) {
      return false;
    }
  }

  private static bool _HasTiffMagic(ReadOnlySpan<byte> data)
    => data.Length >= 16 && (data[..4].SequenceEqual("II*\0"u8) || data[..4].SequenceEqual("MM\0*"u8));

  private static bool _IsSamsung(OrfDirectory root)
    => !root.Has(50706) && root.Text(271).Equals("SAMSUNG", StringComparison.OrdinalIgnoreCase);

  internal static string Model(byte[] data) => _Root(data).Text(272);

  internal static CameraRawSensor ReadHeader(byte[] data) => _ReadHeader(data).Sensor;

  internal static CameraRawSensor Decode(byte[] data) {
    var header = _ReadHeader(data);
    var sensor = header.Sensor;
    var strip = _Range(data, header.Offset, header.Count, "strip");
    var samples = header.Compression switch {
      32770 when header.Rows is { } rows => SamsungDecompressor.V0(strip,
        _Range(data, rows, (uint)sensor.Height * 4, "V0 row table"), sensor.Width, sensor.Height, sensor.BitsPerSample),
      32772 => SamsungDecompressor.V1(strip, sensor.Width, sensor.Height),
      32773 => SamsungDecompressor.V2(strip, sensor.Width, sensor.Height, sensor.BitsPerSample),
      _ => SamsungDecompressor.Uncompressed(strip, sensor.Width, sensor.Height, sensor.BitsPerSample, header.Msb),
    };

    return new() {
      Width = sensor.Width,
      Height = sensor.Height,
      Samples = samples,
      BitsPerSample = sensor.BitsPerSample,
      CfaWidth = sensor.CfaWidth,
      CfaHeight = sensor.CfaHeight,
      CfaPattern = sensor.CfaPattern,
      BlackLevels = sensor.BlackLevels,
      WhiteLevel = sensor.WhiteLevel,
      WhiteBalance = sensor.WhiteBalance,
      CropLeft = sensor.CropLeft,
      CropTop = sensor.CropTop,
      CropWidth = sensor.CropWidth,
      CropHeight = sensor.CropHeight,
      Codec = sensor.Codec,
    };
  }

  private static InvalidDataException _Invalid(string reason) => new($"Invalid Samsung SRW: {reason}.");

  private static OrfDirectory _Root(byte[] data) {
    if (data.Length < 8)
      throw _Invalid("missing TIFF header");
    var little = data[0] == 'I';
    var at = RawTiffParser.ReadFirstIfdOffset(data, little);
    return new(data, at, little, 0);
  }

  // Reuse the bounds-checked TIFF directory reader used for Olympus. SRW uses ordinary
  // TIFF-relative offsets, including SubIFDs, and needs no Olympus-specific interpretation.
  private static IEnumerable<OrfDirectory> _Directories(byte[] data, OrfDirectory root) {
    var pending = new Queue<uint>();
    var visited = new HashSet<uint>();
    var first = (uint)RawTiffParser.ReadFirstIfdOffset(data, root.LittleEndian);
    pending.Enqueue(first);
    while (pending.TryDequeue(out var next)) {
      if (!visited.Add(next))
        continue;
      if (visited.Count > _MaxDirectories)
        throw _Invalid("too many TIFF directories");
      if (next >= data.Length)
        throw _Invalid("directory offset outside the available TIFF header");

      var directory = next == first ? root : new OrfDirectory(data, (int)next, root.LittleEndian, 0);
      yield return directory;
      if (directory.Next != 0)
        pending.Enqueue((uint)directory.Next);
      if (directory.TryGet(330, out var sub)) {
        if (sub.Count > _MaxDirectories)
          throw _Invalid("too many SubIFDs");
        foreach (var offset in directory.Values(330))
          if (offset != 0)
            pending.Enqueue(offset);
      }
    }
  }

  private static bool _IsSensor(OrfDirectory dir)
    => dir.Value(259) is 32769 or 32770 or 32772 or 32773
       || dir.Value(262) == 32803;

  private static Header _ReadHeader(byte[] data) {
    var root = _Root(data);
    if (!root.Text(271).Equals("SAMSUNG", StringComparison.OrdinalIgnoreCase) || root.Has(50706))
      throw _Invalid("not a Samsung sensor TIFF");

    OrfDirectory? raw = null;
    foreach (var directory in _Directories(data, root)) {
      if (!_IsSensor(directory))
        continue;
      raw = directory;
      break;
    }

    if (raw == null)
      throw _Invalid("no sensor directory");
    if (raw.Value(259) is not (32769 or 32770 or 32772 or 32773))
      throw _Invalid($"unsupported compression {raw.Value(259)}");

    var compression = (int)raw.Value(259)!.Value;
    var depth = (int)(raw.Value(258) ?? 0);
    var width = raw.Value(256) ?? 0;
    var height = raw.Value(257) ?? 0;
    if (depth is not (12 or 14) || (compression == 32772 && depth != 12))
      throw _Invalid($"unsupported {depth}-bit compression {compression}");
    // Samsung cameras state three samples per pixel for their single-sample CFA strip.
    if ((raw.Value(277) ?? 1) is not (1 or 3))
      throw _Invalid("sensor must state one or three samples per pixel");

    uint? rows = null;
    if (compression == 32770 && raw.TryGet(_RowOffsets, out var table)) {
      if (table.Type != 4 || table.Count != 1)
        throw _Invalid("V0 row table pointer must be one TIFF LONG");
      rows = raw.Value(_RowOffsets);
    }

    var geometryValid = compression switch {
      32770 when rows.HasValue => width is >= 16 and <= 5546 && height is > 0 and <= 3714,
      32772 => width is > 0 and <= 5664 && width % 32 == 0 && height is > 0 and <= 3714 && height % 2 == 0,
      32773 => width is > 0 and <= 6496 && width % 16 == 0 && height is > 0 and <= 4336,
      _ => width is > 0 and <= 5632 && height is > 0 and <= 3720,
    };
    if (!geometryValid)
      throw _Invalid($"unsupported {width} × {height} geometry for compression {compression}");

    var offset = _StripValue(raw, 273);
    var count = _StripValue(raw, 279);
    // TIFF: RowsPerStrip at or above the height is one strip (NX3000 and NX mini state the width).
    if (raw.Value(278) is { } rowsPerStrip && rowsPerStrip < height)
      throw _Invalid("sensor must occupy one strip");
    if (offset == 0 || count == 0 || offset > int.MaxValue || count > int.MaxValue)
      throw _Invalid("invalid sensor strip offset or byte count");

    // Header-only detection cannot require the sensor strip to have arrived yet.
    // Reject implausibly short declared strips before allocating even on full input.
    var pixels = (long)width * height;
    var minimum = compression switch {
      32770 when rows.HasValue => ((width + 15L) / 16 * 9 * height + 7) / 8,
      32772 => (pixels * 2 + 7) / 8,
      32773 => 16 + (height - 1L) * 16 + 4,
      _ => (width * (long)depth + 7) / 8 * height,
    };
    if (count < minimum)
      throw _Invalid("declared strip is too short for the sensor geometry");

    var model = root.Text(272);
    var msb = compression == 32770 && !rows.HasValue && depth == 12
              && model is not ("NX20" or "NX200" or "NX210" or "NX1000" or "NX1100");
    var codec = compression switch {
      32770 when rows.HasValue => "Samsung V0",
      32772 => "Samsung V1",
      32773 => "Samsung V2",
      _ => "Samsung uncompressed",
    };

    var pattern = _Pattern(raw, model, compression);
    var (left, top, cropWidth, cropHeight) = _Crop(model, (int)width, (int)height);
    var (black, white) = _Levels(model, depth);
    var balance = _WhiteBalance(data, root, raw);
    var sensor = new CameraRawSensor {
      Width = (int)width,
      Height = (int)height,
      BitsPerSample = depth,
      CfaWidth = 2,
      CfaHeight = 2,
      CfaPattern = pattern,
      BlackLevels = [black],
      WhiteLevel = white,
      WhiteBalance = balance,
      CropLeft = left,
      CropTop = top,
      CropWidth = cropWidth,
      CropHeight = cropHeight,
      Codec = codec,
    };

    return new(sensor, compression, offset, count, rows, msb);
  }

  private static uint _StripValue(OrfDirectory dir, ushort tag) {
    if (!dir.TryGet(tag, out var entry) || entry.Count != 1 || entry.Type is not (3 or 4))
      throw _Invalid("exactly one sensor strip is required");
    return dir.Value(tag)!.Value;
  }

  private static ReadOnlySpan<byte> _Range(byte[] data, uint offset, uint count, string name) {
    if ((long)offset + count > data.Length)
      throw _Invalid($"{name} extends past the end of the file");
    return data.AsSpan((int)offset, (int)count);
  }

  private static byte[] _Pattern(OrfDirectory dir, string model, int compression) {
    if (dir.TryGet(33422, out var tag) && tag.Count == 4 && tag.Type is 1 or 7
        && dir.Value(33421, 0) == 2 && dir.Value(33421, 1) == 2) {
      var pattern = new byte[4];
      var mask = 0;
      for (var i = 0; i < 4; ++i) {
        var c = dir.Value(33422, i)!.Value;
        if (c > 2)
          throw _Invalid("invalid CFA color");
        pattern[i] = (byte)c;
        mask += c switch { 0 => 1, 1 => 4, _ => 16 };
      }
      if (mask != 25 || (pattern[0] == 1) != (pattern[3] == 1))
        throw _Invalid("invalid Bayer CFA pattern");
      return pattern;
    }

    // Camera database defaults where the raw directory does not state the CFA.
    return model switch {
      "NX5" or "NX10" or "NX11" or "NX100" => [2, 1, 1, 0],
      "EX1" or "EX2F" or "WB2000" or "NX mini" => [0, 1, 1, 2],
      _ when compression == 32773 || model.StartsWith("NX", StringComparison.Ordinal) || model == "EK-GN120" => [1, 0, 2, 1],
      _ => [0, 1, 1, 2],
    };
  }

  // RawSpeed camera database, crop values relative to the stored sensor edges.
  private static (int Left, int Top, int Width, int Height) _Crop(string model, int width, int height) {
    var crop = model switch {
      "NX5" or "NX10" or "NX11" or "NX100" => (17, 8, 4602, 3068),
      "NX20" or "NX200" or "NX210" or "NX1000" or "NX1100" => (89, 17, width - 160, height - 72),
      "NX2000" or "NX30" or "NX300" or "NX300M" or "EK-GN120" => (45, 25, width - 56, height - 54),
      "NX3000" or "NX3300" => (96, 42, width - 128, height - 66),
      "NX mini" => (100, 22, width - 124, height - 40),
      "NX500" => (0, 0, width - 16, height - 16),
      "EX1" => (0, 10, width - 52, height - 32),
      "EX2F" => (22, 12, width - 170, height - 30),
      "WB2000" => (0, 2, width - 10, height - 4),
      _ => (0, 0, width, height),
    };
    return crop.Item3 > 0 && crop.Item4 > 0 && crop.Item1 + crop.Item3 <= width && crop.Item2 + crop.Item4 <= height
      ? crop : (0, 0, width, height);
  }

  private static (int Black, int White) _Levels(string model, int depth) => (model, depth) switch {
    ("NX1" or "NX500", 14) => (128, 16100),
    ("NX1" or "NX500", 12) => (32, 4000),
    ("EX1", 14) => (0, 15600),
    ("EX2F" or "NX mini" or "WB2000", 12) => (0, 4000),
    _ => (0, (1 << depth) - 1),
  };

  private static float[]? _WhiteBalance(byte[] data, OrfDirectory root, OrfDirectory raw) {
    // When present, Samsung's uncorrected RGGB values are accompanied by four
    // black reference values. The first green is the normalization reference.
    try {
      foreach (var directory in new[] { raw, root }) {
        var result = _Balance(directory);
        if (result != null)
          return result;
      }

      if (root.Value(34665) is { } exifAt && exifAt < data.Length) {
        var exif = new OrfDirectory(data, (int)exifAt, root.LittleEndian, 0);
        if (exif.TryGet(37500, out var note) && note.ValueAt + 2L <= data.Length) {
          var maker = new OrfDirectory(data, note.ValueAt, root.LittleEndian, 0);
          return _Balance(maker);
        }
      }
    } catch (InvalidDataException) {
      // A missing or unreadable optional maker note must not cost the mosaic.
    }

    return null;
  }

  private static float[]? _Balance(OrfDirectory dir) {
    if (!dir.TryGet(0xa021, out var levels) || !dir.TryGet(0xa028, out var black)
        || levels.Count != 4 || black.Count != 4)
      return null;

    var red = (long)dir.Value(0xa021, 0)!.Value - dir.Value(0xa028, 0)!.Value;
    var green = (long)dir.Value(0xa021, 1)!.Value - dir.Value(0xa028, 1)!.Value;
    var blue = (long)dir.Value(0xa021, 3)!.Value - dir.Value(0xa028, 3)!.Value;
    return red > 0 && green > 0 && blue > 0 ? [red / (float)green, 1, blue / (float)green] : null;
  }
}
