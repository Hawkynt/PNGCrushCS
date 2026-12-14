using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using Crush.Viewer;
using Hawkynt.FileFormats.Images;

namespace ViewerBench;

/// <summary>Times the viewer's window-free stages on a folder and reports them as text.</summary>
/// <remarks>
/// <para>
/// Each stage is the viewer's own code, not a re-implementation of it: the listing is
/// <see cref="FolderModel.Open"/>, the thumbnails come out of <see cref="ThumbnailLoader"/> and
/// <see cref="ThumbnailCache"/> exactly as the window drives them, and the full-size load is the decode the window does before it hands the
/// pixels to the toolkit. Only the toolkit's part — uploading to a native bitmap and painting — is
/// missing here; the viewer's own benchmark launch option measures that half.
/// </para>
/// <para>
/// "First screen" is the first <see cref="FirstScreen"/> thumbnails in listing order: a maximised
/// window of 96-pixel cells shows about that many, so it is what a person waits for before the
/// folder looks open.
/// </para>
/// </remarks>
internal static class StageBenchmark {

  internal const int FirstScreen = 60;

  internal const int ThumbnailEdge = 96;

  internal static string Run(DirectoryInfo folder, int fullDecodes) {
    var report = new StringBuilder();
    report.AppendLine($"Folder: {folder.FullName}");
    report.AppendLine($"Machine: {Environment.ProcessorCount} logical processors, {Environment.OSVersion}");

    // Warm the JIT and the registry so the first timed stage does not pay for start-up.
    FolderModel.ReadableExtensions.Count.ToString();

    var model = new FolderModel();
    var listing = Stopwatch.StartNew();
    model.Open(folder);
    listing.Stop();
    report.AppendLine($"Listing: {model.Files.Count} pictures in {listing.Elapsed.TotalMilliseconds:F0} ms");

    if (model.Files.Count == 0)
      return report.ToString();

    var cacheRoot = new DirectoryInfo(Path.Combine(folder.Parent?.FullName ?? folder.FullName, $"{folder.Name}.thumbnail-cache"));
    if (cacheRoot.Exists)
      cacheRoot.Delete(true);

    var cold = _FirstScreen(model.Files, new ThumbnailCache(cacheRoot));
    report.AppendLine($"Thumbnails, first screen ({Math.Min(FirstScreen, model.Files.Count)} cells), cold cache: {cold.TotalMilliseconds:F0} ms");
    // The cold run's decoders finish the file in hand after they are abandoned; left running, they
    // would take processors from the cached run and make it look slower than a window ever sees.
    Thread.Sleep(_SETTLE_MS);
    var cached = _FirstScreen(model.Files, new ThumbnailCache(cacheRoot));
    report.AppendLine($"Thumbnails, first screen ({Math.Min(FirstScreen, model.Files.Count)} cells), cached: {cached.TotalMilliseconds:F0} ms");
    var all = _WholeFolder(model.Files);
    report.AppendLine($"Thumbnails, whole folder ({model.Files.Count}) without a cache: {all.TotalMilliseconds:F0} ms");
    cacheRoot.Delete(true);

    report.AppendLine($"Thumbnail cost per file, single decoder, by extension, up to {_SAMPLES_PER_EXTENSION} files each (ms):");
    report.AppendLine("  ext      count     p50     p95     max   total");
    foreach (var group in _ThumbnailCostByExtension(model.Files).OrderByDescending(g => g.Value.Sum())) {
      var sorted = group.Value.OrderBy(v => v).ToArray();
      report.AppendLine($"  {group.Key,-7} {sorted.Length,6} {_Percentile(sorted, 50),7:F1} {_Percentile(sorted, 95),7:F1} {sorted[^1],7:F1} {sorted.Sum(),7:F0}");
    }

    report.AppendLine($"Full-size load, the window's decode path (first {fullDecodes} JPEGs, ms):");
    var full = _FullLoads(model.Files.Where(f => f.Extension.Equals(".jpg", StringComparison.OrdinalIgnoreCase)).Take(fullDecodes));
    if (full.Count > 0) {
      var sorted = full.OrderBy(v => v).ToArray();
      report.AppendLine($"  p50 {_Percentile(sorted, 50):F0}  p95 {_Percentile(sorted, 95):F0}  max {sorted[^1]:F0}");
    }

    return report.ToString();
  }

  /// <summary>How long until the first screen of cells is filled, the way the window asks for it.</summary>
  private static TimeSpan _FirstScreen(IReadOnlyList<FileInfo> files, ThumbnailCache cache) {
    var wanted = Math.Min(FirstScreen, files.Count);
    var arrived = 0;
    var done = new ManualResetEventSlim();
    var clock = Stopwatch.StartNew();

    using var loader = new ThumbnailLoader(ThumbnailEdge, batch => {
      foreach (var result in batch)
        if (result.Index < wanted && Interlocked.Increment(ref arrived) == wanted)
          done.Set();
    }, action => action(), cache);

    loader.Start(files);
    loader.SetVisible(0, wanted);
    done.Wait(TimeSpan.FromMinutes(10));
    return clock.Elapsed;
  }

  /// <summary>How long every thumbnail of the folder takes when nothing is cached and every one is handed over.</summary>
  private static TimeSpan _WholeFolder(IReadOnlyList<FileInfo> files) {
    var arrived = 0;
    var done = new ManualResetEventSlim();
    var clock = Stopwatch.StartNew();

    using var loader = new ThumbnailLoader(ThumbnailEdge, batch => {
      if (Interlocked.Add(ref arrived, batch.Count) >= files.Count)
        done.Set();
    }, action => action());

    loader.Start(files);
    done.Wait(TimeSpan.FromMinutes(30));
    return clock.Elapsed;
  }

  /// <summary>How many files of one extension are timed one by one; enough for a p95, few enough to finish.</summary>
  private const int _SETTLE_MS = 5000;
  private const int _SAMPLES_PER_EXTENSION = 40;

  private static Dictionary<string, List<double>> _ThumbnailCostByExtension(IReadOnlyList<FileInfo> files) {
    var costs = new ConcurrentDictionary<string, List<double>>(StringComparer.OrdinalIgnoreCase);
    var clock = new Stopwatch();
    var sampled = files.GroupBy(f => f.Extension.ToLowerInvariant()).SelectMany(g => g.Take(_SAMPLES_PER_EXTENSION));
    foreach (var file in sampled) {
      clock.Restart();
      try {
        ThumbnailDecoder.Decode(file, ThumbnailEdge);
      } catch {
        // A broken file costs what it costs to find out it is broken.
      }

      var elapsed = clock.Elapsed.TotalMilliseconds;
      costs.GetOrAdd(file.Extension.ToLowerInvariant(), _ => []).Add(elapsed);
    }

    return new(costs);
  }

  private static List<double> _FullLoads(IEnumerable<FileInfo> files) {
    var result = new List<double>();
    foreach (var file in files) {
      var clock = Stopwatch.StartNew();
      try {
        if (PictureLoader.Decode(file).Raw is { } raw)
          ImageBridge.ToArgb(raw);
      } catch {
        // A broken file costs what it costs to find out it is broken.
      }

      result.Add(clock.Elapsed.TotalMilliseconds);
    }

    return result;
  }

  private static double _Percentile(double[] sorted, int percent)
    => sorted.Length == 0 ? 0 : sorted[Math.Clamp((int)Math.Ceiling(percent / 100.0 * sorted.Length) - 1, 0, sorted.Length - 1)];
}
