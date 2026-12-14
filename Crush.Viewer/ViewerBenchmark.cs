using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Hawkynt.NativeForms;

namespace Crush.Viewer;

/// <summary>Drives the real window through a folder the way a person would, and times what they would feel.</summary>
/// <remarks>
/// <para>
/// The stages a window does not need — listing, decoding, scaling — are timed by the benchmark tool
/// beside the viewer. What only the window can tell is what reaches the screen and when: how long
/// before the first screen of thumbnails is filled in, whether scrolling keeps up, how long the next
/// picture takes to appear, and whether the window freezes on the way. So this runs inside the
/// application, on its own thread, against the toolkit backend the platform picked.
/// </para>
/// <para>
/// Freezing is measured by a heartbeat: a timer on the window's thread asks to be woken every few
/// milliseconds and records how late each wake-up was. A gap is time the thread spent on something
/// else — decoding, uploading, painting — during which a click or a key would have gone unanswered,
/// and a gap over 50 ms is a frame a person sees dropped.
/// </para>
/// </remarks>
internal sealed class ViewerBenchmark {

  private const int _HEARTBEAT_MS = 4;
  private const int _STALL_MS = 50;
  private const int _SCROLL_STEPS = 40;
  private const int _SCROLL_INTERVAL_MS = 120;
  private const int _HELD_KEY_STEPS = 60;
  private const int _KEY_REPEAT_MS = 33;
  private const int _PREFETCH_STEPS = 12;
  private const int _COLD_JUMPS = 12;
  private const int _ZOOM_STEPS = 12;
  private const int _PAGE_STEPS = 30;
  private const int _PAGE_CANDIDATES = 40;

  private readonly ViewerShell _shell;
  private readonly DirectoryInfo _folder;
  private readonly StringBuilder _report = new();
  private readonly Timer _heartbeat = new() { Interval = _HEARTBEAT_MS };
  private readonly Stopwatch _clock = Stopwatch.StartNew();
  private readonly List<double> _gaps = [];
  private double _lastBeat;

  private ViewerBenchmark(ViewerShell shell, DirectoryInfo folder) {
    this._shell = shell;
    this._folder = folder;
    this._heartbeat.Tick += (_, _) => {
      var now = this._clock.Elapsed.TotalMilliseconds;
      this._gaps.Add(now - this._lastBeat);
      this._lastBeat = now;
    };
  }

  /// <summary>Runs the scenario once the window is up and reports through <paramref name="done"/>.</summary>
  internal static void Attach(ViewerShell shell, DirectoryInfo folder, Action<string> done) {
    var benchmark = new ViewerBenchmark(shell, folder);
    shell.Load += async (_, _) => {
      string report;
      try {
        report = await benchmark._Run();
      } catch (Exception ex) {
        report = benchmark._report + $"Benchmark aborted: {ex}";
      }

      done(report);
    };
  }

  private async Task<string> _Run() {
    this._Line($"Folder: {this._folder.FullName}");
    this._Line($"Machine: {Environment.ProcessorCount} logical processors, {Environment.OSVersion}");
    await Task.Delay(500);

    await this._Thumbnails();
    await this._FullView();
    await this._Zoom();
    await this._Pages();
    this._heartbeat.Stop();
    var fullBlocking = GC.GetGCMemoryInfo(GCKind.FullBlocking);
    this._Line($"Memory: peak working set {Process.GetCurrentProcess().PeakWorkingSet64 >> 20} MB; GC paused {GC.GetTotalPauseDuration().TotalMilliseconds:F0} ms in all, {GC.CollectionCount(2)} full collections, the last blocking one {(fullBlocking.Index == 0 ? 0 : fullBlocking.PauseDurations[0].TotalMilliseconds):F0} ms");
    return this._report.ToString();
  }

  // ============================================================================================
  // Thumbnails
  // ============================================================================================

