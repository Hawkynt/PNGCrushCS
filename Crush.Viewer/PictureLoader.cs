using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using FileFormat.Core;
using FileFormat.Jpeg;
using Hawkynt.FileFormats.Images;

namespace Crush.Viewer;

/// <summary>A picture decoded for the canvas, with everything the window needs to show it.</summary>
/// <param name="File">The file it came from.</param>
/// <param name="Stamp">The file's length and write time when it was read, so a changed file misses.</param>
/// <param name="Format">The format the registry recognised, or <see cref="ImageFormat.Unknown"/> for a video.</param>
/// <param name="Entry">The registry entry, or <c>null</c> for a video.</param>
/// <param name="Raw">The decoded pixels, already turned upright; <c>null</c> when decoding failed.</param>
/// <param name="Video">The video the picture is the first frame of, or <c>null</c>.</param>
/// <param name="PageCount">How many pages or frames the file holds.</param>
/// <param name="IsPreview">Whether this is a stand-in (the embedded preview) for a decode still under way.</param>
/// <param name="Error">Why nothing could be decoded, or <c>null</c>.</param>
internal sealed record Picture(
  FileInfo File,
  (long Length, long Ticks) Stamp,
  ImageFormat Format,
  FormatEntry? Entry,
  RawImage? Raw,
  VideoDocument? Video,
  int PageCount,
  bool IsPreview,
  string? Error) {

  /// <summary>Whatever the window prepared for display off its own thread, owned by this picture.</summary>
  internal IDisposable? Prepared { get; set; }

  /// <summary>Where the time to make this picture went, for the benchmark.</summary>
  internal PictureTimings Timings { get; set; }

  /// <summary>Roughly what holding this picture costs in memory, decoded and prepared.</summary>
  internal long Bytes => this.Raw == null ? 1024 : this.Raw.PixelData.LongLength + 4L * this.Raw.Width * this.Raw.Height;
}

/// <summary>When a picture's decode started and how long each step took, in milliseconds.</summary>
/// <param name="Started">The <see cref="System.Diagnostics.Stopwatch"/> timestamp the decoder took the job at.</param>
/// <param name="Read">Milliseconds spent reading the file's bytes.</param>
/// <param name="Decode">Milliseconds spent decoding them into a picture.</param>
/// <param name="Upright">Milliseconds spent turning the picture the way its orientation tag says.</param>
/// <param name="Pages">Milliseconds spent gathering the file's further pages or frames.</param>
/// <param name="Prepare">Milliseconds spent preparing the picture for the window.</param>
internal readonly record struct PictureTimings(long Started, double Read, double Decode, double Upright, double Pages, double Prepare) {
  /// <summary>The timestamp the picture was ready to hand to the window.</summary>
  internal long Finished => this.Started + (long)((this.Read + this.Decode + this.Upright + this.Pages + this.Prepare) * System.Diagnostics.Stopwatch.Frequency / 1000);
}

/// <summary>Decodes full-size pictures ahead of the window, keeps the recent ones, and drops what is no longer wanted.</summary>
/// <remarks>
/// <para>
/// The window says what it wants with <see cref="Want"/>: the picture on screen and the ones a
/// person is likely to ask for next — the next two in the direction of travel and the one behind.
/// Decoders take the most wanted job not yet done; a job for a file that has dropped out of the
/// wanted list is discarded when its turn comes, which is how a change of direction cancels a
/// prefetch. A decode already under way is allowed to finish: its result goes into the cache, where
/// walking back finds it. The neighbours are only started once the picture on screen is decoded, so
/// a cold jump has the processors to itself.
/// </para>
/// <para>
/// A JPEG with an embedded EXIF preview also gets a preview job, decoded in a millisecond or two by
/// a decoder of its own, so a picture always appears at once — first soft, then sharp when the full
/// decode lands. The previews of the neighbours are decoded too, ahead of their full decodes. Holding
/// the arrow key therefore shows the pictures passed as at least their previews while the full
/// decoders are still busy with earlier ones, and the window never waits on a decode.
/// </para>
/// <para>
/// The <c>prepare</c> callback runs on the decoder too: it is the window's chance to turn the pixels
/// into whatever it draws, so that showing a prefetched picture costs the window nothing but the
/// swap. Finished pictures are handed to the window on its thread through <c>onLoaded</c>.
/// </para>
/// <para>
/// The cache is bounded by memory, not by count — a camera picture decoded and prepared costs well
/// over a hundred megabytes. Least recently used pictures are evicted (and their prepared images
/// disposed, on the window's thread) once the total passes the cap, but never one that is wanted.
/// </para>
/// </remarks>
internal sealed class PictureLoader : IDisposable {

