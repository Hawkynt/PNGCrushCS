using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using FileFormat.Bmp;
using FileFormat.Core;
using FileFormat.Dst;
using FileFormat.Jpeg;
using FileFormat.Png;
using Hawkynt.FileFormats.Images;

namespace Hawkynt.FileFormats.Images.Tests.DstModelStitch;

/// <summary>
/// What the tests of the stitch formats held in the DST stitch model (HUS, VIP, SHV, CSD, Pfaff,
/// PHB, PHC, PMV) have in common: the captured pyembroidery or libembroidery reads under
/// <c>Fixtures/&lt;Format&gt;</c>, the line form they are written in, pyembroidery asked live, and the
/// foreign files of the refusal audit. Kept apart from the shared <c>FileFormat.Embroidery</c> test
/// helpers so that moving these formats onto that model is a swap of this file.
/// </summary>
internal static class DstModelFixtures {

  public static string Directory(string format) => Path.Combine(TestContext.CurrentContext.TestDirectory, "Fixtures", format);

  public static string PathOf(string format, string name) => Path.Combine(Directory(format), name);

  public static byte[] Bytes(string format, string name) => File.ReadAllBytes(PathOf(format, name));

  /// <summary>The captured stitch lines of a fixture, without its thread lines.</summary>
  public static List<string> StitchLines(string format, string name)
    => File.ReadAllLines(PathOf(format, name + ".stitches.txt")).Where(static l => !l.StartsWith("THREAD ", StringComparison.Ordinal)).ToList();

  /// <summary>The captured thread lines of a fixture, <c>#rrggbb,description,catalog</c>.</summary>
  public static List<string> ThreadLines(string format, string name)
    => File.ReadAllLines(PathOf(format, name + ".stitches.txt")).Where(static l => l.StartsWith("THREAD ", StringComparison.Ordinal)).Select(static l => l[7..]).ToList();

  /// <summary>A coordinate as the fixtures print it: whole numbers as integers, anything else with three decimals.</summary>
  public static string Number(double value)
    => value == Math.Floor(value) && Math.Abs(value) < 1e15
      ? ((long)value).ToString(CultureInfo.InvariantCulture)
      : value.ToString("F3", CultureInfo.InvariantCulture);

  private static readonly Dictionary<DstCommand, string> _Names = new() {
    [DstCommand.Stitch] = "STITCH",
    [DstCommand.Jump] = "JUMP",
    [DstCommand.Trim] = "TRIM",
    [DstCommand.Stop] = "STOP",
    [DstCommand.End] = "END",
    [DstCommand.ColorChange] = "COLOR_CHANGE",
    [DstCommand.SequinMode] = "SEQUIN_MODE",
    [DstCommand.SequinEject] = "SEQUIN_EJECT",
    [DstCommand.NeedleSet] = "NEEDLE_SET",
  };

  /// <summary>
  /// A stitch list in the fixtures' line form, each coordinate multiplied by <paramref name="scale"/>
  /// the way pyembroidery multiplies the file's own unit into tenths of a millimetre.
  /// </summary>
  public static List<string> Lines(IEnumerable<DstStitch> stitches, double scale = 1, IReadOnlyList<int>? needles = null) {
    var lines = new List<string>();
    var needle = 0;
    foreach (var s in stitches) {
      var name = _Names[s.Command];
      if (s.Command == DstCommand.NeedleSet)
        name += ":" + (needles![needle++]).ToString(CultureInfo.InvariantCulture);
      var x = scale == 1 ? s.X : s.X * scale;
      var y = scale == 1 ? s.Y : s.Y * scale;
      lines.Add($"{Number(x)},{Number(y)},{name}");
    }

    return lines;
  }

  public static List<string> ThreadLines(IEnumerable<DstThread> threads)
    => threads.Select(static t => string.Create(CultureInfo.InvariantCulture, $"#{t.Color & 0xFFFFFF:x6},{t.Description},{t.Catalog}")).ToList();

  private const string _DumpScript = """
    import sys
    import pyembroidery as p
    names = {p.STITCH: "STITCH", p.JUMP: "JUMP", p.TRIM: "TRIM", p.STOP: "STOP", p.END: "END",
             p.COLOR_CHANGE: "COLOR_CHANGE", p.NEEDLE_SET: "NEEDLE_SET",
             p.SEQUIN_MODE: "SEQUIN_MODE", p.SEQUIN_EJECT: "SEQUIN_EJECT"}
    def number(v):
        return "%d" % v if v == int(v) else "%.3f" % v
    pattern = p.read(sys.argv[1])
    for x, y, c in pattern.stitches:
        name = names[c & p.COMMAND_MASK]
        if c & p.COMMAND_MASK == p.NEEDLE_SET:
            name += ":%d" % (((c >> 16) & 0xFF) - 1)
        print("%s,%s,%s" % (number(x), number(y), name))
    for thread in pattern.threadlist:
        print("THREAD %s,%s,%s" % (thread.hex_color(), thread.description or "", thread.catalog_number or ""))
    """;

