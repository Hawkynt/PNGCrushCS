using System;
using System.Diagnostics;
using System.IO;

namespace Hawkynt.FileFormats.Video.Tests;

/// <summary>
/// NihAV's <c>na_game_tool</c> as an independent decoder: it converts a game movie to a raw AVI,
/// which FFmpeg then unpacks to RGB24 samples for a byte-for-byte comparison.
/// </summary>
/// <remarks>
/// The tool is located through <c>NA_GAME_TOOL</c> (or the older <c>NIHAV_GAME_TOOL</c> and
/// <c>CRH_NIHAV_TOOL</c> names other fixtures use). Without it, or without FFmpeg, the calling
/// test is inconclusive rather than passed.
/// </remarks>
internal static class NaGameToolOracle {

  public static string? ExecutablePath { get; } = _Locate();

  public static void RequireAvailable() {
    if (ExecutablePath == null)
      Assert.Inconclusive("Set NA_GAME_TOOL to the NihAV na_game_tool executable.");
    FFmpegOracle.RequireAvailable();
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
    if (codecName == FileFormat.Codecs.J2vVideoEncoder.CodecName)
      Formats.J2v.J2vVideoEncoderTests.VerifyWithNaGameTool();
    else if (codecName == FileFormat.Codecs.MuxVideoEncoder.CodecName)
      Formats.Mux.MuxVideoEncoderTests.VerifyWithNaGameTool();
    else if (codecName == FileFormat.Codecs.CrhVideoEncoder.CodecName) {
      Formats.Crh.CrhVideoEncoderTests.VerifyWithNaGameTool(200);
      Formats.Crh.CrhVideoEncoderTests.VerifyWithNaGameTool(240);
    } else if (codecName == FileFormat.Codecs.M95VideoEncoder.CodecName)
      Formats.M95.M95VideoEncoderTests.VerifyWithNaGameTool();
    else
      Assert.Fail($"no na_game_tool check is implemented for {codecName}");
  }

  /// <summary>Runs the check a container whose muxer claims this oracle is held to: a movie its
  /// writer built from encoded pictures must decode in the tool.</summary>
  public static void VerifyContainer(string container) {
    switch (container) {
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

  private static string? _Locate() {
    foreach (var name in new[] { "NA_GAME_TOOL", "NIHAV_GAME_TOOL", "CRH_NIHAV_TOOL" }) {
      var path = Environment.GetEnvironmentVariable(name);
      if (!string.IsNullOrWhiteSpace(path) && File.Exists(path))
        return path;
    }
    return null;
  }
}
