using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using FileFormat.Bmp;
using FileFormat.Core;
using FileFormat.Jpeg;
using FileFormat.Pes;
using FileFormat.Png;

namespace FileFormat.Embroidery.Tests;

/// <summary>What the stitch-format tests share: pyembroidery's names, its live reading, and pictures.</summary>
internal static class EmbroideryTestSupport {

  private static readonly Dictionary<EmbroideryCommand, string> _Names = new() {
    [EmbroideryCommand.Stitch] = "STITCH",
    [EmbroideryCommand.Jump] = "JUMP",
    [EmbroideryCommand.Trim] = "TRIM",
    [EmbroideryCommand.Stop] = "STOP",
    [EmbroideryCommand.End] = "END",
    [EmbroideryCommand.ColorChange] = "COLOR_CHANGE",
    [EmbroideryCommand.SequinMode] = "SEQUIN_MODE",
    [EmbroideryCommand.SequinEject] = "SEQUIN_EJECT",
    [EmbroideryCommand.NeedleSet] = "NEEDLE_SET",
    [EmbroideryCommand.Slow] = "SLOW",
    [EmbroideryCommand.Fast] = "FAST",
  };

  /// <summary>One line per entry, as the fixture generators print pyembroidery's reading.</summary>
  public static List<string> Lines(IEnumerable<EmbroideryStitch> stitches)
    => stitches.Select(static s => s.Command == EmbroideryCommand.NeedleSet
      ? string.Create(CultureInfo.InvariantCulture, $"{s.X},{s.Y},NEEDLE_SET,{s.Needle}")
      : string.Create(CultureInfo.InvariantCulture, $"{s.X},{s.Y},{_Names[s.Command]}")).ToList();

  /// <summary>One <c>THREAD #rrggbb</c> line per thread.</summary>
  public static IEnumerable<string> ThreadLines(IEnumerable<EmbroideryThread> threads)
    => threads.Select(static t => string.Create(CultureInfo.InvariantCulture, $"THREAD #{t.Color & 0xFFFFFF:x6}"));

  /// <summary>The stitch lines of a captured <c>.stitches.txt</c>.</summary>
  public static List<string> ExpectedStitches(string path)
    => File.ReadAllLines(path).Where(static l => !l.StartsWith("THREAD ", StringComparison.Ordinal)).ToList();

  /// <summary>The thread lines of a captured <c>.stitches.txt</c>, colour only.</summary>
  public static List<string> ExpectedThreads(string path)
    => File.ReadAllLines(path).Where(static l => l.StartsWith("THREAD ", StringComparison.Ordinal))
      .Select(static l => l.Split(',')[0]).ToList();

  private const string _DumpScript = """
    import sys
    import pyembroidery as p
    from pyembroidery.EmbFunctions import decode_embroidery_command
    names = {p.STITCH: "STITCH", p.JUMP: "JUMP", p.TRIM: "TRIM", p.STOP: "STOP", p.END: "END",
             p.COLOR_CHANGE: "COLOR_CHANGE", p.NEEDLE_SET: "NEEDLE_SET", p.SEQUIN_MODE: "SEQUIN_MODE",
             p.SEQUIN_EJECT: "SEQUIN_EJECT", p.SLOW: "SLOW", p.FAST: "FAST"}
    pattern = p.read(sys.argv[1])
    for x, y, command in pattern.stitches:
        name = names[command & p.COMMAND_MASK]
        if command & p.COMMAND_MASK == p.NEEDLE_SET:
            print("%d,%d,%s,%d" % (x, y, name, decode_embroidery_command(command)[2]))
        else:
            print("%d,%d,%s" % (x, y, name))
    for thread in pattern.threadlist:
        print("THREAD #%06x" % (thread.color & 0xFFFFFF))
    """;

