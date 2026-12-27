using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using FileFormat.Core;

namespace Hawkynt.FileFormats.Video.Tests.Codecs.Hnm;

/// <summary>
/// Synthetic indexed clips for the DOS-era palettised encoders, and runners for NihAV's tools.
/// </summary>
/// <remarks>
/// The clip holds what these coders have operations for: flat bands (fills and runs), a dithered
/// field (literals and LZ), a gradient, a square walking across a static background off any block
/// grid (copies from the previous picture), a picture repeated exactly (skips and unchanged records),
/// a palette change in the middle (palette updates) and, last, a change that touches no index zero
/// (transparent records). Palettes use six-bit VGA levels widened as the format under test widens them.
/// </remarks>
internal static class RetroClip {

  internal const int Frames = 8;

  /// <summary>The six-bit palette of frame <paramref name="frame"/>: entries 200..207 change at frame four.</summary>
  internal static byte[] VgaPalette(int frame) {
    var vga = new byte[768];
    for (var i = 0; i < 256; ++i) {
      vga[i * 3] = (byte)(i & 63);
      vga[i * 3 + 1] = (byte)(((i >> 6) << 4) | (i & 15)); // with the first, every entry distinct
      vga[i * 3 + 2] = (byte)((255 - i) & 63);
    }
    if (frame >= 4)
      for (var i = 200; i < 208; ++i)
        vga[i * 3] = (byte)(63 - (vga[i * 3] & 31));
    return vga;
  }

  internal static byte[] Expand(byte[] vga, bool replicate)
    => vga.Select(v => replicate ? (byte)((v << 2) | (v >> 4)) : (byte)(v << 2)).ToArray();

  internal static byte[] Indices(int width, int height, int frame) {
    var pixels = new byte[width * height];
    var random = new Random(1905);
    for (var y = 0; y < height; ++y)
    for (var x = 0; x < width; ++x) {
      byte value;
      if (y < height / 4)
        value = (byte)(1 + y / 4 % 6);
      else if (y < height / 2)
        value = (byte)(x < width / 2 ? random.Next(16, 48) : 64 + x * 64 / width);
      else
        value = (byte)(200 + (x / 5 + y / 3) % 8);
      pixels[y * width + x] = value;
    }

    // A walking square, three pixels a picture, on rows that do not start on a block boundary.
    var step = frame == 3 ? 2 : Math.Min(frame, 6);
    var left = 5 + 3 * step;
    var top = height / 2 + 3;
    for (var y = top; y < Math.Min(height, top + 13); ++y)
    for (var x = left; x < Math.Min(width, left + 11); ++x)
      pixels[y * width + x] = (byte)(100 + (x - left + y - top) % 3);

    // The last picture only changes pixels to nonzero indices.
    if (frame == Frames - 1)
      for (var x = 0; x < Math.Min(width, 40); ++x)
        pixels[x] = 250;
    return pixels;
  }

  internal static RawImage Picture(int width, int height, int frame, bool replicate = false) => new() {
    Width = width,
    Height = height,
    Format = PixelFormat.Indexed8,
    PixelData = Indices(width, height, frame),
    Palette = Expand(VgaPalette(frame), replicate),
    PaletteCount = 256,
  };

  /// <summary>An indexed picture's RGB24, reduced to the six bits every reader agrees on.</summary>
  internal static byte[] SixBitRgb(RawImage frame) {
    var result = new byte[frame.Width * frame.Height * 3];
    for (var i = 0; i < frame.Width * frame.Height; ++i)
      for (var c = 0; c < 3; ++c)
        result[i * 3 + c] = (byte)(frame.Palette![frame.PixelData[i] * 3 + c] >> 2);
    return result;
  }

  /// <summary>
  /// Decodes a file with NihAV's na_game_tool into RGB24 pictures. na_game_tool widens VGA levels by
  /// bit replication; for a reader that widens them by shifting (HNM4, as FFmpeg does), the pictures
  /// are reduced to six bits a component unless <paramref name="fullDepth"/> is set.
  /// </summary>
  internal static List<byte[]> DecodeWithGameTool(string file, string format, bool fullDepth = false) {
    var tool = NaGameToolOracle.ExecutablePath;
    if (tool == null)
      Assert.Inconclusive("Set NA_GAME_TOOL to the na_game_tool 0.6.0 executable.");
    var keep = Environment.GetEnvironmentVariable("RETRO_KEEP_DIR");
    if (!string.IsNullOrWhiteSpace(keep))
      File.Copy(file, Path.Combine(keep, format + "-" + Path.GetFileName(file)), true);
    var directory = Directory.CreateTempSubdirectory("nagt");
    try {
      _Run(null, tool!, "-ifmt", format, file, "-ofmt", "imgseq", Path.Combine(directory.FullName, "frame%d.ppm"));
      return _ReadPpms(directory, "frame", fullDepth);
    } finally {
      directory.Delete(recursive: true);
    }
  }

  /// <summary>Decodes a file with NihAV's nihav-tool into six-bit RGB pictures.</summary>
  internal static List<byte[]> DecodeWithNihav(string file) {
    var tool = Environment.GetEnvironmentVariable("NIHAV_TOOL");
    if (string.IsNullOrWhiteSpace(tool) || !File.Exists(tool))
      Assert.Inconclusive("Set NIHAV_TOOL to a nihav-tool built with the Acorn decoders.");
    var directory = Directory.CreateTempSubdirectory("nihav");
    try {
      _Run(directory.FullName, tool!, "-an", "-vpfx", "clip", file);
      return _ReadPpms(directory, "clip", false);
    } finally {
      directory.Delete(recursive: true);
    }
  }

  private static void _Run(string? workingDirectory, string tool, params string[] arguments) {
    var start = new ProcessStartInfo(tool) {
      UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true,
    };
    if (workingDirectory != null)
      start.WorkingDirectory = workingDirectory;
    foreach (var argument in arguments)
      start.ArgumentList.Add(argument);
    using var process = Process.Start(start) ?? throw new InvalidOperationException($"{tool} did not start.");
    var output = process.StandardOutput.ReadToEndAsync();
    var errors = process.StandardError.ReadToEndAsync();
    if (!process.WaitForExit(120_000)) {
      process.Kill(entireProcessTree: true);
      Assert.Fail($"{tool} did not finish in two minutes.");
    }
    Assert.That(process.ExitCode, Is.Zero, output.Result + errors.Result);
  }

  private static List<byte[]> _ReadPpms(DirectoryInfo directory, string prefix, bool fullDepth) {
    var files = directory.GetFiles(prefix + "*.ppm")
      .OrderBy(f => long.Parse("0" + new string(f.Name[prefix.Length..].Where(char.IsDigit).ToArray())))
      .ToList();
    var result = new List<byte[]>();
    foreach (var file in files) {
      var bytes = File.ReadAllBytes(file.FullName);
      // P6 header: magic, width, height, maximum, each followed by one whitespace byte.
      var at = 0;
      for (var field = 0; field < 4; ++field) {
        while (char.IsWhiteSpace((char)bytes[at]))
          ++at;
        while (!char.IsWhiteSpace((char)bytes[at]))
          ++at;
      }
      ++at;
      result.Add(fullDepth ? bytes[at..] : bytes[at..].Select(b => (byte)(b >> 2)).ToArray());
    }
    return result;
  }
}