  private readonly Func<RawImage, IDisposable?> _prepare;
  private readonly Action<Picture> _onLoaded;
  private readonly Action<Action> _toUiThread;
  private readonly long _capacity;
  private readonly object _gate = new();
  private readonly LinkedList<Picture> _recent = new();
  private readonly Dictionary<string, LinkedListNode<Picture>> _cached = new(StringComparer.Ordinal);
  private readonly Dictionary<string, Picture> _previews = new(StringComparer.Ordinal);
  /// <summary>The jobs under way: full decodes under <see cref="_Role.Prefetch"/> whichever decoder has them, stand-ins under their own role.</summary>
  private readonly HashSet<(string, _Role)> _inFlight = [];

  /// <summary>The files a reduced stand-in was tried for.</summary>
  private readonly HashSet<string> _reduced = new(StringComparer.Ordinal);

  /// <summary>The slot decoding each full-size picture under way.</summary>
  private readonly Dictionary<string, DecodeSlot> _decoding = new(StringComparer.Ordinal);
  private List<FileInfo> _wanted = [];
  private long _bytes;
  private bool _disposed;

  /// <param name="prepare">Turns decoded pixels into what the window draws; runs on a decoder thread.</param>
  /// <param name="onLoaded">Called on the window's thread with every picture (or preview) that finished.</param>
  /// <param name="toUiThread">Marshals a callback onto the window's thread.</param>
  /// <param name="capacityBytes">The memory the cache may hold; 0 for <see cref="MemoryBudget.PictureBytes"/>.</param>
  /// <param name="decoders">How many pictures may be decoded at once.</param>
  internal PictureLoader(
    Func<RawImage, IDisposable?> prepare,
    Action<Picture> onLoaded,
    Action<Action> toUiThread,
    long capacityBytes = 0,
    int decoders = 3) {
    this._prepare = prepare;
    this._onLoaded = onLoaded;
    this._toUiThread = toUiThread;
    this._capacity = capacityBytes > 0 ? capacityBytes : MemoryBudget.PictureBytes();

    new Thread(() => this._Run(_Role.Preview)) { IsBackground = true, Name = "Preview decoder" }.Start();
    new Thread(() => this._Run(_Role.Reduced)) { IsBackground = true, Name = "Reduced preview decoder" }.Start();
    for (var i = 0; i < _FOREGROUND_DECODERS; ++i)
      new Thread(() => this._Run(_Role.Foreground)) { IsBackground = true, Name = $"Picture decoder {i + 1}" }.Start();
    for (var i = 0; i < Math.Max(1, decoders); ++i)
      new Thread(() => this._Run(_Role.Prefetch)) { IsBackground = true, Name = $"Prefetch decoder {i + 1}" }.Start();
  }

  /// <summary>What a decoder thread works on.</summary>
  private enum _Role {
    /// <summary>The embedded previews, of the picture on screen and the neighbours.</summary>
    Preview,
    /// <summary>A reduced decode of the picture on screen when it has no embedded preview; on a thread of its own, so it does not hold up the neighbours' previews.</summary>
    Reduced,
    /// <summary>The picture on screen, and nothing else.</summary>
    Foreground,
    /// <summary>The neighbours, once the picture on screen is done, at a lower priority.</summary>
    Prefetch,
  }

  /// <summary>Decoders kept for the picture on screen: two, so a jump while one is still busy with the last picture finds the other free.</summary>
  private const int _FOREGROUND_DECODERS = 2;

  /// <summary>Whether the picture on screen is still being decoded or waiting to be.</summary>
  /// <remarks>Read by the thumbnail decoders, which start nothing while it is.</remarks>
  internal bool IsForegroundPending {
    get {
      lock (this._gate)
        return this._wanted.Count > 0 && !this._IsDone(this._wanted[0]);
    }
  }

  /// <summary>The memory the cache may hold.</summary>
  internal long Capacity => this._capacity;

  /// <summary>What the largest picture decoded so far costs, for deciding how many neighbours fit beside it.</summary>
  internal long LargestPicture { get; private set; }

