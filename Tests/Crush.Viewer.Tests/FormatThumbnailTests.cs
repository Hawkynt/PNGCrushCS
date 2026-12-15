using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using FileFormat.Core;
using Hawkynt.FileFormats.Images;

namespace Crush.Viewer.Tests;

/// <summary>A thumbnail for every format the library writes, and no harm from a broken file of any of them.</summary>
/// <remarks>
/// Each format gets the four-quadrant picture of <see cref="FormatSamples"/> at a size it takes. Its
/// thumbnail has to come out the shape and colours of the same file decoded whole and scaled down,
/// and, where the format keeps the picture's size, the right way up. Then the file is broken two dozen
/// ways — cut short, bits flipped, a region zeroed, its size fields set to nothing or to billions, its
/// first words to all ones — and each broken copy has to be decoded or refused within the time limit
/// and without allocating gigabytes for a file of a few kilobytes.
/// </remarks>
[TestFixture]
[NonParallelizable]
public sealed class FormatThumbnailTests {

  private const int _EDGE = 96;

  /// <summary>How long a decode of a small broken file may take before it counts as a hang.</summary>
  private static readonly TimeSpan _LIMIT = TimeSpan.FromSeconds(10);

  /// <summary>Most a decode of a broken file of under a megabyte may allocate.</summary>
  private const long _MAX_ALLOCATION = 512L << 20;

  /// <summary>Formats whose own output the registry does not read back from a file of the primary extension.</summary>
  /// <remarks>The viewer shows these as broken cells, which is the right answer for a file it cannot read; the readers are what is missing.</remarks>
  private static readonly Dictionary<ImageFormat, string> _NotReadBack = new() {
    [ImageFormat.Apple3201] = "the reader says the writer's file ends before its picture does",
    [ImageFormat.Zx81] = "the reader hands back fewer pixel bytes than its 256 x 192 one-bit picture needs",
    [ImageFormat.C16Plus4] = "the reader hands back fewer pixel bytes than its picture needs",
    [ImageFormat.Vic20] = "the reader hands back fewer pixel bytes than its picture needs",
    [ImageFormat.JupiterAce] = "the reader hands back fewer pixel bytes than its picture needs",
    [ImageFormat.Vector06c] = "the reader hands back fewer pixel bytes than its picture needs",
  };

  /// <summary>Formats with a reader that still hangs or allocates without bound on some broken copy, and why.</summary>
  /// <remarks>
  /// Skipped rather than run: a decode that never ends stays behind as one of the few runaways the
  /// decoder slots allow, and would starve the tests after it. Each entry is a reader bug.
  /// </remarks>
  private static readonly Dictionary<ImageFormat, string> _KnownBroken = new() {
  };

  private static IEnumerable<TestCaseData> _Writable() =>
    FormatSamples.Writable().Select(e => new TestCaseData(e.Format).SetName($"{{m}}({e.Format})"));

  private static T _Decode<T>(Func<T> work, TimeSpan limit, out double milliseconds, out long allocated) {
    using var slot = new DecodeSlot("format test", background: false);
    long bytes = 0;
    var clock = Stopwatch.StartNew();
    try {
      return slot.Run(() => {
        var before = GC.GetAllocatedBytesForCurrentThread();
        try {
          return work();
        } finally {
          bytes = GC.GetAllocatedBytesForCurrentThread() - before;
        }
      }, limit);
    } finally {
      milliseconds = clock.Elapsed.TotalMilliseconds;
      allocated = bytes;
    }
  }

  /// <summary>Mean red, green and blue of each quarter of a thumbnail, leaving out a band along the middle lines.</summary>
  private static (double R, double G, double B)[] _Quadrants(Thumbnail thumbnail) {
    var sums = new double[4, 4];
    var (w, h) = (thumbnail.Width, thumbnail.Height);
    for (var y = 0; y < h; ++y)
    for (var x = 0; x < w; ++x) {
      if (Math.Abs(2 * x + 1 - w) <= Math.Max(2, w / 8) || Math.Abs(2 * y + 1 - h) <= Math.Max(2, h / 8))
        continue;

      var argb = thumbnail.Argb[y * w + x];
      var q = (y * 2 >= h ? 2 : 0) + (x * 2 >= w ? 1 : 0);
      sums[q, 0] += (argb >> 16) & 0xFF;
      sums[q, 1] += (argb >> 8) & 0xFF;
      sums[q, 2] += argb & 0xFF;
      sums[q, 3] += 1;
    }

    return Enumerable.Range(0, 4)
      .Select(q => sums[q, 3] == 0 ? (0d, 0d, 0d) : (sums[q, 0] / sums[q, 3], sums[q, 1] / sums[q, 3], sums[q, 2] / sums[q, 3]))
      .ToArray();
  }

