using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using FileFormat.Embroidery;

namespace FileFormat.Embroidery.Tests;

/// <summary>
/// The stitch-list comparison every embroidery format here is held to: one <c>x,y,COMMAND</c> line
/// per entry, then one <c>THREAD #rrggbb,description,catalog,brand</c> line per thread, as
/// pyembroidery 1.5.1 prints them.
/// </summary>
/// <remarks>
/// The live oracle is the Python that <c>PYTHON</c> names, or <c>python3</c>/<c>python</c> on the
/// path; a test asking it is ignored on a machine where that Python cannot import pyembroidery.
/// Captured output committed beside the fixtures needs no Python at all.
/// </remarks>
internal static class EmbroideryOracle {

  private static readonly Dictionary<EmbroideryCommand, string> _Names = new() {
    [EmbroideryCommand.Stitch] = "STITCH",
    [EmbroideryCommand.Jump] = "JUMP",
    [EmbroideryCommand.Trim] = "TRIM",
    [EmbroideryCommand.Stop] = "STOP",
    [EmbroideryCommand.End] = "END",
    [EmbroideryCommand.ColorChange] = "COLOR_CHANGE",
    [EmbroideryCommand.SequinMode] = "SEQUIN_MODE",
    [EmbroideryCommand.SequinEject] = "SEQUIN_EJECT",
  };

  /// <summary>The script both the generators and the live tests print with.</summary>
  public const string DumpScript = """
    import sys
    import pyembroidery as p
    names = {p.STITCH: "STITCH", p.JUMP: "JUMP", p.TRIM: "TRIM", p.STOP: "STOP", p.END: "END",
             p.COLOR_CHANGE: "COLOR_CHANGE", p.SEQUIN_MODE: "SEQUIN_MODE", p.SEQUIN_EJECT: "SEQUIN_EJECT"}
    def num(v):
        text = ("%.3f" % v).rstrip("0").rstrip(".")
        return "0" if text == "-0" else text
    def field(v):
        return "" if v is None else str(v).replace(",", ";")
    pattern = p.read(sys.argv[1])
    for x, y, command in pattern.stitches:
        print("%s,%s,%s" % (num(x), num(y), names[command & p.COMMAND_MASK]))
    for t in pattern.threadlist:
        if t is None:
            print("THREAD none")
        else:
            print("THREAD #%06x,%s,%s,%s" % (t.color & 0xFFFFFF, field(t.description), field(t.catalog_number), field(t.brand)))
    """;

  public static string Number(double value) {
    var text = value.ToString("0.###", CultureInfo.InvariantCulture);
    return text == "-0" ? "0" : text;
  }

  private static string _Field(string value) => value.Replace(',', ';');

  /// <summary>Our stitch list and threads in the oracle's notation.</summary>
  public static List<string> Lines(IReadOnlyList<EmbroideryStitch> stitches, IReadOnlyList<EmbroideryThread?> threads) {
    var lines = stitches.Select(static s => $"{Number(s.X)},{Number(s.Y)},{_Names[s.Command]}").ToList();
    foreach (var t in threads)
      lines.Add(t is null
        ? "THREAD none"
        : string.Create(CultureInfo.InvariantCulture, $"THREAD #{t.Color & 0xFFFFFF:x6},{_Field(t.Description)},{_Field(t.Catalog)},{_Field(t.Brand)}"));
    return lines;
  }

  /// <summary>Only the stitch lines of a dump.</summary>
  public static List<string> StitchLines(IEnumerable<string> lines)
    => lines.Where(static l => !l.StartsWith("THREAD ", StringComparison.Ordinal)).ToList();

  /// <summary>The captured dump beside a fixture.</summary>
  public static List<string> Captured(string path) => File.ReadAllLines(path).ToList();

  private static string? _Python() {
    var configured = Environment.GetEnvironmentVariable("PYTHON");
    if (!string.IsNullOrWhiteSpace(configured) && File.Exists(configured))
      return configured;

    return OperatingSystem.IsWindows() ? "python" : "python3";
  }

  /// <summary>pyembroidery's dump of a file, or the test ignored where it cannot be asked.</summary>
  public static List<string> Read(string path) {
    var python = _Python()!;
    var startInfo = new ProcessStartInfo(python) {
      RedirectStandardOutput = true,
      RedirectStandardError = true,
      UseShellExecute = false,
    };
    startInfo.ArgumentList.Add("-c");
    startInfo.ArgumentList.Add(DumpScript);
    startInfo.ArgumentList.Add(path);

    Process? process = null;
    try {
      process = Process.Start(startInfo);
    } catch (Win32Exception) {
      // No Python, which is not a disagreement.
    }

    if (process == null)
      Assert.Ignore($"no {python} on this machine to ask");

    using (process) {
      var output = process!.StandardOutput.ReadToEndAsync();
      var error = process.StandardError.ReadToEnd();
      process.WaitForExit();
      if (error.Contains("No module named", StringComparison.Ordinal))
        Assert.Ignore("pyembroidery is not installed for this machine's Python");

      Assert.That(process.ExitCode, Is.Zero, error);
      return output.Result.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(static l => l.TrimEnd('\r')).ToList();
    }
  }

  /// <summary>The directory <c>EMBROIDERY_CORPUS</c> names, or the test ignored.</summary>
  public static DirectoryInfo Corpus() {
    var path = Environment.GetEnvironmentVariable("EMBROIDERY_CORPUS");
    if (string.IsNullOrWhiteSpace(path) || !Directory.Exists(path))
      Assert.Ignore("EMBROIDERY_CORPUS is not set to an existing directory.");

    return new DirectoryInfo(path!);
  }
}