  private async Task _Thumbnails() {
    this._shell.ShowThumbnailsOnly(true);
    await Task.Delay(300);

    this._StartHeartbeat();
    var listed = false;
    this._shell.FolderListed += () => listed = true;
    var start = this._Now;
    this._shell.OpenFolder(this._folder, null);
    var opened = this._Now - start;
    await this._Until(() => listed, TimeSpan.FromMinutes(5));
    this._Line($"Open folder: {this._shell.FolderCount} pictures listed after {this._Now - start:F0} ms; the call held the window for {opened:F0} ms");

    var firstScreen = await this._UntilScreenFilled(TimeSpan.FromMinutes(5)) - start;
    var (first, count) = this._shell.VisibleThumbnails;
    this._Line($"Thumbnails, first screen ({count} cells from {first}): filled {firstScreen:F0} ms after the folder was asked for");
    this._ReportStalls("  while filling the first screen");

    // Scrolling: one screen further every so often, the way a person pages through, without waiting
    // for the screen to fill. Each step records how much of what is on screen already has a picture.
    this._StartHeartbeat();
    var filled = new List<double>();
    for (var step = 0; step < _SCROLL_STEPS; ++step) {
      var (top, visible) = this._shell.VisibleThumbnails;
      var next = Math.Min(this._shell.FolderCount - 1, top + visible * 2 - 1);
      this._shell.ScrollThumbnailsTo(next);
      await Task.Delay(_SCROLL_INTERVAL_MS);
      filled.Add(this._FilledShare());
    }

    var stopped = this._Now;
    var settle = await this._UntilScreenFilled(TimeSpan.FromMinutes(5)) - stopped;
    this._Line($"Thumbnails, paging down {_SCROLL_STEPS} screens every {_SCROLL_INTERVAL_MS} ms: on-screen cells filled {filled.Average() * 100:F0}% on average ({filled.Min() * 100:F0}% worst); screen complete {settle:F0} ms after scrolling stopped");
    this._ReportStalls("  while scrolling");
    this._shell.ShowThumbnailsOnly(false);
  }

  private double _FilledShare() {
    var (first, count) = this._shell.VisibleThumbnails;
    if (count == 0)
      return 1;

    var have = 0;
    for (var i = first; i < first + count; ++i)
      if (this._shell.HasThumbnail(i))
        ++have;

    return have / (double)count;
  }

  private async Task<double> _UntilScreenFilled(TimeSpan limit) {
    var deadline = this._Now + limit.TotalMilliseconds;
    while (this._FilledShare() < 1 && this._Now < deadline)
      await Task.Delay(2);

    return this._Now;
  }

  // ============================================================================================
  // Full view
  // ============================================================================================

