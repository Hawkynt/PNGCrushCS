using System;
using System.IO;
using System.Text;
using Hawkynt.FileFormats.Images.Tests;

namespace FileFormat.Jpeg.Tests;

/// <summary>libjpeg-turbo's cjpeg, djpeg and jpegtran as oracles; a test that needs one is skipped where it is missing.</summary>
internal static class LibjpegTools {

  /// <summary>Runs <paramref name="test"/> in a scratch directory that is removed afterwards.</summary>
  public static void InScratch(string label, Action<DirectoryInfo> test) {
    var directory = Directory.CreateTempSubdirectory(label);
    try {
      test(directory);
    } finally {
      try { directory.Delete(recursive: true); } catch (IOException) { /* the temp tree is the OS's problem now */ }
    }
  }

  /// <summary>Runs a tool and fails the test if it fails; skips the test if the tool is not installed.</summary>
  public static void Run(string tool, string arguments) {
    using var process = ExternalTool.StartOrIgnore(tool, arguments);
    var complaint = process.StandardError.ReadToEnd();
    process.WaitForExit();
    Assert.That(process.ExitCode, Is.Zero, $"{tool} {arguments}: {complaint}");
  }

  /// <summary>Writes a PGM or PPM of <paramref name="channels"/> channels; 16-bit samples when <paramref name="maximum"/> is above 255.</summary>
  public static string WritePnm(DirectoryInfo directory, string name, ushort[] samples, int width, int height, int channels, int maximum) {
    var path = Path.Combine(directory.FullName, name + (channels == 1 ? ".pgm" : ".ppm"));
    using var stream = File.Create(path);
    stream.Write(Encoding.ASCII.GetBytes($"{(channels == 1 ? "P5" : "P6")}\n{width} {height}\n{maximum}\n"));
    foreach (var sample in samples)
      if (maximum > 255) {
        stream.WriteByte((byte)(sample >> 8));
        stream.WriteByte((byte)sample);
      } else
        stream.WriteByte((byte)sample);

    return path;
  }

  /// <summary>djpeg's decode of a file: its samples, channel count and maximum value as the PNM states them.</summary>
  public static (ushort[] Samples, int Channels, int Maximum) Djpeg(DirectoryInfo directory, string name, byte[] jpeg) {
    var input = Path.Combine(directory.FullName, name + ".jpg");
    File.WriteAllBytes(input, jpeg);
    return DjpegFile(directory, name, input);
  }

  /// <summary>djpeg's decode of a file on disk.</summary>
  public static (ushort[] Samples, int Channels, int Maximum) DjpegFile(DirectoryInfo directory, string name, string input) {
    var output = Path.Combine(directory.FullName, name + ".out.pnm");
    Run("djpeg", $"-pnm -outfile \"{output}\" \"{input}\"");
    return ReadPnm(File.ReadAllBytes(output));
  }

  /// <summary>Reads a binary PGM or PPM.</summary>
  public static (ushort[] Samples, int Channels, int Maximum) ReadPnm(byte[] pnm) {
    var position = 0;
    string Token() {
      while (char.IsWhiteSpace((char)pnm[position])) ++position;
      var start = position;
      while (!char.IsWhiteSpace((char)pnm[position])) ++position;
      return Encoding.ASCII.GetString(pnm, start, position - start);
    }

    var channels = Token() == "P6" ? 3 : 1;
    var width = int.Parse(Token());
    var height = int.Parse(Token());
    var maximum = int.Parse(Token());
    ++position;
    var samples = new ushort[width * height * channels];
    for (var i = 0; i < samples.Length; ++i)
      samples[i] = maximum > 255 ? (ushort)(pnm[position + i * 2] << 8 | pnm[position + i * 2 + 1]) : pnm[position + i];

    return (samples, channels, maximum);
  }
}
