using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;

namespace Hawkynt.FileFormats.Video.Tests;

/// <summary>
/// NihAV's <c>na_game_tool</c> as an independent decoder: it converts a game movie to a raw AVI,
/// which FFmpeg then unpacks to RGB24 samples, or to a sequence of binary PPM pictures, for a
/// byte-for-byte comparison.
/// </summary>
/// <remarks>
/// The tool is located through <c>NA_GAME_TOOL</c> (or the older <c>NIHAV_GAME_TOOL</c> and
/// <c>CRH_NIHAV_TOOL</c> names other fixtures use). Without it, or without FFmpeg, the calling
/// test is inconclusive rather than passed.
/// </remarks>
internal static class NaGameToolOracle {

  public static string? ExecutablePath { get; } = _Locate();

  public static void RequireAvailable() {
    RequireTool();
    FFmpegOracle.RequireAvailable();
  }

  /// <summary>Requires the tool alone: image sequences and WAV output need no FFmpeg.</summary>
  public static void RequireTool() {
    if (ExecutablePath == null)
      Assert.Inconclusive("Set NA_GAME_TOOL to the NihAV na_game_tool executable.");
  }

  /// <summary>Decodes a complete movie with the named input plugin and returns its pictures as RGB24.</summary>
  public static byte[] DecodePictures(byte[] movie, string extension, string inputFormat, int width, int height, int frames) {
    RequireAvailable();
    var directory = Directory.CreateTempSubdirectory("na-game-tool-");
    try {
      var input = Path.Combine(directory.FullName, "input" + extension);
      var output = Path.Combine(directory.FullName, "oracle.avi");
      File.WriteAllBytes(input, movie);
      Run("-ifmt", inputFormat, input, "-ofmt", "avi", output);
      var (decoded, detail, pictures) = FFmpegOracle.TryDecodePictures(output, width, height, frames);
      Assert.That(decoded, Is.True, detail);
      return pictures;
    } finally {
      directory.Delete(recursive: true);
    }
  }

  /// <summary>Decodes the movie at <paramref name="input"/> with the named input plugin into one
  /// binary PPM per picture, which is RGB24 with no conversion in between.</summary>
  public static List<(int Width, int Height, byte[] Rgb)> DecodeImageSequence(string input, string inputFormat) {
    RequireTool();
    var directory = Directory.CreateTempSubdirectory("na-game-tool-");
    try {
      Run("-ifmt", inputFormat, input, "-ofmt", "imgseq", Path.Combine(directory.FullName, "f%05d.ppm"));
      return directory.EnumerateFiles("*.ppm").OrderBy(static f => f.Name, StringComparer.Ordinal)
        .Select(static f => _ReadPpm(File.ReadAllBytes(f.FullName))).ToList();
    } finally {
      directory.Delete(recursive: true);
    }
  }

  /// <summary>Writes <paramref name="movie"/> under <paramref name="fileName"/> (some plugins look at
  /// the name) and decodes it into one RGB24 picture per frame.</summary>
  public static List<(int Width, int Height, byte[] Rgb)> DecodeImageSequence(byte[] movie, string fileName, string inputFormat) {
    RequireTool();
    var directory = Directory.CreateTempSubdirectory("na-game-tool-");
    try {
      var input = Path.Combine(directory.FullName, fileName);
      File.WriteAllBytes(input, movie);
      return DecodeImageSequence(input, inputFormat);
    } finally {
      directory.Delete(recursive: true);
    }
  }

