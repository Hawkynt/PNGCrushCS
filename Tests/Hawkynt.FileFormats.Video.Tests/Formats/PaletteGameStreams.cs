using System;
using System.Diagnostics;
using System.IO;
using FileFormat.Core;

namespace Hawkynt.FileFormats.Video.Tests.Formats;

/// <summary>Shared helpers for the palette game-movie encoder tests.</summary>
internal static class PaletteGameStreams {

  /// <summary>Copies a stream description with selected fields replaced, for writer refusal tests.</summary>
  internal static MediaStreamInfo With(MediaStreamInfo stream, CodecTag? codec = null, Rational? frameRate = null,
    ReadOnlyMemory<byte>? codecPrivateData = null, ReadOnlyMemory<byte>? containerPrivateData = null, int? width = null) => new() {
    Index = stream.Index, Kind = stream.Kind, Codec = codec ?? stream.Codec, Handler = stream.Handler, CodecId = stream.CodecId,
    TimeBase = stream.TimeBase, FrameRate = frameRate ?? stream.FrameRate, DeclaredFrameCount = stream.DeclaredFrameCount,
    Width = width ?? stream.Width, Height = stream.Height, BitsPerPixel = stream.BitsPerPixel,
    SampleRate = stream.SampleRate, Channels = stream.Channels, BitsPerSample = stream.BitsPerSample,
    CodecPrivateData = codecPrivateData ?? stream.CodecPrivateData,
    ContainerPrivateData = containerPrivateData ?? stream.ContainerPrivateData,
    Language = stream.Language, Name = stream.Name,
  };

  /// <summary>The NihAV game tool named by NIHAV_GAME_TOOL or NA_GAME_TOOL; inconclusive when neither is set.</summary>
  internal static string RequireNihav() {
    var executable = Environment.GetEnvironmentVariable("NIHAV_GAME_TOOL");
    if (string.IsNullOrWhiteSpace(executable))
      executable = Environment.GetEnvironmentVariable("NA_GAME_TOOL");
    if (string.IsNullOrWhiteSpace(executable) || !File.Exists(executable))
      Assert.Inconclusive("Set NIHAV_GAME_TOOL to the na_game_tool 0.6.0 executable.");
    return Path.GetFullPath(executable!);
  }

  /// <summary>Converts <paramref name="input"/> to an AVI with na_game_tool's decoder for <paramref name="format"/>.</summary>
  internal static void ConvertWithNihav(string executable, string format, string input, string output) {
    var start = new ProcessStartInfo(executable) {
      WorkingDirectory = Path.GetDirectoryName(input)!,
      RedirectStandardOutput = true,
      RedirectStandardError = true,
      UseShellExecute = false,
    };
    foreach (var argument in new[] { "-f", format, input, output })
      start.ArgumentList.Add(argument);
    using var process = Process.Start(start)!;
    var stdout = process.StandardOutput.ReadToEndAsync();
    var stderr = process.StandardError.ReadToEndAsync();
    if (!process.WaitForExit(120_000)) {
      process.Kill(entireProcessTree: true);
      Assert.Fail("na_game_tool timed out.");
    }
    Assert.That(process.ExitCode, Is.Zero, $"na_game_tool refused {input}: {stdout.Result}{stderr.Result}");
    Assert.That(File.Exists(output), Is.True, $"na_game_tool wrote nothing for {input}: {stdout.Result}{stderr.Result}");
  }
}