  private async Task _FullView() {
    await Task.Delay(300);
    var shown = -1;
    var shownAt = 0.0;
    var appeared = -1;
    var appearedAt = 0.0;
    this._shell.PictureShown += index => {
      shown = index;
      shownAt = this._Now;
      if (appeared != index) {
        appeared = index;
        appearedAt = shownAt;
      }
    };
    this._shell.PreviewShown += index => {
      if (appeared != index) {
        appeared = index;
        appearedAt = this._Now;
      }
    };

    // Cold: a jump to a picture nobody asked for before, which nothing can have prepared.
    var jpegs = Enumerable.Range(0, this._shell.FolderCount)
      .Where(i => this._shell.FileAt(i).Extension.Equals(".jpg", StringComparison.OrdinalIgnoreCase) && this._shell.FileAt(i).Length > 1 << 20)
      .ToArray();
    var cold = new List<double>();
    var coldFirst = new List<double>();
    for (var j = 0; j < Math.Min(_COLD_JUMPS, jpegs.Length); ++j) {
      var index = jpegs[jpegs.Length * (2 * j + 1) / (2 * _COLD_JUMPS)];
      var asked = this._Now;
      var askedAt = Stopwatch.GetTimestamp();
      this._shell.ShowIndex(index);
      await this._Until(() => shown == index, TimeSpan.FromMinutes(1));
      cold.Add(shownAt - asked);
      coldFirst.Add(appearedAt - asked);
      this._Line($"Cold jump to {this._shell.FileAt(index).Name} ({this._shell.ShownDimensions}): something on screen after {appearedAt - asked:F0} ms, the picture itself after {shownAt - asked:F0} ms; load {_LoadAverage()}");
      if (this._shell.PreviewOnScreen is { } stand && stand.File.FullName == this._shell.FileAt(index).FullName)
        this._Line($"  preview: {_Stages(stand.Timings, askedAt)}");
      if (this._shell.PictureOnScreen is { } full && full.File.FullName == this._shell.FileAt(index).FullName)
        this._Line($"  picture: {_Stages(full.Timings, askedAt)}, handed over {Stopwatch.GetElapsedTime(full.Timings.Finished).TotalMilliseconds - (this._Now - shownAt):F0} ms after it was ready");
      await Task.Delay(1500);
    }

    if (cold.Count > 0)
      this._Line($"Cold jump: picture p50 {_Percentile(cold, 50):F0} ms, max {cold.Max():F0} ms; first appearance p50 {_Percentile(coldFirst, 50):F0} ms, max {coldFirst.Max():F0} ms");

    // Prefetched: a step to the next picture after a pause long enough to have prepared it.
    var stepped = new List<double>();
    var startAt = jpegs.Length > 0 ? jpegs[0] : 0;
    this._shell.ShowIndex(startAt);
    await this._Until(() => shown == startAt, TimeSpan.FromMinutes(1));
    this._StartHeartbeat();
    for (var step = 0; step < _PREFETCH_STEPS; ++step) {
      await Task.Delay(1500);
      var target = this._shell.CurrentIndex + 1;
      if (target >= this._shell.FolderCount)
        break;

      var asked = this._Now;
      this._shell.Walk(1);
      await this._Until(() => shown == target, TimeSpan.FromMinutes(1));
      stepped.Add(shownAt - asked);
    }

    if (stepped.Count > 0)
      this._Line($"Next picture after a pause ({stepped.Count} steps): p50 {_Percentile(stepped, 50):F0} ms, p95 {_Percentile(stepped, 95):F0} ms, max {stepped.Max():F0} ms");
    this._ReportStalls("  while stepping, painting included");

    // Held arrow key: steps arrive at the key-repeat rate whether or not the window kept up. A
    // window that blocks while it loads receives them late and in a burst, which is what this
    // reproduces by catching up on every step whose time has passed.
    await Task.Delay(1500);
    var first = this._shell.CurrentIndex;
    var last = Math.Min(this._shell.FolderCount - 1, first + _HELD_KEY_STEPS);
    var distinct = new HashSet<int>();
    var previews = new HashSet<int>();
    this._shell.PictureShown += index => distinct.Add(index);
    this._shell.PreviewShown += index => previews.Add(index);
    this._StartHeartbeat();
    var pressed = this._Now;
    var sent = 0;
    while (sent < last - first) {
      var due = (int)((this._Now - pressed) / _KEY_REPEAT_MS) + 1;
      while (sent < Math.Min(due, last - first)) {
        this._shell.Walk(1);
        ++sent;
      }

      await Task.Delay(1);
    }

    var released = this._Now;
    await this._Until(() => shown == last, TimeSpan.FromMinutes(5));
    var keyTime = (last - first) * _KEY_REPEAT_MS;
    this._Line($"Held arrow key, {last - first} steps at {1000 / _KEY_REPEAT_MS}/s ({keyTime} ms of key repeat): last picture shown {shownAt - pressed:F0} ms after the first press, {shownAt - released:F0} ms after the last; {distinct.Count} pictures and {previews.Count} previews reached the screen on the way");
    this._ReportStalls("  while the key was held");
  }

  /// <summary>Zooming the picture on screen in and out a step at a time, at the key-repeat rate.</summary>
  private async Task _Zoom() {
    await Task.Delay(1500);
    var calls = new List<double>();
    this._StartHeartbeat();
    for (var step = 0; step < 2 * _ZOOM_STEPS; ++step) {
      var asked = this._Now;
      this._shell.ZoomBy(step < _ZOOM_STEPS ? 1.25 : 0.8);
      calls.Add(this._Now - asked);
      await Task.Delay(_KEY_REPEAT_MS);
    }

    this._Line($"Zoom, {_ZOOM_STEPS} steps in and {_ZOOM_STEPS} out on {this._shell.ShownDimensions}: call p50 {_Percentile(calls, 50):F0} ms, max {calls.Max():F0} ms");
    this._ReportStalls("  while zooming");
  }

