using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Hawkynt.FileFormats.Images.Tests;

namespace FileFormat.Jpeg.Tests;

/// <summary>
/// The decoder, checked sample for sample against libjpeg-turbo's djpeg.
/// </summary>
/// <remarks>
/// Every case is a size on, one short of or one past a block or MCU edge, in every chroma layout, as a
/// baseline and a progressive file, with and without restart markers. Three faults were found this way.
/// Non-interleaved progressive AC scans walked the MCU-padded block grid instead of the component's
/// own, so a subsampled picture whose size was not a whole number of MCUs was right only in its first
/// block row. Horizontal-only chroma (4:2:2) was rounded with the 4:2:0 filter's biases, and
/// vertical-only chroma (4:4:0) was repeated rather than filtered. And libjpeg writes a restart interval
/// before every scan when it is given in MCU rows; one interval for the whole file lost every
/// non-interleaved scan at its first restart marker.
/// </remarks>
[TestFixture]
public sealed class DecoderOracleTests {

  private static readonly (int Width, int Height)[] _Sizes = [
    (1, 1), (7, 5), (16, 16), (17, 9), (33, 17), (64, 48), (129, 97), (250, 3),
  ];

  /// <summary>cjpeg's name for each layout; <c>null</c> for greyscale.</summary>
  private static readonly (string Name, string? Sample)[] _Layouts = [
    ("grey", null), ("444", "1x1"), ("422", "2x1"), ("420", "2x2"), ("440", "1x2"),
  ];

  private static byte[] _Picture(int width, int height) {
    var pixels = new byte[width * height * 3];
    var random = new Random(width * 7919 + height);
    for (var y = 0; y < height; ++y)
    for (var x = 0; x < width; ++x) {
      var at = (y * width + x) * 3;
      pixels[at] = (byte)(x * 255 / Math.Max(1, width - 1) ^ random.Next(48));
      pixels[at + 1] = (byte)(y * 255 / Math.Max(1, height - 1));
      pixels[at + 2] = (byte)((x * y + random.Next(16)) & 0xFF);
    }

    return pixels;
  }

  private static void _InScratch(string label, Action<DirectoryInfo> test) {
    var directory = Directory.CreateTempSubdirectory(label);
    try {
      test(directory);
    } finally {
      try { directory.Delete(recursive: true); } catch (IOException) { /* the temp tree is the OS's problem now */ }
    }
  }

  private static void _Run(string tool, string arguments) {
    using var process = ExternalTool.StartOrIgnore(tool, arguments);
    var complaint = process.StandardError.ReadToEnd();
    process.WaitForExit();
    Assert.That(process.ExitCode, Is.Zero, $"{tool} {arguments}: {complaint}");
  }

  /// <summary>djpeg's samples for a file, one byte per channel, and how many channels it gave.</summary>
  private static (byte[] Samples, int Channels) _Djpeg(DirectoryInfo directory, string name, byte[] jpeg) {
    var input = Path.Combine(directory.FullName, name + ".jpg");
    var output = Path.Combine(directory.FullName, name + ".pnm");
    File.WriteAllBytes(input, jpeg);
    _Run("djpeg", $"-pnm -outfile \"{output}\" \"{input}\"");

    var pnm = File.ReadAllBytes(output);
    var position = 0;
    string Token() {
      while (char.IsWhiteSpace((char)pnm[position])) ++position;
      var start = position;
      while (!char.IsWhiteSpace((char)pnm[position])) ++position;
      return Encoding.ASCII.GetString(pnm, start, position - start);
    }

    var channels = Token() == "P6" ? 3 : 1;
    _ = Token(); _ = Token(); _ = Token();
    return (pnm[(position + 1)..], channels);
  }

  /// <summary>Our samples, in djpeg's channel count.</summary>
  private static byte[] _Ours(byte[] jpeg, int channels) {
    var decoded = JpegReader.FromSpan(jpeg);
    var rgb = decoded.RgbPixelData ?? throw new AssertionException("The JPEG reader returned no RGB samples.");
    if (channels == 3 || rgb.Length == decoded.Width * decoded.Height)
      return rgb;

    var grey = new byte[decoded.Width * decoded.Height];
    for (var i = 0; i < grey.Length; ++i)
      grey[i] = rgb[i * 3];

    return grey;
  }

