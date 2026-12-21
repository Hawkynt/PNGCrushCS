using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace FileFormat.CameraRaw;

/// <summary>Reads uncompressed Hasselblad/Imacon TIFF-based FFF CFA exposures.</summary>
/// <remarks>Compressed Hasselblad pixel-pair lossless JPEG and proprietary full-RGB variants are rejected,
/// not silently replaced by an embedded preview.</remarks>
internal static class HasselbladFffSensorDecoder {
  private const int _MaxDirectories = 64;
  private const int _MaxDimension = 32768;
  private const long _MaxSamples = 256L * 1024 * 1024;
  private const ushort _CfaPhotometric = 32803;

  internal sealed record Frame(CameraRawSensor Sensor, uint[] Offsets, uint[] Counts);
  internal sealed record Header(string Model, Frame[] Frames);

  private static bool _IsTiff(ReadOnlySpan<byte> data)
    => data.Length >= 8 && (data.StartsWith("II*\0"u8) || data.StartsWith("MM\0*"u8));

  private static bool _IsMake(string make)
    => make.StartsWith("Hasselblad", StringComparison.OrdinalIgnoreCase)
       || make.StartsWith("Imacon", StringComparison.OrdinalIgnoreCase);

  private static IEnumerable<OrfDirectory> _Directories(byte[] data) {
    var little = data[0] == 'I';
    var pending = new Stack<uint>();
    var visited = new HashSet<uint>();
    pending.Push(RawTiffParser.ReadUInt32(data, 4, little));
    while (pending.TryPop(out var offset)) {
      if (offset == 0)
        continue;
      if (offset < 8 || offset > (uint)(data.Length - 2) || !visited.Add(offset) || visited.Count > _MaxDirectories)
        throw new InvalidDataException("Hasselblad FFF TIFF directory offset, cycle, or count is invalid.");

      var directory = new OrfDirectory(data, (int)offset, little, 0);
      yield return directory;
      if (directory.Next != 0)
        pending.Push((uint)directory.Next);
      if (!directory.TryGet(RawTiffParser.TAG_SUB_IFDS, out var sub))
        continue;
      if (sub.Count > _MaxDirectories)
        throw new InvalidDataException("Hasselblad FFF contains too many SubIFDs.");
      var offsets = directory.Values(RawTiffParser.TAG_SUB_IFDS);
      for (var i = offsets.Length - 1; i >= 0; --i)
        pending.Push(offsets[i]);
    }
  }

  internal static bool Claims(ReadOnlySpan<byte> data) {
    if (!_IsTiff(data))
      return false;
    try {
      // The sensor directory may lie beyond a short signature window; the Make in IFD0 identifies it.
      var prefix = data[..Math.Min(data.Length, 1 << 20)].ToArray();
      var little = prefix[0] == 'I';
      var start = RawTiffParser.ReadUInt32(prefix, 4, little);
      if (start < 8 || start > (uint)(prefix.Length - 2))
        return false;
      var root = new OrfDirectory(prefix, (int)start, little, 0);
      return !root.Has(RawTiffParser.TAG_DNG_VERSION) && _IsMake(root.Text(RawTiffParser.TAG_MAKE));
    } catch (Exception ex) when (ex is InvalidDataException or ArgumentException) {
      return false;
    }
  }

  internal static Header ReadHeader(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    if (!Claims(data))
      throw new InvalidDataException("Not a Hasselblad or Imacon FFF TIFF.");
    var directories = _Directories(data).ToArray();
    var root = directories[0];
    var frames = directories
      .Where(d => d.Value(RawTiffParser.TAG_PHOTOMETRIC_INTERPRETATION) == _CfaPhotometric)
      .Select(_Frame).ToArray();
    if (frames.Length is < 1 or > 16)
      throw new InvalidDataException($"Hasselblad FFF has {frames.Length} CFA frames; expected 1 to 16.");
    var firstSensor = frames[0].Sensor;
    if (frames.Any(f => f.Sensor.Width != firstSensor.Width || f.Sensor.Height != firstSensor.Height
                        || f.Sensor.BitsPerSample != firstSensor.BitsPerSample))
      throw new InvalidDataException("Hasselblad FFF frames disagree on sensor geometry or bit depth.");
    return new(root.Text(RawTiffParser.TAG_MODEL), frames);
  }

