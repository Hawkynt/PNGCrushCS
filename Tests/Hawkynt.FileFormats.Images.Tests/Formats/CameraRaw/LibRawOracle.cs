using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Hawkynt.FileFormats.Images.Tests;

namespace FileFormat.CameraRaw.Tests;

/// <summary>
/// LibRaw's own reading of a raw file's sensor data, through its <c>unprocessed_raw</c> sample.
/// </summary>
/// <remarks>
/// <c>unprocessed_raw -T</c> writes LibRaw's <c>raw_image</c> — every stored sample of the sensor,
/// masked border included, no black level taken off and nothing scaled — as a 16-bit TIFF. That is
/// exactly the level <see cref="CameraRawSensor"/> works at, so the two can be compared sample for
/// sample; checked against a harness reading <c>raw_image</c> through the library directly, the
/// tool's output is byte-identical. LibRaw is LGPL/CDDL; it is run, never linked.
/// <para/>
/// The tool ships in LibRaw's sample programs (Arch <c>libraw</c>, Debian/Ubuntu <c>libraw-bin</c>).
/// Where it is absent the calling test is skipped; where it cannot decode a file (an older LibRaw
/// than the encoding) <see cref="Unprocessed"/> answers null and the caller reports inconclusive.
/// </remarks>
internal static class LibRawOracle {

  /// <summary>Where <c>CAMERA_RAW_CORPUS</c> points: a folder of real camera files to compare against LibRaw.</summary>
  internal const string CorpusVariable = "CAMERA_RAW_CORPUS";

  /// <summary>LibRaw's raw_image for a file, or null where LibRaw would not decode it.</summary>
  /// <param name="file">The raw file's bytes.</param>
  /// <param name="extension">The name it goes by (LibRaw looks at the bytes, but keeps the name honest in its messages).</param>
  internal static (int Width, int Height, ushort[] Samples)? Unprocessed(byte[] file, string extension) {
    var directory = Path.Combine(Path.GetTempPath(), "libraw-oracle-" + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(directory);
    try {
      var input = Path.Combine(directory, "input" + extension);
      File.WriteAllBytes(input, file);
      return UnprocessedFile(input);
    } finally {
      try { Directory.Delete(directory, recursive: true); } catch { /* best effort */ }
    }
  }

  /// <summary>LibRaw's raw_image for a file on disk, or null where LibRaw would not decode it.</summary>
  internal static (int Width, int Height, ushort[] Samples)? UnprocessedFile(string path) {
    var output = path + ".tiff";
    using var process = ExternalTool.StartOrIgnore("unprocessed_raw", $"-q -T \"{path}\"");
    process.StandardOutput.ReadToEnd();
    process.StandardError.ReadToEnd();
    process.WaitForExit();
    try {
      if (process.ExitCode != 0 || !File.Exists(output))
        return null;

      return _ReadGray16Tiff(File.ReadAllBytes(output));
    } finally {
      try { File.Delete(output); } catch { /* best effort */ }
    }
  }

  /// <summary>The files in the corpus folder with one of these extensions, or none where no corpus is configured.</summary>
  internal static IEnumerable<string> CorpusFiles(params string[] extensions) {
    var root = Environment.GetEnvironmentVariable(CorpusVariable);
    if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root))
      return [];

    return Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)
      .Where(path => extensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase))
      .OrderBy(static path => path, StringComparer.Ordinal);
  }

  /// <summary>
  /// The first sensor position where ours and LibRaw's differ, or null where every sample agrees.
  /// </summary>
  internal static string? FirstDifference(CameraRawSensor ours, (int Width, int Height, ushort[] Samples) theirs) {
    if (ours.Width != theirs.Width || ours.Height != theirs.Height)
      return $"geometry {ours.Width}x{ours.Height} where LibRaw has {theirs.Width}x{theirs.Height}";

    var mismatches = 0;
    string? first = null;
    for (var i = 0; i < theirs.Samples.Length; ++i) {
      if (ours.Samples[i] == theirs.Samples[i])
        continue;

      first ??= $"({i % theirs.Width}, {i / theirs.Width}): ours {ours.Samples[i]}, LibRaw {theirs.Samples[i]}";
      ++mismatches;
    }

    return first == null ? null : $"{mismatches} samples differ, first at {first}";
  }

  /// <summary>Reads the single-channel 16-bit TIFF <c>unprocessed_raw</c> writes.</summary>
  private static (int Width, int Height, ushort[] Samples) _ReadGray16Tiff(byte[] tiff) {
    var little = tiff[0] == (byte)'I';
    ushort U16(int at) => little ? BinaryPrimitives.ReadUInt16LittleEndian(tiff.AsSpan(at)) : BinaryPrimitives.ReadUInt16BigEndian(tiff.AsSpan(at));
    uint U32(int at) => little ? BinaryPrimitives.ReadUInt32LittleEndian(tiff.AsSpan(at)) : BinaryPrimitives.ReadUInt32BigEndian(tiff.AsSpan(at));

    var ifd = (int)U32(4);
    var count = U16(ifd);
    int width = 0, height = 0;
    var stripOffsets = new List<uint>();
    for (var i = 0; i < count; ++i) {
      var entry = ifd + 2 + i * 12;
      var tag = U16(entry);
      var type = U16(entry + 2);
      var n = (int)U32(entry + 4);
      uint Value(int k) {
        var size = type == 3 ? 2 : 4;
        var at = n * size <= 4 ? entry + 8 : (int)U32(entry + 8);
        return type == 3 ? U16(at + k * size) : U32(at + k * size);
      }

      switch (tag) {
        case 256: width = (int)Value(0); break;
        case 257: height = (int)Value(0); break;
        case 273:
          for (var k = 0; k < n; ++k)
            stripOffsets.Add(Value(k));
          break;
      }
    }

    var samples = new ushort[width * height];
    // The strips are contiguous in what unprocessed_raw writes; the first offset is where the samples begin.
    var start = (int)stripOffsets[0];
    for (var i = 0; i < samples.Length; ++i)
      samples[i] = little ? BinaryPrimitives.ReadUInt16LittleEndian(tiff.AsSpan(start + i * 2)) : BinaryPrimitives.ReadUInt16BigEndian(tiff.AsSpan(start + i * 2));

    return (width, height, samples);
  }
}