  /// <summary>Whether nothing wanted is still being decoded or waiting to be.</summary>
  /// <remarks>Read by the thumbnail decoders, which stand back from background work while this is false.</remarks>
  internal bool IsIdle {
    get {
      lock (this._gate) {
        if (this._inFlight.Count > 0)
          return false;

        foreach (var file in this._wanted)
          if (!this._cached.ContainsKey(file.FullName))
            return false;

        return true;
      }
    }
  }

  /// <summary>The finished full decode of a file, when the cache has one for it as it is now.</summary>
  internal Picture? TryGet(FileInfo file) {
    lock (this._gate) {
      if (!this._cached.TryGetValue(file.FullName, out var node) || node.Value.Stamp != _Stamp(file))
        return null;

      this._recent.Remove(node);
      this._recent.AddFirst(node);
      return node.Value;
    }
  }

  /// <summary>The preview of a file, when one was decoded.</summary>
  internal Picture? TryGetPreview(FileInfo file) {
    lock (this._gate)
      return this._previews.TryGetValue(file.FullName, out var preview) && preview.Raw != null && preview.Stamp == _Stamp(file) ? preview : null;
  }

  /// <summary>Says what is wanted now: the picture on screen first, then the ones to prepare, most likely first.</summary>
  internal void Want(FileInfo current, IReadOnlyList<FileInfo> next) {
    lock (this._gate) {
      var wanted = new List<FileInfo>(next.Count + 1) { current };
      wanted.AddRange(next);
      this._wanted = wanted;

      // A neighbour being prefetched that has just become the picture on screen is now what somebody
      // waits for: its decoder gets the priority back that lets the decode spread over the processors.
      if (this._decoding.TryGetValue(current.FullName, out var decoder))
        decoder.Priority = ThreadPriority.Normal;

      Monitor.PulseAll(this._gate);
    }
  }

  /// <summary>Drops every cached picture, for a folder that changed under the window.</summary>
  internal void Clear() {
    List<Picture> dropped;
    lock (this._gate) {
      dropped = [.. this._recent];
      this._recent.Clear();
      this._cached.Clear();
      this._previews.Clear();
      this._reduced.Clear();
      this._bytes = 0;
    }

    foreach (var picture in dropped)
      picture.Prepared?.Dispose();
  }

  /// <summary>How long a full-size picture may take to decode before it is given up as broken.</summary>
  internal static readonly TimeSpan PictureLimit = TimeSpan.FromSeconds(60);

  /// <summary>How long a preview may take to decode before it is given up.</summary>
  internal static readonly TimeSpan PreviewLimit = TimeSpan.FromSeconds(15);

  private void _Run(_Role role) {
    var preview = role is _Role.Preview or _Role.Reduced;
    var reduce = role == _Role.Reduced;
    var limit = preview ? PreviewLimit : PictureLimit;
    using var slot = new DecodeSlot(Thread.CurrentThread.Name ?? "Picture decoder", background: false);
    while (this._Take(role, slot, out var file)) {
      Picture picture;
      var started = System.Diagnostics.Stopwatch.GetTimestamp();
      try {
        picture = slot.Run(() => preview ? _DecodePreview(file, reduce) ?? (_Failed(file, null) with { IsPreview = true }) : Decode(file), limit);
        var prepareFrom = System.Diagnostics.Stopwatch.GetTimestamp();
        if (picture.Raw != null)
          picture.Prepared = this._prepare(picture.Raw);

        picture.Timings = picture.Timings with {
          Started = started,
          Decode = preview ? System.Diagnostics.Stopwatch.GetElapsedTime(started, prepareFrom).TotalMilliseconds : picture.Timings.Decode,
          Prepare = System.Diagnostics.Stopwatch.GetElapsedTime(prepareFrom).TotalMilliseconds,
        };
      } catch (Exception ex) {
        picture = _Failed(file, ex.Message);
      }

      lock (this._gate) {
        this._inFlight.Remove((file.FullName, role == _Role.Foreground ? _Role.Prefetch : role));
        if (!preview)
          this._decoding.Remove(file.FullName);
        if (this._disposed) {
          picture.Prepared?.Dispose();
          return;
        }

        if (reduce)
          this._reduced.Add(file.FullName);

        // A preview found missing is remembered, but never in place of one that was found.
        if (preview && (picture.Raw != null || !this._previews.ContainsKey(file.FullName)))
          this._previews[file.FullName] = picture;
        else if (!preview)
          this._Store(picture);

        Monitor.PulseAll(this._gate);
      }

      // A preview that could not be had is remembered, so it is not tried again, but not shown.
      if (preview && picture.Raw == null)
        continue;

      try {
        this._toUiThread(() => {
          this._onLoaded(picture);
          _ = this._Evict();
        });
      } catch (Exception) {
        // The window has gone; nothing is left to hand the picture to.
        return;
      }
    }
  }