  /// <summary>Decodes the audio of <paramref name="movie"/> to WAV and returns the bytes of its data chunk.</summary>
  public static byte[] DecodeAudio(byte[] movie, string fileName, string inputFormat) {
    RequireTool();
    var directory = Directory.CreateTempSubdirectory("na-game-tool-");
    try {
      var input = Path.Combine(directory.FullName, fileName);
      var output = Path.Combine(directory.FullName, "audio.wav");
      File.WriteAllBytes(input, movie);
      Run("-ifmt", inputFormat, input, "-ofmt", "wav", output);
      var wav = File.ReadAllBytes(output);
      for (var at = 12; at + 8 <= wav.Length;) {
        var size = (int)System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(wav.AsSpan(at + 4));
        if (wav.AsSpan(at, 4).SequenceEqual("data"u8))
          return wav.AsSpan(at + 8, Math.Min(size, wav.Length - at - 8)).ToArray();
        at += 8 + size + (size & 1);
      }
      Assert.Fail("na_game_tool wrote a WAV file without a data chunk.");
      return [];
    } finally {
      directory.Delete(recursive: true);
    }
  }

  /// <summary>
  /// Widens a picture of a 15-bit plugin to full range. na_game_tool's PPM writer shifts a 15-bit
  /// component left by three (31 becomes 248) where its AVI and BMP writers replicate the top bits.
  /// </summary>
  public static byte[] WidenFifteenBitPpm(byte[] rgb) => rgb.Select(static v => (byte)(v | v >> 5)).ToArray();

  /// <summary>Asserts that the tool, too, fails to decode a movie this package refuses.</summary>
  public static void AssertRefuses(byte[] movie, string extension, string inputFormat) {
    RequireAvailable();
    var directory = Directory.CreateTempSubdirectory("na-game-tool-");
    try {
      var input = Path.Combine(directory.FullName, "input" + extension);
      File.WriteAllBytes(input, movie);
      var (_, text) = _Execute("-ifmt", inputFormat, input, "-ofmt", "avi", Path.Combine(directory.FullName, "oracle.avi"));
      Assert.That(text, Does.Contain("error").IgnoreCase, "na_game_tool decodes a movie this package refuses.");
    } finally {
      directory.Delete(recursive: true);
    }
  }

  /// <summary>Runs the check an encoder that claims this oracle is held to.</summary>
  public static void VerifyEncoder(string codecName) {
    if (codecName == FileFormat.Codecs.BeamVbVideoEncoder.CodecName)
      Formats.Siff.SiffContainerTests.BeamEncoderPicturesMatchNihav(false, true, 16);
    else if (codecName == FileFormat.Codecs.J2vVideoEncoder.CodecName)
      Formats.J2v.J2vVideoEncoderTests.VerifyWithNaGameTool();
    else if (codecName == FileFormat.Codecs.MuxVideoEncoder.CodecName)
      Formats.Mux.MuxVideoEncoderTests.VerifyWithNaGameTool();
    else if (codecName == FileFormat.Codecs.CrhVideoEncoder.CodecName) {
      Formats.Crh.CrhVideoEncoderTests.VerifyWithNaGameTool(200);
      Formats.Crh.CrhVideoEncoderTests.VerifyWithNaGameTool(240);
    } else if (codecName == FileFormat.Codecs.M95VideoEncoder.CodecName)
      Formats.M95.M95VideoEncoderTests.VerifyWithNaGameTool();
    else if (codecName == FileFormat.Codecs.Defcon5VideoEncoder.CodecName)
      Codecs.Defcon5VideoEncoderTests.VerifyWithNaGameTool();
    else if (codecName == FileFormat.Codecs.FstVideoEncoder.CodecName)
      Codecs.FstVideoEncoderTests.VerifyWithNaGameTool();
    else if (codecName == FileFormat.Codecs.LegendQVideoEncoder.CodecName)
      Codecs.LegendQVideoEncoderTests.VerifyWithNaGameTool();
    else if (codecName == FileFormat.Codecs.HnmVideoEncoder.CodecName)
      Codecs.Hnm.HnmVideoEncoderTests.VerifyWithNaGameTool();
    else if (codecName == FileFormat.Codecs.Hnm5VideoEncoder.CodecName)
      Codecs.Hnm.Hnm5VideoEncoderTests.VerifyWithNaGameTool();
    else
      Assert.Fail($"no na_game_tool check is implemented for {codecName}");
  }