  [TestCaseSource(nameof(_Writable))]
  [Category("Unit")]
  public void WrittenFile_GetsTheThumbnailOfItsFullDecode(ImageFormat format) {
    using var scratch = new ScratchFolder("format-thumbnail");
    var entry = FormatRegistry.GetEntry(format)!;
    if (FormatSamples.Write(entry, scratch.Directory) is not { } written)
      throw new IgnoreException($"The {format} writer takes none of the sample pictures.");

    var (file, source) = written;

    var thumbnail = _Decode(() => ThumbnailDecoder.Decode(file, _EDGE), _LIMIT, out var milliseconds, out _);
    TestContext.Out.WriteLine($"{format}: {source.Width}x{source.Height}, {file.Length} bytes, thumbnail in {milliseconds:0} ms");

    var full = _Decode(() => FormatRegistry.Read(file), _LIMIT, out _, out _);
    if (full == null) {
      Assert.That(thumbnail, Is.Null, "a file the registry cannot read gets the broken cell");
      if (_NotReadBack.TryGetValue(format, out var why))
        Assert.Ignore(why);

      Assert.Fail($"The registry does not read back the {format} file it wrote.");
    }

    Assert.That(thumbnail, Is.Not.Null, "a file the registry reads gets a thumbnail");
    var expected = ThumbnailDecoder.Fit(full!, _EDGE);
    Assert.That(thumbnail!.Width, Is.EqualTo(expected.Width).Within(1), "width, as the full decode scaled down");
    Assert.That(thumbnail.Height, Is.EqualTo(expected.Height).Within(1), "height, as the full decode scaled down");
    if (thumbnail.Width < 8 || thumbnail.Height < 8)
      return;

    var got = _Quadrants(thumbnail);
    var want = _Quadrants(expected);
    for (var q = 0; q < 4; ++q) {
      Assert.That(got[q].R, Is.EqualTo(want[q].R).Within(16), $"quadrant {q}: red");
      Assert.That(got[q].G, Is.EqualTo(want[q].G).Within(16), $"quadrant {q}: green");
      Assert.That(got[q].B, Is.EqualTo(want[q].B).Within(16), $"quadrant {q}: blue");
    }

    // Where the format kept the picture's size and its four colours, each quarter has to be the
    // colour written there. A picture turned or mirrored on the way puts them elsewhere. Formats
    // that reduce the picture to their own few colours cannot be held to this and are left out.
    if (full!.Width != source.Width || full.Height != source.Height || source.PaletteCount is > 0 and < 4)
      return;

    var faithful = Enumerable.Range(0, 4).All(q => _Near(want[q], FormatSamples.Quadrants[q], 48));
    if (!faithful)
      return;

    for (var q = 0; q < 4; ++q)
      Assert.That(_Near(got[q], FormatSamples.Quadrants[q], 48), Is.True, $"quadrant {q} is {got[q]}, written as {FormatSamples.Quadrants[q]}");
  }

  /// <summary>Whether a colour is within <paramref name="tolerance"/> of another in every channel.</summary>
  private static bool _Near((double R, double G, double B) got, (byte R, byte G, byte B) want, double tolerance)
    => Math.Abs(got.R - want.R) <= tolerance && Math.Abs(got.G - want.G) <= tolerance && Math.Abs(got.B - want.B) <= tolerance;

  [TestCaseSource(nameof(_Writable))]
  [Category("Unit")]
  public void BrokenCopies_AreDecodedOrRefusedInTimeAndWithinMemory(ImageFormat format) {
    if (_KnownBroken.TryGetValue(format, out var known))
      Assert.Ignore(known);

    using var scratch = new ScratchFolder("format-broken");
    var entry = FormatRegistry.GetEntry(format)!;
    if (FormatSamples.Write(entry, scratch.Directory) is not { } written)
      throw new IgnoreException($"The {format} writer takes none of the sample pictures.");

    var (file, source) = written;

    var good = File.ReadAllBytes(file.FullName);
    var failures = new List<string>();
    foreach (var (name, bytes) in FormatSamples.Corruptions(good, source.Width, source.Height, (int)format)) {
      File.WriteAllBytes(file.FullName, bytes);
      file.Refresh();
      try {
        _Decode(() => ThumbnailDecoder.Decode(file, _EDGE), _LIMIT, out var milliseconds, out var allocated);
        if (allocated > _MAX_ALLOCATION)
          failures.Add($"{name}: allocated {allocated >> 20} MB for a file of {bytes.Length} bytes");
        if (milliseconds > 1000)
          TestContext.Out.WriteLine($"{name}: slow, {milliseconds:0} ms");
      } catch (DecodeTimeoutException) {
        failures.Add($"{name}: still decoding after {_LIMIT.TotalSeconds} s");
      } catch (Exception ex) {
        // The loader turns this into a broken cell; worth knowing about, not a failure of the viewer.
        TestContext.Out.WriteLine($"{name}: threw {ex.GetType().Name}: {ex.Message}");
      }
    }

    Assert.That(failures, Is.Empty, string.Join(Environment.NewLine, failures));
  }

  /// <summary>The variables the library's corpus tests read: sembiance's sample folders, and one file per format written by ImageMagick.</summary>
  private static readonly string[] _CORPUS_VARIABLES = ["SHARED_EXTENSION_CORPUS", "IMAGEMAGICK_CORPUS"];