  /// <summary>pyembroidery's reading of a file, or the test ignored where pyembroidery is not installed.</summary>
  public static List<string> PyEmbroideryRead(string path) {
    var python = Environment.GetEnvironmentVariable("PYEMBROIDERY_PYTHON");
    if (string.IsNullOrEmpty(python))
      python = Environment.GetEnvironmentVariable("PYTHON");
    if (string.IsNullOrEmpty(python))
      python = OperatingSystem.IsWindows() ? "python" : "python3";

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

  /// <summary>Writes <paramref name="bytes"/> to a scratch file named <paramref name="name"/> and hands its path over.</summary>
  public static T WithScratchFile<T>(string name, byte[] bytes, Func<string, T> use) {
    var directory = Directory.CreateTempSubdirectory("embroidery");
    try {
      var path = Path.Combine(directory.FullName, name);
      File.WriteAllBytes(path, bytes);
      return use(path);
    } finally {
      directory.Delete(recursive: true);
    }
  }

  /// <summary>
  /// The drawn design is the one the PES pyembroidery converted it to draws: the same frame, the
  /// same pixels sewn, and every PES block drawn in one colour of ours. The colours themselves are
  /// not compared, since PES names Brother chart threads and the other format may name others or none.
  /// A thread that is pure white is drawn white on the white cloth here, while PES draws it in the
  /// nearest chart colour, so where the design names white, a white pixel of ours may be sewn in the PES.
  /// </summary>
  public static void AssertDrawsAsThePes(RawImage ours, byte[] pesBytes, bool namesWhite = false) {
    var theirs = PesFile.ToRawImage(PesReader.FromBytes(pesBytes));
    Assert.That((ours.Width, ours.Height), Is.EqualTo((theirs.Width, theirs.Height)), "frame");

    var white = ((byte)255, (byte)255, (byte)255);
    var map = new Dictionary<(byte, byte, byte), (byte, byte, byte)>();
    for (var i = 0; i < ours.PixelData.Length; i += 3) {
      var a = (ours.PixelData[i], ours.PixelData[i + 1], ours.PixelData[i + 2]);
      var b = (theirs.PixelData[i], theirs.PixelData[i + 1], theirs.PixelData[i + 2]);
      if (namesWhite && a == white)
        continue;

      Assert.That(a == white, Is.EqualTo(b == white), $"pixel {i / 3} sewn on one side only");
      if (map.TryGetValue(b, out var seen))
        Assert.That(a, Is.EqualTo(seen), $"pixel {i / 3}: one PES block, two colours of ours");
      else
        map[b] = a;
    }
  }

  /// <summary>An opaque picture in <paramref name="colors"/> colours, in stripes and blocks.</summary>
  public static RawImage Blocks(int width, int height, int colors) {
    var pixels = new byte[width * height * 3];
    for (var y = 0; y < height; ++y)
    for (var x = 0; x < width; ++x) {
      var index = (x / 3 + y / 2 * 5) % colors;
      var at = (y * width + x) * 3;
      pixels[at] = (byte)(index * 37 + 11);
      pixels[at + 1] = (byte)(255 - index * 23);
      pixels[at + 2] = (byte)(index * 71 % 256);
    }

    return new() { Width = width, Height = height, Format = PixelFormat.Rgb24, PixelData = pixels };
  }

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

  /// <summary>Opaque only in the middle, so the frame survives only through the writer's anchors.</summary>
  public static RawImage TransparentEdges() {
    var pixels = new byte[20 * 10 * 4];
    for (var y = 3; y < 7; ++y)
    for (var x = 5; x < 15; ++x) {
      var at = (y * 20 + x) * 4;
      pixels[at] = (byte)(x < 10 ? 200 : 20);
      pixels[at + 1] = 40;
      pixels[at + 2] = (byte)(y * 30);
      pixels[at + 3] = 255;
    }

    return new() { Width = 20, Height = 10, Format = PixelFormat.Rgba32, PixelData = pixels };
  }

  /// <summary>A JPEG, a PNG and a BMP, for the refusal audit.</summary>
  public static IEnumerable<TestCaseData> Foreign() {
    var picture = Blocks(16, 12, 6);
    yield return new TestCaseData(JpegWriter.ToBytes(JpegFile.FromRawImage(picture))).SetArgDisplayNames("jpeg");
    yield return new TestCaseData(PngWriter.ToBytes(PngFile.FromRawImage(picture))).SetArgDisplayNames("png");
    yield return new TestCaseData(BmpWriter.ToBytes(BmpFile.FromRawImage(picture))).SetArgDisplayNames("bmp");
  }

  /// <summary>
  /// Whether every pixel of <paramref name="drawn"/> that is not cloth lies where <paramref name="source"/>
  /// is opaque, and every opaque source pixel is sewn: the shapes survived even where colours did not.
  /// Returns the colour each source colour came back as.
  /// </summary>
  public static Dictionary<int, int> AssertSameShapes(RawImage source, RawImage drawn) {
    Assert.That((drawn.Width, drawn.Height), Is.EqualTo((source.Width, source.Height)), "frame");
    var rgba = source.ToRgba32();
    var map = new Dictionary<int, int>();
    for (var i = 0; i < source.Width * source.Height; ++i) {
      var opaque = rgba[i * 4 + 3] != 0;
      var colour = (drawn.PixelData[i * 3] << 16) | (drawn.PixelData[i * 3 + 1] << 8) | drawn.PixelData[i * 3 + 2];
      if (!opaque) {
        Assert.That(colour, Is.EqualTo(0xFFFFFF), $"pixel {i} is transparent in the source");
        continue;
      }

      var sourceColour = (rgba[i * 4] << 16) | (rgba[i * 4 + 1] << 8) | rgba[i * 4 + 2];
      if (map.TryGetValue(sourceColour, out var seen))
        Assert.That(colour, Is.EqualTo(seen), $"pixel {i}: one source colour came back as two");
      else
        map[sourceColour] = colour;
    }

    return map;
  }
}