  /// <summary>Runs the check a container whose muxer claims this oracle is held to: a movie its
  /// writer built from encoded pictures must decode in the tool.</summary>
  public static void VerifyContainer(string container) {
    switch (container) {
      case "OriginFlic":
        FileFormat.OriginFlic.Tests.OriginFlicContainerTests.VerifyWithNaGameTool("INTR");
        FileFormat.OriginFlic.Tests.OriginFlicContainerTests.VerifyWithNaGameTool("ENDG");
        break;
      case "Stargunner":
        FileFormat.Stargunner.Tests.StargunnerContainerTests.VerifyWithNaGameTool();
        break;
      case "Siff":
        Formats.Siff.SiffContainerTests.BeamEncoderPicturesMatchNihav(true, true, 8);
        break;
      case "J2v":
        Formats.J2v.J2vVideoEncoderTests.VerifyWithNaGameTool();
        break;
      case "Mux":
        Formats.Mux.MuxVideoEncoderTests.VerifyWithNaGameTool();
        break;
      case "Crh":
        Formats.Crh.CrhVideoEncoderTests.VerifyWithNaGameTool(200);
        break;
      case "M95":
        Formats.M95.M95VideoEncoderTests.VerifyWithNaGameTool();
        break;
      case "Defcon5":
        Codecs.Defcon5VideoEncoderTests.VerifyWithNaGameTool();
        break;
      case "Fst":
        Codecs.FstVideoEncoderTests.VerifyWithNaGameTool();
        break;
      case "LegendQ":
        Codecs.LegendQVideoEncoderTests.VerifyWithNaGameTool();
        break;
      default:
        Assert.Fail($"no na_game_tool check is implemented for the {container} container");
        break;
    }
  }

  public static void Run(params string[] arguments) {
    var (exitCode, text) = _Execute(arguments);
    Assert.That(exitCode, Is.Zero, text);
    // The tool reports a decoding failure on standard output and still exits cleanly.
    Assert.That(text, Does.Not.Contain("error").IgnoreCase, text);
  }

  private static (int ExitCode, string Text) _Execute(params string[] arguments) {
    var start = new ProcessStartInfo(ExecutablePath!) {
      UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true,
    };
    foreach (var argument in arguments)
      start.ArgumentList.Add(argument);
    using var process = Process.Start(start) ?? throw new InvalidOperationException("na_game_tool did not start.");
    var stdout = process.StandardOutput.ReadToEndAsync();
    var stderr = process.StandardError.ReadToEndAsync();
    if (!process.WaitForExit(300_000)) {
      process.Kill(entireProcessTree: true);
      Assert.Fail("na_game_tool timed out.");
    }
    return (process.ExitCode, stdout.GetAwaiter().GetResult() + stderr.GetAwaiter().GetResult());
  }

  private static (int Width, int Height, byte[] Rgb) _ReadPpm(byte[] file) {
    var position = 0;
    var fields = new string[4];
    for (var i = 0; i < 4; ++i) {
      while (char.IsWhiteSpace((char)file[position]))
        ++position;
      var begin = position;
      while (!char.IsWhiteSpace((char)file[position]))
        ++position;
      fields[i] = Encoding.ASCII.GetString(file, begin, position - begin);
    }

    Assert.That(fields[0], Is.EqualTo("P6"));
    Assert.That(fields[3], Is.EqualTo("255"));
    int width = int.Parse(fields[1]), height = int.Parse(fields[2]);
    return (width, height, file.AsSpan(position + 1, width * height * 3).ToArray());
  }

  private static string? _Locate() {
    foreach (var name in new[] { "NA_GAME_TOOL", "NIHAV_GAME_TOOL", "CRH_NIHAV_TOOL" }) {
      var path = Environment.GetEnvironmentVariable(name);
      if (!string.IsNullOrWhiteSpace(path) && File.Exists(path))
        return path;
    }
    return null;
  }
}