  /// <summary>Real files, where a corpus is on the machine: each gets the thumbnail of its full decode, in time.</summary>
  /// <remarks>
  /// These are files other programs wrote — animations, multi-page documents, palettes, one-bit faxes,
  /// 16-bit and HDR pictures, CMYK, alpha — so they reach paths the generated pictures do not. A file
  /// the registry cannot read has to get the broken cell rather than an exception or a hang.
  /// </remarks>
  [Test]
  [Category("Conformance")]
  public void CorpusSamples_GetTheThumbnailOfTheirFullDecodeInTime() {
    var roots = _CORPUS_VARIABLES.Select(Environment.GetEnvironmentVariable).Where(r => r != null && Directory.Exists(r)).ToArray();
    if (roots.Length == 0)
      Assert.Ignore($"Set {string.Join(" or ", _CORPUS_VARIABLES)} to a folder of sample files.");

    var limit = TimeSpan.FromSeconds(15);
    var failures = new List<string>();
    var slow = new List<string>();
    var files = roots.SelectMany(r => Directory.EnumerateFiles(r!, "*", SearchOption.AllDirectories)).Order(StringComparer.Ordinal).Take(5000);
    foreach (var path in files) {
      var file = new FileInfo(path);
      Thumbnail? thumbnail;
      double milliseconds;
      try {
        thumbnail = _Decode(() => ThumbnailDecoder.Decode(file, _EDGE), limit, out milliseconds, out _);
      } catch (DecodeTimeoutException) {
        failures.Add($"{path}: no thumbnail after {limit.TotalSeconds} s");
        continue;
      } catch (Exception ex) {
        failures.Add($"{path}: thumbnail threw {ex.GetType().Name}: {ex.Message}");
        continue;
      }

      if (milliseconds > 250)
        slow.Add($"{path}: {milliseconds:0} ms");

      RawImage? full;
      try {
        full = _Decode(() => FormatRegistry.Read(file), limit, out _, out _);
      } catch (Exception) {
        continue;
      }

      if (full == null || !full.HasEnoughPixelData)
        continue;
      if (thumbnail == null) {
        failures.Add($"{path}: the registry reads it, but it got the broken cell");
        continue;
      }

      var expected = ThumbnailDecoder.Fit(full, _EDGE);
      if (Math.Abs(thumbnail.Width - expected.Width) > 1 || Math.Abs(thumbnail.Height - expected.Height) > 1) {
        // An embedded preview of another shape, or an orientation the full decode does not apply, is
        // still the right picture; only the area has to agree.
        if (Math.Abs(thumbnail.Width - expected.Height) > 1 || Math.Abs(thumbnail.Height - expected.Width) > 1)
          failures.Add($"{path}: thumbnail {thumbnail.Width}x{thumbnail.Height}, full decode scaled down {expected.Width}x{expected.Height}");
        continue;
      }

      if (thumbnail.Width < 8 || thumbnail.Height < 8)
        continue;

      var got = _Quadrants(thumbnail);
      var want = _Quadrants(expected);
      for (var q = 0; q < 4; ++q)
        if (Math.Abs(got[q].R - want[q].R) > 24 || Math.Abs(got[q].G - want[q].G) > 24 || Math.Abs(got[q].B - want[q].B) > 24) {
          failures.Add($"{path}: quadrant {q} is {got[q]}, the full decode {want[q]}");
          break;
        }
    }

    if (slow.Count > 0)
      TestContext.Out.WriteLine("Thumbnails over 250 ms:" + Environment.NewLine + string.Join(Environment.NewLine, slow));

    Assert.That(failures, Is.Empty, string.Join(Environment.NewLine, failures));
  }

  /// <summary>Thumbnail time per format at a size a real file of it might have, with the slow ones named.</summary>
  [Test]
  [Category("Performance")]
  public void ThumbnailTime_PerFormat() {
    using var scratch = new ScratchFolder("format-timing");
    var slow = new List<string>();
    foreach (var entry in FormatSamples.Writable()) {
      var folder = scratch.Sub(entry.Format.ToString());
      if (FormatSamples.Write(entry, folder, width: 1600, height: 1200) is not { } written)
        continue;

      var (file, source) = written;

      try {
        _Decode(() => ThumbnailDecoder.Decode(file, _EDGE), TimeSpan.FromSeconds(30), out _, out _);
        _Decode(() => ThumbnailDecoder.Decode(file, _EDGE), TimeSpan.FromSeconds(30), out var milliseconds, out var allocated);
        TestContext.Out.WriteLine($"{entry.Format,-28} {source.Width,5}x{source.Height,-5} {file.Length,9} bytes {milliseconds,8:0.0} ms {allocated >> 20,6} MB");
        if (milliseconds > 250)
          slow.Add($"{entry.Format} ({source.Width}x{source.Height}): {milliseconds:0} ms");
      } catch (Exception ex) {
        TestContext.Out.WriteLine($"{entry.Format,-28} failed: {ex.GetType().Name}");
      }
    }

    if (slow.Count > 0)
      Assert.Warn("Thumbnails over 250 ms:" + Environment.NewLine + string.Join(Environment.NewLine, slow));
  }
}
