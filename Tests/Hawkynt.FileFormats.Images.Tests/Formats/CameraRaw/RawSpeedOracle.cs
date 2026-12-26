using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using Hawkynt.FileFormats.Images.Tests;

namespace FileFormat.CameraRaw.Tests;

/// <summary>RawSpeed's <c>rstest</c> as an oracle; tests using it are skipped where it is not installed.</summary>
internal static class RawSpeedOracle {

  /// <summary>
  /// RawSpeed's reading of a raw file: <c>rstest -c -d</c> decodes the sensor through its own,
  /// independently written decompressors (LGPL, run and never linked) and dumps the uncropped
  /// mosaic as a 16-bit PGM. It is the oracle for GPR, which LibRaw refuses without GoPro's SDK
  /// compiled in, and the second opinion where LibRaw applies a quirk of its own.
  /// </summary>
  /// <summary>The metadata and warnings rstest wrote for the last file it read.</summary>
  internal static string LastReport { get; private set; } = string.Empty;

  internal static (int Width, int Height, ushort[] Samples)? Unprocessed(string path) {
    var directory = Path.Combine(Path.GetTempPath(), "rawspeed-oracle-" + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(directory);
    try {
      var input = Path.Combine(directory, "input" + Path.GetExtension(path));
      File.Copy(path, input);
      using (var process = ExternalTool.StartOrIgnore("rstest", $"-c -d \"{input}\"")) {
        process.StandardOutput.ReadToEnd();
        process.StandardError.ReadToEnd();
        process.WaitForExit();
      }

      var dump = input + ".ppm";
      if (File.Exists(input + ".hash"))
        LastReport = File.ReadAllText(input + ".hash");
      if (!File.Exists(dump))
        return null;

      var pgm = File.ReadAllBytes(dump);
      var fields = new List<string>();
      var at = 0;
      while (fields.Count < 4) {
        while (char.IsWhiteSpace((char)pgm[at]))
          ++at;
        var start = at;
        while (!char.IsWhiteSpace((char)pgm[at]))
          ++at;
        fields.Add(System.Text.Encoding.ASCII.GetString(pgm, start, at - start));
      }

      ++at;
      if (fields[0] != "P5")
        return null;
      var width = int.Parse(fields[1]);
      var height = int.Parse(fields[2]);
      var samples = new ushort[width * height];
      for (var i = 0; i < samples.Length; ++i)
        samples[i] = BinaryPrimitives.ReadUInt16BigEndian(pgm.AsSpan(at + 2 * i));
      return (width, height, samples);
    } finally {
      try { Directory.Delete(directory, recursive: true); } catch { /* best effort */ }
    }
  }
}