  /// <summary>Waits for the most wanted job of its kind not yet done; false once disposed.</summary>
  /// <param name="role">What the calling decoder works on.</param>
  /// <param name="slot">Where the calling decoder runs its decodes.</param>
  /// <param name="file">The file to decode.</param>
  private bool _Take(_Role role, DecodeSlot slot, out FileInfo file) {
    lock (this._gate)
      while (true) {
        if (this._disposed) {
          file = null!;
          return false;
        }

        for (var i = 0; i < this._wanted.Count; ++i) {
          var candidate = this._wanted[i];
          var key = candidate.FullName;
          if (role == _Role.Preview) {
            if (this._previews.ContainsKey(key) || this._inFlight.Contains((key, role)) || this._IsDone(candidate) || !_MayHavePreview(candidate))
              continue;

            this._inFlight.Add((key, role));
            file = candidate;
            return true;
          }

          if (role == _Role.Reduced) {
            if (i > 0)
              break;

            if (this._reduced.Contains(key) || this._previews.TryGetValue(key, out var had) && had.Raw != null
                || this._inFlight.Contains((key, role)) || this._IsDone(candidate) || !_MayHavePreview(candidate))
              continue;

            this._inFlight.Add((key, role));
            file = candidate;
            return true;
          }

          // The picture on screen has decoders of its own; the others leave it to them.
          if ((role == _Role.Foreground) != (i == 0))
            continue;

          if (this._inFlight.Contains((key, _Role.Prefetch)))
            continue;

          // The neighbours wait until the picture on screen is decoded: started together, they
          // would take processors and memory bandwidth from the one decode somebody is waiting for.
          if (i > 0 && !this._IsDone(this._wanted[0]))
            break;

          if (this._IsDone(candidate))
            continue;

          this._inFlight.Add((key, _Role.Prefetch));
          this._decoding[key] = slot;

          // A prefetch is background work: below normal priority the decoder keeps it to this thread
          // rather than spreading it over the pool. Want raises it again if the picture is asked for.
          slot.Priority = role == _Role.Foreground ? ThreadPriority.Normal : ThreadPriority.BelowNormal;
          file = candidate;
          return true;
        }

        Monitor.Wait(this._gate);
      }
  }

  /// <summary>Whether the full-size picture for this file is in the cache, failed or not; called under the lock.</summary>
  private bool _IsDone(FileInfo file)
    => this._cached.TryGetValue(file.FullName, out var node) && node.Value.Stamp == _Stamp(file);

  private void _Store(Picture picture) {
    var key = picture.File.FullName;
    if (this._cached.Remove(key, out var old)) {
      this._recent.Remove(old);
      this._bytes -= old.Value.Bytes;
    }

    this._cached[key] = this._recent.AddFirst(picture);
    this._bytes += picture.Bytes;
    this.LargestPicture = Math.Max(this.LargestPicture, picture.Bytes);
    this._previews.Remove(key);
  }

  /// <summary>Drops every picture and preview that is not wanted right now; on the window's thread.</summary>
  /// <returns>Roughly how many bytes were let go of.</returns>
  /// <remarks>For memory pressure, a minimised window or a long idle spell: what was dropped is decoded again when asked for.</remarks>
  internal long Trim() => this._Evict(0, keepPreviews: 0);

  /// <summary>Drops least recently used pictures past the cap; on the window's thread, which owns what was prepared.</summary>
  private long _Evict() => this._Evict(this._capacity, keepPreviews: 256);

