using System;
using System.IO;

namespace FileFormat.JpegLs;

/// <summary>Writes JPEG-LS (ITU-T T.87) files with default thresholds in one scan, line-interleaved where there are
/// several components: CharLS reads every interleave mode, FFmpeg only this one and the non-interleaved.</summary>
public static class JpegLsWriter {

  public static byte[] ToBytes(JpegLsFile file) {
    ArgumentNullException.ThrowIfNull(file);
    if (file.BitsPerSample is < 2 or > 16 || file.ComponentCount is < 1 or > 4 || file.Width is < 1 or > 65535 || file.Height is < 1 or > 65535)
      throw new ArgumentException($"JPEG-LS cannot store {file.Width}×{file.Height}, {file.ComponentCount} components of {file.BitsPerSample} bits.", nameof(file));
    var maxVal = (1 << file.BitsPerSample) - 1;
    var wide = file.BitsPerSample > 8;
    var expected = (long)file.Width * file.Height * file.ComponentCount * (wide ? 2 : 1);
    if (file.PixelData is null || file.PixelData.Length < expected)
      throw new ArgumentException($"JPEG-LS pixel data holds {file.PixelData?.Length ?? 0} bytes; {expected} are needed.", nameof(file));

    using var stream = new MemoryStream();
    _Marker(stream, JpegLsReader.MarkerSoi);
    _Marker(stream, JpegLsReader.MarkerSof55);
    _Word(stream, 8 + file.ComponentCount * 3);
    stream.WriteByte((byte)file.BitsPerSample);
    _Word(stream, file.Height);
    _Word(stream, file.Width);
    stream.WriteByte((byte)file.ComponentCount);
    for (var i = 0; i < file.ComponentCount; ++i) {
      stream.WriteByte((byte)(i + 1));
      stream.WriteByte(0x11);
      stream.WriteByte(0);
    }

    if (file.ComponentCount == 1)
      _GreyScan(stream, file, maxVal, wide);
    else
      _LineInterleavedScan(stream, file, maxVal, wide);

    _Marker(stream, JpegLsReader.MarkerEoi);
    return stream.ToArray();
  }

  private static int _Sample(JpegLsFile file, int x, int y, int component, int maxVal, bool wide) {
    var at = (y * file.Width + x) * file.ComponentCount + component;
    var value = wide ? (file.PixelData[at * 2] << 8) | file.PixelData[at * 2 + 1] : file.PixelData[at];
    if (value > maxVal)
      throw new ArgumentException($"JPEG-LS sample {value} exceeds {maxVal}.", nameof(file));
    return value;
  }

  private static void _Sos(Stream stream, int components, int near, JpegLsInterleaveMode interleave) {
    _Marker(stream, JpegLsReader.MarkerSos);
    _Word(stream, 6 + 2 * components);
    stream.WriteByte((byte)components);
    for (var i = 0; i < components; ++i) {
      stream.WriteByte((byte)(i + 1));
      stream.WriteByte(0);
    }

    stream.WriteByte((byte)near);
    stream.WriteByte((byte)interleave);
    stream.WriteByte(0);
  }

  private static void _GreyScan(Stream stream, JpegLsFile file, int maxVal, bool wide) {
    _Sos(stream, 1, file.NearLossless, JpegLsInterleaveMode.None);
    var coder = JpegLsScanCoder.Create(maxVal, file.NearLossless);
    var output = new JpegLsScanCoder.BitOutput();
    int[] previous = new int[file.Width + 2], current = new int[file.Width + 2];
    var runIndex = 0;
    for (var y = 0; y < file.Height; ++y) {
      for (var x = 0; x < file.Width; ++x)
        current[x + 1] = _Sample(file, x, y, 0, maxVal, wide);
      coder.EncodeLine(output, previous, current, file.Width, ref runIndex);
      (previous, current) = (current, previous);
    }

    stream.Write(output.Finish());
  }

  private static void _LineInterleavedScan(Stream stream, JpegLsFile file, int maxVal, bool wide) {
    var count = file.ComponentCount;
    _Sos(stream, count, file.NearLossless, JpegLsInterleaveMode.Line);
    var coder = JpegLsScanCoder.Create(maxVal, file.NearLossless);
    var output = new JpegLsScanCoder.BitOutput();
    var previous = new int[count][];
    var current = new int[count][];
    for (var c = 0; c < count; ++c) {
      previous[c] = new int[file.Width + 2];
      current[c] = new int[file.Width + 2];
    }

    var runIndex = new int[count];
    for (var y = 0; y < file.Height; ++y)
      for (var c = 0; c < count; ++c) {
        for (var x = 0; x < file.Width; ++x)
          current[c][x + 1] = _Sample(file, x, y, c, maxVal, wide);
        coder.EncodeLine(output, previous[c], current[c], file.Width, ref runIndex[c]);
        (previous[c], current[c]) = (current[c], previous[c]);
      }

    stream.Write(output.Finish());
  }

  private static void _Marker(Stream stream, int marker) {
    stream.WriteByte(0xFF);
    stream.WriteByte((byte)marker);
  }

  private static void _Word(Stream stream, int value) {
    stream.WriteByte((byte)(value >> 8));
    stream.WriteByte((byte)value);
  }
}