  /// <summary>Turning the pages of the first multi-page file of each kind in the folder, at the key-repeat rate.</summary>
  private async Task _Pages() {
    var shown = -1;
    this._shell.PictureShown += index => shown = index;
    foreach (var extensions in (string[][])[[".gif"], [".tif", ".tiff"], [".webp", ".png"]]) {
      var candidates = Enumerable.Range(0, this._shell.FolderCount)
        .Where(i => extensions.Contains(this._shell.FileAt(i).Extension.ToLowerInvariant()))
        .Take(_PAGE_CANDIDATES);
      foreach (var index in candidates) {
        this._shell.ShowIndex(index);
        await this._Until(() => shown == index, TimeSpan.FromMinutes(1));
        if (this._shell.PageShown.Count < 2)
          continue;

        await Task.Delay(500);
        var calls = new List<double>();
        var turns = Math.Min(this._shell.PageShown.Count - 1, _PAGE_STEPS);
        this._StartHeartbeat();
        for (var turn = 0; turn < turns; ++turn) {
          var asked = this._Now;
          this._shell.GoPage(1);
          await this._Until(() => this._shell.PageShown.Page == turn + 1, TimeSpan.FromSeconds(30));
          calls.Add(this._Now - asked);
          await Task.Delay(_KEY_REPEAT_MS);
        }

        this._Line($"Pages of {this._shell.FileAt(index).Name} ({this._shell.ShownDimensions}, {this._shell.PageShown.Count} pages), {turns} turns: page shown p50 {_Percentile(calls, 50):F0} ms, max {calls.Max():F0} ms");
        this._ReportStalls("  while turning pages");
        break;
      }
    }
  }

  /// <summary>How long a picture waited for a decoder and what each step took, counted from when it was asked for.</summary>
  private static string _Stages(PictureTimings t, long askedAt)
    => $"waited {(t.Started - askedAt) * 1000.0 / Stopwatch.Frequency:F0} ms, read {t.Read:F0}, decode {t.Decode:F0}, upright {t.Upright:F0}, pages {t.Pages:F0}, native image {t.Prepare:F0} ms";

  /// <summary>The machine's one-minute load average, where the system reports one.</summary>
  private static string _LoadAverage() {
    try {
      return File.Exists("/proc/loadavg") ? File.ReadAllText("/proc/loadavg").Split(' ')[0] : "n/a";
    } catch (IOException) {
      return "n/a";
    }
  }

  private async Task _Until(Func<bool> condition, TimeSpan limit) {
    var deadline = this._Now + limit.TotalMilliseconds;
    while (!condition() && this._Now < deadline)
      await Task.Delay(1);
  }

  // ============================================================================================
  // Bookkeeping
  // ============================================================================================

  private double _Now => this._clock.Elapsed.TotalMilliseconds;

  private void _StartHeartbeat() {
    this._heartbeat.Stop();
    this._gaps.Clear();
    this._lastBeat = this._Now;
    this._heartbeat.Start();
  }

  private void _ReportStalls(string label) {
    if (this._gaps.Count == 0) {
      this._Line($"{label}: no heartbeat recorded");
      return;
    }

    var stalls = this._gaps.Count(g => g > _STALL_MS);
    var sorted = this._gaps.OrderBy(g => g).ToList();
    this._Line($"{label}: window thread longest gap {sorted[^1]:F0} ms, {stalls} gaps over {_STALL_MS} ms, p99 gap {_Percentile(sorted, 99):F0} ms");
  }

  private void _Line(string text) {
    this._report.AppendLine(text);
    Console.WriteLine(text);
  }

  private static double _Percentile(List<double> values, int percent) {
    var sorted = values.OrderBy(v => v).ToArray();
    return sorted[Math.Clamp((int)Math.Ceiling(percent / 100.0 * sorted.Length) - 1, 0, sorted.Length - 1)];
  }
}
