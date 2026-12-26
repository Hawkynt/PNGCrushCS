using System;
using System.IO;

namespace FileFormat.JpegLs;

/// <summary>Reads JPEG-LS (ITU-T T.87) files from bytes, streams, or file paths.</summary>
/// <remarks>Lossless and near-lossless scans, 2 to 16 bits per sample, preset parameters (LSE id 1), non-interleaved
/// line- and sample-interleaved scans. Mapping tables, subsampling and point transforms are refused by name.</remarks>
public static class JpegLsReader {

  internal const int MarkerSoi = 0xD8, MarkerEoi = 0xD9, MarkerSof55 = 0xF7, MarkerLse = 0xF8, MarkerSos = 0xDA;
  private const long _MaxSamples = 1L << 28;

  public static JpegLsFile FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    if (!file.Exists)
      throw new FileNotFoundException("JPEG-LS file not found.", file.FullName);

    return FromBytes(File.ReadAllBytes(file.FullName));
  }

  public static JpegLsFile FromStream(Stream stream) => FromBytes(StreamBytes.ReadAll(stream));

  public static JpegLsFile FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return FromSpan(data);
  }

  public static JpegLsFile FromSpan(ReadOnlySpan<byte> data) {
    if (data.Length < 4)
      throw new InvalidDataException("Data too small for a valid JPEG-LS file.");
    if (data[0] != 0xFF || data[1] != MarkerSoi)
      throw new InvalidDataException("Missing JPEG SOI marker (FF D8).");

    var bytes = data.ToArray();
    var pos = 2;
    int bits = 0, height = 0, width = 0, components = 0, near = 0;
    int maxVal = 0, t1 = 0, t2 = 0, t3 = 0, reset = 0;
    byte[] ids = [];
    int[]? samples = null;
    var decoded = Array.Empty<bool>();

    while (pos + 1 < bytes.Length) {
      if (bytes[pos] != 0xFF)
        throw new InvalidDataException($"JPEG-LS marker expected at {pos}.");
      while (pos + 1 < bytes.Length && bytes[pos + 1] == 0xFF)
        ++pos;
      var marker = bytes[pos + 1];
      pos += 2;
      if (marker == MarkerEoi)
        break;
      if (pos + 2 > bytes.Length)
        throw new InvalidDataException("JPEG-LS marker segment is cut short.");
      var length = (bytes[pos] << 8) | bytes[pos + 1];
      if (length < 2 || pos + length > bytes.Length)
        throw new InvalidDataException($"JPEG-LS marker 0x{marker:X2} segment length {length} runs past the data.");
      var segment = bytes.AsSpan(pos + 2, length - 2);
      pos += length;

      switch (marker) {
        case MarkerSof55: {
          if (segment.Length < 6)
            throw new InvalidDataException("JPEG-LS SOF55 segment is too short.");
          bits = segment[0];
          height = (segment[1] << 8) | segment[2];
          width = (segment[3] << 8) | segment[4];
          components = segment[5];
          if (bits is < 2 or > 16 || width < 1 || height < 1 || components is < 1 or > 4 || segment.Length < 6 + 3 * components)
            throw new InvalidDataException($"JPEG-LS frame {width}×{height}, {components} components of {bits} bits is not supported.");
          if ((long)width * height * components > _MaxSamples)
            throw new InvalidDataException($"JPEG-LS frame {width}×{height}×{components} is too large.");
          ids = new byte[components];
          for (var i = 0; i < components; ++i) {
            ids[i] = segment[6 + 3 * i];
            if (segment[7 + 3 * i] != 0x11)
              throw new NotSupportedException("JPEG-LS subsampled components are not supported.");
          }

          samples = new int[width * height * components];
          decoded = new bool[components];
          break;
        }

        case MarkerLse: {
          if (segment.Length < 1)
            throw new InvalidDataException("JPEG-LS LSE segment is empty.");
          if (segment[0] != 1)
            throw new NotSupportedException($"JPEG-LS LSE type {segment[0]} (mapping tables or extensions) is not supported.");
          if (segment.Length < 11)
            throw new InvalidDataException("JPEG-LS preset parameters segment is too short.");
          maxVal = (segment[1] << 8) | segment[2];
          t1 = (segment[3] << 8) | segment[4];
          t2 = (segment[5] << 8) | segment[6];
          t3 = (segment[7] << 8) | segment[8];
          reset = (segment[9] << 8) | segment[10];
          break;
        }

        case MarkerSos: {
          if (samples is null)
            throw new InvalidDataException("SOS marker found before SOF55.");
          var count = segment[0];
          if (count < 1 || segment.Length < 1 + 2 * count + 3)
            throw new InvalidDataException("JPEG-LS SOS segment is malformed.");
          var scan = new int[count];
          for (var i = 0; i < count; ++i) {
            var index = Array.IndexOf(ids, segment[1 + 2 * i]);
            if (index < 0)
              throw new InvalidDataException($"JPEG-LS scan names component {segment[1 + 2 * i]}, which the frame lacks.");
            if (segment[2 + 2 * i] != 0)
              throw new NotSupportedException("JPEG-LS mapping tables are not supported.");
            scan[i] = index;
          }

          near = segment[1 + 2 * count];
          var interleave = (JpegLsInterleaveMode)segment[2 + 2 * count];
          if ((segment[3 + 2 * count] & 0x0F) != 0)
            throw new NotSupportedException("JPEG-LS point transform is not supported.");
          if (interleave == JpegLsInterleaveMode.None && count != 1)
            throw new InvalidDataException("A non-interleaved JPEG-LS scan holds one component.");
          if (interleave is not (JpegLsInterleaveMode.None or JpegLsInterleaveMode.Line or JpegLsInterleaveMode.Sample))
            throw new InvalidDataException($"JPEG-LS interleave mode {(int)interleave} is not defined.");

          var end = _ScanEnd(bytes, pos);
          var coder = JpegLsScanCoder.Create(maxVal == 0 ? (1 << bits) - 1 : maxVal, near, t1, t2, t3, reset);
          if (interleave == JpegLsInterleaveMode.Sample && count > 1)
            _DecodeSampleScan(new(bytes, pos, end), coder, samples, scan, width, height, components);
          else
            _DecodeScan(new(bytes, pos, end), coder, samples, scan, width, height, components);
          foreach (var index in scan)
            decoded[index] = true;
          pos = end;
          break;
        }
      }
    }

    if (samples is null)
      throw new InvalidDataException("No SOF55 marker found in JPEG-LS data.");
    if (Array.IndexOf(decoded, false) >= 0)
      throw new InvalidDataException("No SOS marker found in JPEG-LS data for every component.");

    var wide = bits > 8;
    var pixels = new byte[samples.Length * (wide ? 2 : 1)];
    for (var i = 0; i < samples.Length; ++i)
      if (wide) {
        pixels[i * 2] = (byte)(samples[i] >> 8);
        pixels[i * 2 + 1] = (byte)samples[i];
      } else {
        pixels[i] = (byte)samples[i];
      }

    return new JpegLsFile {
      Width = width,
      Height = height,
      BitsPerSample = bits,
      ComponentCount = components,
      NearLossless = near,
      PixelData = pixels,
    };
  }

  /// <summary>A scan ends at the first 0xFF followed by a byte with its top bit set (T.87 A.1).</summary>
  private static int _ScanEnd(byte[] data, int start) {
    for (var i = start; i < data.Length - 1; ++i)
      if (data[i] == 0xFF && data[i + 1] >= 0x80)
        return i;
    return data.Length;
  }

  private static void _DecodeScan(JpegLsScanCoder.BitInput input, JpegLsScanCoder coder, int[] samples, int[] scan, int width, int height, int components) {
    var lines = new (int[] Previous, int[] Current)[scan.Length];
    for (var i = 0; i < scan.Length; ++i)
      lines[i] = (new int[width + 2], new int[width + 2]);
    var runIndex = new int[scan.Length];
    for (var y = 0; y < height; ++y)
      for (var i = 0; i < scan.Length; ++i) {
        var (previous, current) = lines[i];
        coder.DecodeLine(input, previous, current, width, ref runIndex[i]);
        var component = scan[i];
        for (var x = 0; x < width; ++x)
          samples[(y * width + x) * components + component] = current[x + 1];
        lines[i] = (current, previous);
      }
  }

  private static void _DecodeSampleScan(JpegLsScanCoder.BitInput input, JpegLsScanCoder coder, int[] samples, int[] scan, int width, int height, int components) {
    var previous = new int[scan.Length][];
    var current = new int[scan.Length][];
    for (var i = 0; i < scan.Length; ++i) {
      previous[i] = new int[width + 2];
      current[i] = new int[width + 2];
    }

    var runIndex = 0;
    for (var y = 0; y < height; ++y) {
      coder.DecodeSampleLine(input, previous, current, width, ref runIndex);
      for (var i = 0; i < scan.Length; ++i)
        for (var x = 0; x < width; ++x)
          samples[(y * width + x) * components + scan[i]] = current[i][x + 1];
      (previous, current) = (current, previous);
    }
  }
}
