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

  /// <summary>Roughly what holding this picture costs in memory, decoded and prepared.</summary>
  internal long Bytes => this.Raw == null ? 1024 : this.Raw.PixelData.LongLength + 4L * this.Raw.Width * this.Raw.Height;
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
  private readonly HashSet<(string, bool)> _inFlight = [];
  private List<FileInfo> _wanted = [];
  private long _bytes;
  private bool _disposed;

  /// <param name="prepare">Turns decoded pixels into what the window draws; runs on a decoder thread.</param>
  /// <param name="onLoaded">Called on the window's thread with every picture (or preview) that finished.</param>
  /// <param name="toUiThread">Marshals a callback onto the window's thread.</param>
  /// <param name="capacityBytes">The memory the cache may hold; 0 for a quarter of what the process may use, at most 2 GiB.</param>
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
    this._capacity = capacityBytes > 0
      ? capacityBytes
      : Math.Clamp(GC.GetGCMemoryInfo().TotalAvailableMemoryBytes / 4, 512L << 20, 2L << 30);

    new Thread(() => this._Run(preview: true)) { IsBackground = true, Name = "Preview decoder" }.Start();
    for (var i = 0; i < Math.Max(1, decoders); ++i)
      new Thread(() => this._Run(preview: false)) { IsBackground = true, Name = $"Picture decoder {i + 1}" }.Start();
  }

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
      this._bytes = 0;
    }

    foreach (var picture in dropped)
      picture.Prepared?.Dispose();
  }

  private void _Run(bool preview) {
    while (this._Take(preview, out var file)) {
      Picture picture;
      try {
        picture = preview ? _DecodePreview(file) ?? (_Failed(file, null) with { IsPreview = true }) : Decode(file);
        if (picture.Raw != null)
          picture.Prepared = this._prepare(picture.Raw);
      } catch (Exception ex) {
        picture = _Failed(file, ex.Message);
      }

      lock (this._gate) {
        this._inFlight.Remove((file.FullName, preview));
        if (this._disposed) {
          picture.Prepared?.Dispose();
          return;
        }

        if (preview)
          this._previews[file.FullName] = picture;
        else
          this._Store(picture);

        Monitor.PulseAll(this._gate);
      }

      // A preview that could not be had is remembered, so it is not tried again, but not shown.
      if (preview && picture.Raw == null)
        continue;

      try {
        this._toUiThread(() => {
          this._onLoaded(picture);
          this._Evict();
        });
      } catch (Exception) {
        // The window has gone; nothing is left to hand the picture to.
        return;
      }
    }
  }

  /// <summary>Waits for the most wanted job of its kind not yet done; false once disposed.</summary>
  /// <param name="previews">Whether the caller is the preview decoder, which takes nothing else.</param>
  /// <param name="file">The file to decode.</param>
  private bool _Take(bool previews, out FileInfo file) {
    lock (this._gate)
      while (true) {
        if (this._disposed) {
          file = null!;
          return false;
        }

        for (var i = 0; i < this._wanted.Count; ++i) {
          var candidate = this._wanted[i];
          var key = candidate.FullName;
          if (previews) {
            if (this._previews.ContainsKey(key) || this._inFlight.Contains((key, true)) || this._IsDone(candidate) || !_MayHavePreview(candidate))
              continue;

            this._inFlight.Add((key, true));
            file = candidate;
            return true;
          }

          if (this._inFlight.Contains((key, false)))
            continue;

          // The neighbours wait until the picture on screen is decoded: started together, they
          // would take processors and memory bandwidth from the one decode somebody is waiting for.
          if (i > 0 && !this._IsDone(this._wanted[0]))
            break;

          if (this._IsDone(candidate))
            continue;

          this._inFlight.Add((key, false));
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
    this._previews.Remove(key);
  }

  /// <summary>Drops least recently used pictures past the cap; on the window's thread, which owns what was prepared.</summary>
  private void _Evict() {
    var dropped = new List<Picture>();
    lock (this._gate) {
      var wanted = new HashSet<string>(StringComparer.Ordinal);
      foreach (var file in this._wanted)
        wanted.Add(file.FullName);

      var node = this._recent.Last;
      while (this._bytes > this._capacity && node != null) {
        var previous = node.Previous;
        if (!wanted.Contains(node.Value.File.FullName)) {
          this._recent.Remove(node);
          this._cached.Remove(node.Value.File.FullName);
          this._bytes -= node.Value.Bytes;
          dropped.Add(node.Value);
        }

        node = previous;
      }

      // Previews are tiny, but a long walk leaves one per picture passed.
      if (this._previews.Count > 256)
        foreach (var key in new List<string>(this._previews.Keys))
          if (!wanted.Contains(key) && this._previews.Remove(key, out var preview))
            dropped.Add(preview);
    }

    foreach (var picture in dropped)
      picture.Prepared?.Dispose();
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
    var stamp = _Stamp(file);
    var format = FormatRegistry.DetectFromFile(file);
    var entry = FormatRegistry.GetEntry(format);

    RawImage? raw = null;
    var orientation = 1;
    if (format == ImageFormat.Jpeg && entry != null) {
      var bytes = File.ReadAllBytes(file.FullName);
      orientation = ExifPeek.Read(bytes).Orientation;
      raw = entry.LoadRawImageFromBytes(bytes) is { HasEnoughPixelData: true } decoded ? decoded : null;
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

    return new(file, stamp, format, entry, Upright.Apply(raw, orientation), video, PageService.PageCount(file, entry), false, null);
  }

  /// <summary>The embedded EXIF preview, turned upright, or <c>null</c> when there is none.</summary>
  private static Picture? _DecodePreview(FileInfo file) {
    var stamp = _Stamp(file);
    byte[] prefix;
    using (var stream = file.OpenRead()) {
      prefix = new byte[(int)Math.Min(64 * 1024 + 4, stream.Length)];
      prefix = prefix.AsSpan(0, stream.ReadAtLeast(prefix, prefix.Length, throwOnEndOfStream: false)).ToArray();
    }

    var exif = ExifPeek.Read(prefix);
    if (!exif.HasPreview)
      return null;

    var raw = Upright.Apply(JpegFile.ToRawImage(JpegReader.FromSpan(exif.Preview(prefix))), exif.Orientation);
    return new(file, stamp, ImageFormat.Jpeg, FormatRegistry.GetEntry(ImageFormat.Jpeg), raw, null, 1, true, null);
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