  private long _Evict(long limit, int keepPreviews) {
    var dropped = new List<Picture>();
    long freed = 0;
    lock (this._gate) {
      var wanted = new HashSet<string>(StringComparer.Ordinal);
      foreach (var file in this._wanted)
        wanted.Add(file.FullName);

      var node = this._recent.Last;
      while (this._bytes > limit && node != null) {
        var previous = node.Previous;
        if (!wanted.Contains(node.Value.File.FullName)) {
          this._recent.Remove(node);
          this._cached.Remove(node.Value.File.FullName);
          this._bytes -= node.Value.Bytes;
          freed += node.Value.Bytes;
          dropped.Add(node.Value);
        }

        node = previous;
      }

      if (this._reduced.Count > 4096)
        this._reduced.Clear();

      // Previews are tiny, but a long walk leaves one per picture passed.
      if (this._previews.Count > keepPreviews)
        foreach (var key in new List<string>(this._previews.Keys))
          if (!wanted.Contains(key) && this._previews.Remove(key, out var preview)) {
            freed += preview.Bytes;
            dropped.Add(preview);
          }
    }

    foreach (var picture in dropped)
      picture.Prepared?.Dispose();

    return freed;
  }

  // ============================================================================================
  // Decoding
  // ============================================================================================

  /// <summary>The window's full decode, off its thread: the registry first, a video's first frame second.</summary>
  /// <remarks>
  /// The same order the window used to follow on its own thread. A JPEG is the one case decoded
  /// from bytes read here rather than through <see cref="FormatRegistry.Read(FileInfo)"/>: its EXIF
  /// orientation has to be read from the same bytes anyway, and reading a ten-megabyte file twice
  /// is a cost the window would otherwise pay on every picture.
  /// </remarks>
  internal static Picture Decode(FileInfo file) {
    var clock = System.Diagnostics.Stopwatch.StartNew();
    double Lap() {
      var lap = clock.Elapsed.TotalMilliseconds;
      clock.Restart();
      return lap;
    }

    var stamp = _Stamp(file);
    var format = FormatRegistry.DetectFromFile(file);
    var entry = FormatRegistry.GetEntry(format);

    if (ThumbnailDecoder.TooLarge(file))
      return new(file, stamp, format, entry, null, null, 1, false, $"it states more than {ThumbnailDecoder.MaxPixels:N0} pixels, more than there is memory to decode");

    RawImage? raw = null;
    var orientation = 1;
    var read = 0.0;
    if (format == ImageFormat.Jpeg && entry != null) {
      var bytes = File.ReadAllBytes(file.FullName);
      orientation = ExifPeek.Read(bytes).Orientation;
      read = Lap();
      raw = _DecodeJpeg(bytes) is { HasEnoughPixelData: true } decoded ? decoded : null;
    }

    raw ??= FormatRegistry.Read(file);
    VideoDocument? video = null;
    if (raw == null) {
      video = VideoService.Open(file);
      raw = video?.Frame(0);
      if (raw == null)
        return new(file, stamp, format, entry, null, null, 1, false, $"no registered reader could decode it ({format})");

      format = ImageFormat.Unknown;
      entry = null;
    }

    var decode = Lap();
    var upright = Upright.Apply(raw, orientation);
    var turned = Lap();
    var pages = PageService.PageCount(file, entry);
    return new(file, stamp, format, entry, upright, video, pages, false, null) {
      Timings = new(0, read, decode, turned, Lap(), 0),
    };
  }

  /// <summary>What the registry's JPEG entry decodes, without copying the pixels once more; <c>null</c> where it cannot be decoded.</summary>
  /// <remarks>
  /// The registry's decode is the reader followed by <see cref="JpegFile.ToRawImage"/>, which copies
  /// the pixels so the picture it returns does not share them with the file it was given — seventy
  /// megabytes for a camera picture, and tens of milliseconds, for a file nobody else holds. Here the
  /// decoder's buffer becomes the picture's; the metadata is taken from the same conversion run on
  /// the file without its pixels, so it is the registry's to the letter.
  /// </remarks>
  private static RawImage? _DecodeJpeg(byte[] bytes) {
    try {
      var jpeg = JpegReader.FromBytes(bytes);
      if (jpeg.IsGrayscale || jpeg.RgbPixelData is not { } pixels)
        return JpegFile.ToRawImage(jpeg);

      return new() {
        Width = jpeg.Width,
        Height = jpeg.Height,
        Format = PixelFormat.Rgb24,
        PixelData = pixels,
        Metadata = JpegFile.ToRawImage(jpeg with { RgbPixelData = [] }).Metadata,
      };
    } catch (Exception ex) when (ex is not OutOfMemoryException) {
      return null;
    }
  }