  /// <summary>
  /// pyembroidery's reading of a file in the fixtures' line form, thread lines last, or the test
  /// skipped where Python with pyembroidery is not on this machine. <c>PYTHON</c> names the Python
  /// to use, as it does for the writer oracle.
  /// </summary>
  public static List<string> PyEmbroideryRead(string path) {
    var configured = Environment.GetEnvironmentVariable("PYTHON");
    var python = !string.IsNullOrWhiteSpace(configured) && File.Exists(configured)
      ? configured
      : OperatingSystem.IsWindows() ? "python" : "python3";
    var startInfo = new ProcessStartInfo(python) {
      RedirectStandardOutput = true,
      RedirectStandardError = true,
      UseShellExecute = false,
    };
    startInfo.ArgumentList.Add("-c");
    startInfo.ArgumentList.Add(_DumpScript);
    startInfo.ArgumentList.Add(path);

    Process? process = null;
    try {
      process = Process.Start(startInfo);
    } catch (System.ComponentModel.Win32Exception) {
      // No Python on the path, which is not a disagreement.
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

  /// <summary>Writes <paramref name="bytes"/> to a scratch file named <paramref name="fileName"/>, asks pyembroidery, and cleans up.</summary>
  public static List<string> PyEmbroideryReadBytes(byte[] bytes, string fileName) {
    var directory = System.IO.Directory.CreateTempSubdirectory("embroidery");
    try {
      var path = Path.Combine(directory.FullName, fileName);
      File.WriteAllBytes(path, bytes);
      return PyEmbroideryRead(path);
    } finally {
      directory.Delete(recursive: true);
    }
  }

  /// <summary>What the registry detects for <paramref name="bytes"/> stored under <paramref name="fileName"/>, the way files are detected.</summary>
  public static ImageFormat Detect(byte[] bytes, string fileName) {
    var directory = System.IO.Directory.CreateTempSubdirectory("embroidery");
    try {
      var path = Path.Combine(directory.FullName, fileName);
      File.WriteAllBytes(path, bytes);
      return FormatRegistry.DetectFromFile(new FileInfo(path));
    } finally {
      directory.Delete(recursive: true);
    }
  }

  /// <summary>A JPEG, a PNG and a BMP, for the refusal audit.</summary>
  public static IEnumerable<TestCaseData> Foreign() {
    var picture = Blocks(16, 12, [0xFF0000, 0x00FF00, 0x0000FF, 0xFFFF00, 0x00FFFF, 0xFF00FF]);
    yield return new TestCaseData(JpegWriter.ToBytes(JpegFile.FromRawImage(picture))).SetArgDisplayNames("jpeg");
    yield return new TestCaseData(PngWriter.ToBytes(PngFile.FromRawImage(picture))).SetArgDisplayNames("png");
    yield return new TestCaseData(BmpWriter.ToBytes(BmpFile.FromRawImage(picture))).SetArgDisplayNames("bmp");
  }

  /// <summary>An opaque picture in stripes and blocks of the given colours.</summary>
  public static RawImage Blocks(int width, int height, IReadOnlyList<int> colors) {
    var pixels = new byte[width * height * 3];
    for (var y = 0; y < height; ++y)
    for (var x = 0; x < width; ++x) {
      var color = colors[(x / 3 + y / 2 * 5) % colors.Count];
      var at = (y * width + x) * 3;
      pixels[at] = (byte)(color >> 16);
      pixels[at + 1] = (byte)(color >> 8);
      pixels[at + 2] = (byte)color;
    }

    return new() { Width = width, Height = height, Format = PixelFormat.Rgb24, PixelData = pixels };
  }

  /// <summary>Opaque only in the middle, transparent white around it, so the frame survives only through the writer's anchors.</summary>
  public static RawImage TransparentEdges(int color1, int color2) {
    var pixels = new byte[20 * 10 * 4];
    for (var i = 0; i < pixels.Length; i += 4)
      pixels[i] = pixels[i + 1] = pixels[i + 2] = 0xFF;
    for (var y = 3; y < 7; ++y)
    for (var x = 5; x < 15; ++x) {
      var at = (y * 20 + x) * 4;
      var color = x < 10 ? color1 : color2;
      pixels[at] = (byte)(color >> 16);
      pixels[at + 1] = (byte)(color >> 8);
      pixels[at + 2] = (byte)color;
      pixels[at + 3] = 255;
    }

    return new() { Width = 20, Height = 10, Format = PixelFormat.Rgba32, PixelData = pixels };
  }

  /// <summary>A picture in many colours, more than any thread table holds.</summary>
  public static RawImage Gradient(int width, int height) {
    var pixels = new byte[width * height * 3];
    for (var y = 0; y < height; ++y)
    for (var x = 0; x < width; ++x) {
      var at = (y * width + x) * 3;
      pixels[at] = (byte)(x * 255 / Math.Max(1, width - 1));
      pixels[at + 1] = (byte)(y * 255 / Math.Max(1, height - 1));
      pixels[at + 2] = (byte)((x + y) * 3);
    }

    return new() { Width = width, Height = height, Format = PixelFormat.Rgb24, PixelData = pixels };
  }

  /// <summary>Whether two pictures are the same size and the same pixels.</summary>
  public static void AssertSamePicture(RawImage actual, RawImage expected) {
    Assert.That((actual.Width, actual.Height), Is.EqualTo((expected.Width, expected.Height)), "size");
    Assert.That(actual.ToRgb24(), Is.EqualTo(expected.ToRgb24()), "pixels");
  }

  /// <summary>Which pixels a picture marks, ignoring their colours.</summary>
  public static bool[] Marked(RawImage image) {
    var rgb = image.ToRgb24();
    var marks = new bool[image.Width * image.Height];
    for (var i = 0; i < marks.Length; ++i)
      marks[i] = rgb[i * 3] != 0xFF || rgb[i * 3 + 1] != 0xFF || rgb[i * 3 + 2] != 0xFF;
    return marks;
  }
}