  private static void _AssertSameAsDjpeg(DirectoryInfo directory, string name, byte[] jpeg) {
    var (expected, channels) = _Djpeg(directory, name, jpeg);
    var actual = _Ours(jpeg, channels);
    Assert.That(actual.Length, Is.EqualTo(expected.Length), $"{name}: sample count");
    var first = Enumerable.Range(0, expected.Length).FirstOrDefault(i => actual[i] != expected[i], -1);
    Assert.That(first, Is.EqualTo(-1),
      () => $"{name}: first difference at sample {first} (row {first / channels / Math.Max(1, JpegReader.FromSpan(jpeg).Width)}): ours {actual[first]}, djpeg {expected[first]}");
  }

  /// <summary>Files libjpeg makes: every layout, baseline and progressive, restarts in blocks and, through jpegtran, in MCU rows.</summary>
  [Test]
  [Category("Conformance")]
  public void FilesMadeByLibjpeg_DecodeToDjpegsSamples(
    [Values(0, 1, 3, 7)] int restart
  ) => _InScratch("jpeg-decoder-oracle", directory => {
    foreach (var (width, height) in _Sizes) {
      var picture = _Picture(width, height);
      var ppm = Path.Combine(directory.FullName, $"p{width}x{height}.ppm");
      File.WriteAllBytes(ppm, [.. Encoding.ASCII.GetBytes($"P6\n{width} {height}\n255\n"), .. picture]);

      foreach (var (layout, sample) in _Layouts)
      foreach (var mode in new[] { "baseline", "progressive", "jpegtran" }) {
        if (mode == "jpegtran" && restart == 0)
          continue;

        var name = $"{width}x{height}-{layout}-{mode}-rst{restart}";
        var output = Path.Combine(directory.FullName, name + ".jpg");
        var colour = sample == null ? "-grayscale" : $"-sample {sample},1x1,1x1";
        var restartBlocks = restart > 0 && mode != "jpegtran" ? $"-restart {restart}B" : "";
        var progressive = mode == "progressive" ? "-progressive" : "";
        _Run("cjpeg", $"{colour} {restartBlocks} {progressive} -outfile \"{output}\" \"{ppm}\"");
        if (mode == "jpegtran") {
          // Restarts in MCU rows: libjpeg works out an interval per scan and writes a DRI before each.
          var source = output + ".baseline";
          File.Move(output, source);
          _Run("jpegtran", $"-progressive -restart {restart} -outfile \"{output}\" \"{source}\"");
        }

        _AssertSameAsDjpeg(directory, name, File.ReadAllBytes(output));
      }
    }
  });

  /// <summary>Files our writer makes, the progressive ones with and without restarts in every scan.</summary>
  [Test]
  [Category("Conformance")]
  public void FilesMadeByOurWriter_DecodeToDjpegsSamples(
    [Values(0, 1, 3, 7)] int restart
  ) => _InScratch("jpeg-decoder-oracle-writer", directory => {
    foreach (var (width, height) in _Sizes) {
      var pixels = _Picture(width, height);
      foreach (var (subsampling, isGrayscale, layout) in new[] {
        (JpegSubsampling.Chroma444, true, "grey"),
        (JpegSubsampling.Chroma444, false, "444"),
        (JpegSubsampling.Chroma422, false, "422"),
        (JpegSubsampling.Chroma420, false, "420"),
      }) {
        var baseline = JpegWriter.LossyEncode(pixels, width, height, 85, JpegMode.Baseline, subsampling, true, isGrayscale);
        foreach (var mode in new[] { JpegMode.Baseline, JpegMode.Progressive }) {
          var image = JpegManagedDecoder.DecodeToCoefficients(baseline);
          image.RestartInterval = restart;
          var file = JpegCoefficientWriter.Write(image, mode, optimizeHuffman: true, stripMetadata: true);
          _AssertSameAsDjpeg(directory, $"{width}x{height}-{layout}-{mode}-rst{restart}", file);
        }
      }
    }
  });
}