  private static Frame _Frame(OrfDirectory d) {
    var width = d.Value(RawTiffParser.TAG_IMAGE_WIDTH) ?? 0;
    var height = d.Value(RawTiffParser.TAG_IMAGE_LENGTH) ?? 0;
    var bits = d.Value(RawTiffParser.TAG_BITS_PER_SAMPLE) ?? 0;
    var samples = d.Value(RawTiffParser.TAG_SAMPLES_PER_PIXEL) ?? 1;
    var compression = d.Value(RawTiffParser.TAG_COMPRESSION) ?? 1;
    if (width is 0 or > _MaxDimension || height is 0 or > _MaxDimension
        || (long)width * height > _MaxSamples || bits != 16 || samples != 1)
      throw new InvalidDataException($"Unsupported Hasselblad FFF CFA geometry: {width} x {height}, {bits} bits, {samples} channels.");
    if (compression != 1)
      throw new InvalidDataException($"Hasselblad FFF compression {compression} requires a maker-specific decoder and is not supported.");

    var offsets = d.Values(RawTiffParser.TAG_STRIP_OFFSETS);
    var counts = d.Values(RawTiffParser.TAG_STRIP_BYTE_COUNTS);
    if (offsets.Length == 0 || offsets.Length != counts.Length)
      throw new InvalidDataException("Hasselblad FFF CFA strip offsets and lengths disagree.");

    // The full TIFF strip length must exactly contain the raster, including every row of each strip.
    var expected = (long)width * height * 2;
    if (counts.Sum(x => (long)x) != expected)
      throw new InvalidDataException("Hasselblad FFF uncompressed CFA strip length does not match the sensor size.");

    var cfa = d.Values(RawTiffParser.TAG_CFA_PATTERN);
    var repeat = d.Values(RawTiffParser.TAG_CFA_REPEAT_PATTERN_DIM);
    if (repeat.Length > 0 && (repeat.Length != 2 || repeat[0] != 2 || repeat[1] != 2))
      throw new InvalidDataException("Unsupported Hasselblad FFF CFA repeat geometry.");
    if (cfa.Length != 0 && (cfa.Length != 4 || cfa.Any(x => x > 2)))
      throw new InvalidDataException("Unsupported Hasselblad FFF CFA pattern.");

    return new(new() {
      Width = (int)width, Height = (int)height, BitsPerSample = (int)bits,
      CfaWidth = 2, CfaHeight = 2,
      CfaPattern = cfa.Length == 4 ? cfa.Select(x => (byte)x).ToArray() : [0, 1, 1, 2],
      WhiteLevel = 65535, Codec = "Hasselblad FFF uncompressed 16-bit",
    }, offsets, counts);
  }

  internal static CameraRawSensor Decode(byte[] data, Header header, int index) {
    if ((uint)index >= (uint)header.Frames.Length)
      throw new ArgumentOutOfRangeException(nameof(index));
    var frame = header.Frames[index];
    var sensor = frame.Sensor;
    var output = new ushort[checked(sensor.Width * sensor.Height)];
    var pos = 0;
    for (var i = 0; i < frame.Offsets.Length; ++i) {
      var start = frame.Offsets[i];
      var length = frame.Counts[i];
      if (start < 8 || (ulong)start + length > (ulong)data.Length || (length & 1) != 0)
        throw new InvalidDataException("Hasselblad FFF CFA strip is truncated or misaligned.");
      var strip = data.AsSpan((int)start, (int)length);
      for (var j = 0; j < strip.Length; j += 2)
        output[pos++] = data[0] == 'I'
          ? (ushort)(strip[j] | strip[j + 1] << 8)
          : (ushort)(strip[j] << 8 | strip[j + 1]);
    }

    return new() {
      Width = sensor.Width, Height = sensor.Height, BitsPerSample = sensor.BitsPerSample,
      Samples = output, CfaWidth = sensor.CfaWidth, CfaHeight = sensor.CfaHeight,
      CfaPattern = sensor.CfaPattern, WhiteLevel = sensor.WhiteLevel, Codec = sensor.Codec,
    };
  }
}
