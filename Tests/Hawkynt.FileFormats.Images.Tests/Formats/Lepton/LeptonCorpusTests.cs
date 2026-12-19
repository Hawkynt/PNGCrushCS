using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace FileFormat.Lepton.Tests;

/// <summary>Compares against lepton_jpeg_rust's sample folder, when <c>LEPTON_CORPUS</c> points at it.</summary>
/// <remarks>
/// Every <c>name.lep</c> must restore <c>name.jpg</c> (or the JPEG its suffix names) byte for byte, and
/// every JPEG lepton_jpeg_rust's own tests compress must compress here too. With <c>LEPTON_OUT</c> set,
/// the files written here are kept for decoding with lepton_jpeg_util.
/// </remarks>
[TestFixture]
[Category("Conformance")]
public sealed class LeptonCorpusTests {

  private static readonly string[] _Encodable = [
    "android", "androidcrop", "androidcropoptions", "androidprogressive", "androidprogressive_garbage", "androidtrail", "colorswap",
    "gray2sf", "grayscale", "hq", "iphone", "iphonecity", "iphonecity_with_16KGarbage", "iphonecity_with_1MGarbage", "iphonecrop",
    "iphonecrop2", "iphoneprogressive", "iphoneprogressive2", "progressive_late_dht", "out_of_order_dqt", "slrcity", "slrhills",
    "slrindoor", "tiny", "trailingrst", "trailingrst2", "trunc",
  ];

  private static string _Corpus() {
    var corpus = Environment.GetEnvironmentVariable("LEPTON_CORPUS");
    if (corpus == null || !Directory.Exists(corpus))
      Assert.Ignore("Set LEPTON_CORPUS to lepton_jpeg_rust's images folder.");
    return corpus!;
  }

  private static string? _Expected(string corpus, string name) {
    foreach (var candidate in new[] { name, name[..Math.Max(name.LastIndexOf('_'), 0)] }) {
      var path = Path.Combine(corpus, candidate + ".jpg");
      if (candidate.Length > 0 && File.Exists(path))
        return path;
    }

    return null;
  }

  [Test]
  public void EveryLepRestoresItsJpeg() {
    var corpus = _Corpus();
    var failures = new List<string>();
    var matched = 0;
    foreach (var lep in Directory.GetFiles(corpus, "*.lep").Order()) {
      var name = Path.GetFileNameWithoutExtension(lep);
      // t.jpg is not the JPEG inside t.lep: compare with what lepton_jpeg_util restores, saved as t.oracle.jpg.
      var expectedPath = name == "t" ? Path.Combine(corpus, "t.oracle.jpg") : _Expected(corpus, name);
      if (expectedPath != null && !File.Exists(expectedPath))
        expectedPath = null;
      if (expectedPath == null)
        continue;

      var expected = File.ReadAllBytes(expectedPath);
      try {
        // As lepton_jpeg_rust's end_to_end tests: these two files do not record their arithmetic.
        var arithmetic = name switch {
          "mathoverflow_scalar" => LeptonArithmetic.ThirtyTwoBit,
          "mathoverflow_32" => LeptonArithmetic.ThirtyTwoBitDcEstimate,
          _ => LeptonArithmetic.SixteenBit,
        };
        var actual = LeptonReader.ToJpegBytes(File.ReadAllBytes(lep), arithmetic);
        if (actual.AsSpan().SequenceEqual(expected))
          ++matched;
        else
          failures.Add($"{name}: {actual.Length} bytes differ from {expected.Length} at {_FirstDifference(actual, expected)}");
      } catch (Exception exception) {
        failures.Add($"{name}: {exception.GetType().Name} {exception.Message}");
      }
    }

    TestContext.Out.WriteLine($"{matched} restored exactly");
    Assert.That(failures, Is.Empty, string.Join(Environment.NewLine, failures));
  }

  [Test]
  public void EveryEncodableJpegCompresses() {
    var corpus = _Corpus();
    var output = Environment.GetEnvironmentVariable("LEPTON_OUT");
    var failures = new List<string>();
    foreach (var name in _Encodable) {
      var jpeg = File.ReadAllBytes(Path.Combine(corpus, name + ".jpg"));
      try {
        var lep = LeptonWriter.FromJpegBytes(jpeg);
        TestContext.Out.WriteLine($"{name}: {jpeg.Length} -> {lep.Length}");
        if (output != null)
          File.WriteAllBytes(Path.Combine(output, name + ".lep"), lep);
      } catch (Exception exception) {
        failures.Add($"{name}: {exception.GetType().Name} {exception.Message}");
      }
    }

    Assert.That(failures, Is.Empty, string.Join(Environment.NewLine, failures));
  }

  [Test]
  public void UnsupportedJpegsAreRefused() {
    var corpus = _Corpus();
    foreach (var name in new[] { "half_scan", "narrowrst", "nofsync", "nonoptimalprogressive", "zeros_in_dqt_tables", "arithmetic", "fourcolorchannels" }) {
      var path = Path.Combine(corpus, name + ".jpg");
      if (!File.Exists(path))
        continue;
      var jpeg = File.ReadAllBytes(path);
      Assert.That(() => LeptonWriter.FromJpegBytes(jpeg), Throws.InstanceOf<NotSupportedException>().Or.InstanceOf<InvalidDataException>(), name);
    }
  }

  private static int _FirstDifference(byte[] a, byte[] b) {
    var length = Math.Min(a.Length, b.Length);
    for (var i = 0; i < length; ++i)
      if (a[i] != b[i])
        return i;
    return length;
  }
}