  /// <summary>A stand-in for the full decode, turned upright, or <c>null</c> when there is none to be had quickly.</summary>
  /// <param name="file">The JPEG.</param>
  /// <param name="reduce">Whether a picture without an embedded preview may be decoded at a reduced size instead.</param>
  /// <remarks>
  /// The embedded EXIF preview is first choice: it decodes in a millisecond or two. A picture without
  /// one — anything not straight from a camera — is decoded at an eighth or a quarter of its size, the
  /// reduction done in the inverse DCT. A progressive file at an eighth needs only its DC scans and
  /// comes up in a fraction of the time its full decode takes; a sequential one has to be read
  /// through either way, but skips most of the transform, the upsampling and the conversion, and
  /// what comes out is small enough to hand to the window at once.
  /// </remarks>
  private static Picture? _DecodePreview(FileInfo file, bool reduce) {
    var stamp = _Stamp(file);
    byte[] prefix;
    using (var stream = file.OpenRead()) {
      prefix = new byte[(int)Math.Min(64 * 1024 + 4, stream.Length)];
      prefix = prefix.AsSpan(0, stream.ReadAtLeast(prefix, prefix.Length, throwOnEndOfStream: false)).ToArray();
    }

    var exif = ExifPeek.Read(prefix);
    RawImage raw;
    if (exif.HasPreview)
      raw = JpegFile.ToRawImage(JpegReader.FromSpan(exif.Preview(prefix)));
    else if (reduce && _ReducedScale(prefix) is var scale and > 1)
      raw = JpegFile.ToRawImage(JpegReader.FromSpan(File.ReadAllBytes(file.FullName), scale));
    else
      return null;

    raw = Upright.Apply(raw, exif.Orientation);
    return new(file, stamp, ImageFormat.Jpeg, FormatRegistry.GetEntry(ImageFormat.Jpeg), raw, null, 1, true, null);
  }

  /// <summary>Pictures whose longer side is below this decode in full fast enough to need no stand-in.</summary>
  private const int _REDUCE_FROM = 2048;

  /// <summary>The reduction a stand-in is decoded at, or 1 for none, from the frame header in the file's first bytes.</summary>
  /// <remarks>
  /// An eighth for a progressive file, whose DC scans are all an eighth needs; a quarter for a
  /// sequential one, which costs hardly more than an eighth once the whole stream has to be read anyway,
  /// unless that still leaves more than a screen's width.
  /// </remarks>
  private static int _ReducedScale(ReadOnlySpan<byte> jpeg) {
    var at = 2;
    while (at + 9 < jpeg.Length) {
      if (jpeg[at] != 0xFF)
        return 1;

      var marker = jpeg[at + 1];
      if (marker == 0xFF) {
        ++at;
        continue;
      }

      var length = (jpeg[at + 2] << 8) | jpeg[at + 3];
      if (marker is >= 0xC0 and <= 0xCF and not 0xC4 and not 0xC8 and not 0xCC) {
        var height = (jpeg[at + 5] << 8) | jpeg[at + 6];
        var width = (jpeg[at + 7] << 8) | jpeg[at + 8];
        var longer = Math.Max(width, height);
        if (longer < _REDUCE_FROM)
          return 1;

        return marker == 0xC2 || longer / 4 > 2 * _REDUCE_FROM ? 8 : 4;
      }

      if (marker == 0xDA)
        return 1;

      at += 2 + length;
    }

    return 1;
  }

  private static Picture _Failed(FileInfo file, string? message)
    => new(file, _Stamp(file), ImageFormat.Unknown, null, null, null, 1, false, message ?? "it could not be decoded");

  private static bool _MayHavePreview(FileInfo file)
    => file.Extension.Equals(".jpg", StringComparison.OrdinalIgnoreCase)
       || file.Extension.Equals(".jpeg", StringComparison.OrdinalIgnoreCase)
       || file.Extension.Equals(".jpe", StringComparison.OrdinalIgnoreCase);

  /// <remarks>A fresh <see cref="FileInfo"/>: the listed one is shared with the window's thread and caches what it read.</remarks>
  private static (long, long) _Stamp(FileInfo file) {
    var fresh = new FileInfo(file.FullName);
    return fresh.Exists ? (fresh.Length, fresh.LastWriteTimeUtc.Ticks) : (-1, 0);
  }

  public void Dispose() {
    lock (this._gate) {
      this._disposed = true;
      Monitor.PulseAll(this._gate);
    }

    this.Clear();
  }
}
