using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Threading;

namespace Crush.Viewer;

/// <summary>One thumbnail handed to the window: its folder position and its cell's pixels, or <c>null</c> for a file nothing could read.</summary>
internal readonly record struct ThumbnailResult(int Index, int[]? Pixels);

/// <summary>Decodes a folder's pictures down to cell size without holding up the window, what is on screen first.</summary>
/// <remarks>
/// <para>
/// Work is chosen afresh every time a decoder is free, in this order: the cells on screen, then a
/// screen's worth below them and half a screen above, then whatever was asked for explicitly (the
/// neighbourhood of the picture being viewed), and only then the rest of the folder in listing order.
/// So scrolling needs no cancelling: a cell scrolled out of view is simply no longer first in line,
/// and the decoders turn to what replaced it as soon as each finishes the picture in hand.
/// </para>
/// <para>
/// The rest of the folder is decoded in the background, but only into the <see cref="ThumbnailCache"/>
/// when there is one: the window is handed what it shows, and a thumbnail scrolled to later comes off
/// the disk in a fraction of a millisecond. That keeps a ten-thousand-file folder from filling the
/// window's image list with pictures nobody has looked at. Without a cache the background results go
/// to the window directly, up to <see cref="_BACKGROUND_DELIVERY_CAP"/>. Background work runs on half the
/// decoders at most. No thumbnail at all is started while the window waits on a full-size picture,
/// and the decoders run at a lower priority (<see cref="BackgroundPriority"/>), so the ones already
/// under way when such a picture is asked for give the processors up to it.
/// </para>
/// <para>
/// Results are handed over in batches: each decoder drops its result in a queue and the first to find
/// the queue unattended posts one drain to the window's thread, which takes everything that arrived
/// by then. A screen of sixty thumbnails costs the window a handful of wake-ups, not sixty.
/// </para>
/// <para>
/// The decoders are dedicated threads rather than pool work: they wait for work when a folder is
/// done, and a dozen pool threads blocked in a wait would starve everything else using the pool —
/// including the full-size decoder the window is waiting on.
/// </para>
/// </remarks>
internal sealed class ThumbnailLoader : IDisposable {

  /// <summary>How many thumbnails the background may hand the window when there is no cache to put them in.</summary>
  private const int _BACKGROUND_DELIVERY_CAP = 2000;

  private readonly int _edge;
  private readonly Action<IReadOnlyList<ThumbnailResult>> _onDecoded;
  private readonly Action<Action> _toUiThread;
  private readonly ThumbnailCache? _cache;
  private readonly int _decoders;
  private readonly Func<bool> _backgroundAllowed;
  private readonly Func<bool> _foregroundBusy;
  private readonly TimeSpan _limit;

  /// <summary>The folder being decoded, or <c>null</c> when none is.</summary>
  /// <remarks>
  /// One object per folder, rather than fields reassigned in place, because a decoder abandoned
  /// half-way through the previous folder is still running: it must find the queue it was started
  /// on, not the one that replaced it.
  /// </remarks>
  private Batch? _batch;

  /// <summary>The cells last said to be on screen, carried over to the next folder until it is told otherwise.</summary>
  private (int First, int Count) _visible;

  /// <param name="edge">Side length in pixels of the square each thumbnail is fitted into.</param>
  /// <param name="onDecoded">Called on the UI thread with the thumbnails that arrived since the last call.</param>
  /// <param name="toUiThread">Marshals a callback onto the thread that owns the window.</param>
  /// <param name="cache">Where thumbnails are kept between runs, or <c>null</c> for none.</param>
  /// <param name="decoders">How many decoders to run; 0 for one fewer than there are processors.</param>
  /// <param name="backgroundAllowed">
  /// Asked before starting on a picture nobody is looking at. The window answers no while it is
  /// decoding full-size pictures, the ones on screen or prepared next.
  /// </param>
  /// <param name="foregroundBusy">
  /// Asked before starting on any thumbnail. The window answers yes while the full-size picture it is
  /// showing is still being decoded, so no thumbnail takes the processors that decode needs.
  /// </param>
  /// <param name="limit">How long one file may take to decode before it is shown as broken; default <see cref="DefaultLimit"/>.</param>
  internal ThumbnailLoader(
    int edge,
    Action<IReadOnlyList<ThumbnailResult>> onDecoded,
    Action<Action> toUiThread,
    ThumbnailCache? cache = null,
    int decoders = 0,
    Func<bool>? backgroundAllowed = null,
    Func<bool>? foregroundBusy = null,
    TimeSpan limit = default) {
    this._edge = edge;
    this._onDecoded = onDecoded;
    this._toUiThread = toUiThread;
    this._cache = cache;
    this._decoders = decoders > 0 ? decoders : Math.Max(1, Environment.ProcessorCount - 1);
    this._backgroundAllowed = backgroundAllowed ?? (() => true);
    this._foregroundBusy = foregroundBusy ?? (() => false);
    this._limit = limit > TimeSpan.Zero ? limit : DefaultLimit;
  }

  /// <summary>How long a thumbnail's file may take to decode before it is given up and shown as broken.</summary>
  internal static readonly TimeSpan DefaultLimit = TimeSpan.FromSeconds(15);

  /// <summary>Abandons the folder being decoded and starts on a new one.</summary>
  internal void Start(IReadOnlyList<FileInfo> files) {
    this.Cancel();
    if (files.Count == 0)
      return;

    var batch = new Batch(files, this._cache != null, this._backgroundAllowed, this._foregroundBusy, Math.Max(1, this._decoders / 2));
    batch.SetVisible(this._visible.First, this._visible.Count);
    this._batch = batch;

    for (var i = 0; i < Math.Min(this._decoders, files.Count); ++i)
      new Thread(() => this._Decode(batch)) {
        IsBackground = true,
        Name = $"Thumbnail decoder {i + 1}",
      }.Start();
  }

  /// <summary>Says which cells are on screen; they are decoded before anything else.</summary>
  internal void SetVisible(int first, int count) {
    this._visible = (first, count);
    this._batch?.SetVisible(first, count);
  }

  /// <summary>Asks for the <paramref name="count"/> pictures from <paramref name="first"/> after the visible ones.</summary>
  internal void Prioritise(int first, int count) => this._batch?.Prioritise(first, count);

  /// <summary>Forgets that these thumbnails were handed over, so they are handed over again when wanted.</summary>
  /// <remarks>For a window that had to drop thumbnails it was holding; the cache makes the second time cheap.</remarks>
  internal void ForgetDelivered() => this._batch?.ForgetDelivered();

  /// <summary>Abandons whatever folder is being decoded.</summary>
  internal void Cancel() => Interlocked.Exchange(ref this._batch, null)?.Abandon();

  private void _Decode(Batch batch) {
    BackgroundPriority.Lower();
    using var slot = new DecodeSlot(Thread.CurrentThread.Name ?? "Thumbnail decoder", background: true);
    while (batch.Take(out var index, out var file, out var deliver)) {
      if (!deliver) {
        // Background: only make sure the cache has it.
        try {
          if (this._cache!.TryGet(file!, this._edge) == null && this._Make(file!, slot) is { } made)
            this._cache.Put(file!, this._edge, made);
        } catch (Exception) {
          // The cache could not be read or written; the thumbnail is made again when it is wanted.
        } finally {
          batch.BackgroundDone();
        }

        continue;
      }

      int[]? cell;
      try {
        var thumbnail = this._cache?.TryGet(file!, this._edge);
        if (thumbnail == null) {
          thumbnail = this._Make(file!, slot);
          if (thumbnail != null)
            this._cache?.Put(file!, this._edge, thumbnail);
        }

        cell = thumbnail?.ToSquare(this._edge);
      } catch (Exception) {
        // Whatever went wrong with this file — the cache, memory for the cell — it is a broken cell,
        // and the decoder goes on to the next.
        cell = null;
      }

      if (batch.IsAbandoned)
        return;

      batch.Results.Enqueue(new(index, cell));
      batch.Delivered(index);
      if (Interlocked.Exchange(ref batch.DrainPosted, 1) == 0)
        try {
          this._toUiThread(() => this._Drain(batch));
        } catch (Exception) {
          // The window went away between the decode and the hand-off. Nothing is left to show it to.
          return;
        }
    }
  }

  private Thumbnail? _Make(FileInfo file, DecodeSlot slot) {
    try {
      return slot.Run(() => ThumbnailDecoder.Decode(file, this._edge), this._limit);
    } catch (Exception) {
      // A broken file is a cell showing that it is broken, never a stopped decoder. That includes one
      // that runs out of memory or time: the slot has left a slow decode behind and is ready again.
      return null;
    }
  }

  private void _Drain(Batch batch) {
    Interlocked.Exchange(ref batch.DrainPosted, 0);
    if (batch.IsAbandoned)
      return;

    var arrived = new List<ThumbnailResult>();
    while (batch.Results.TryDequeue(out var result))
      arrived.Add(result);

    if (arrived.Count > 0)
      this._onDecoded(arrived);
  }

  public void Dispose() => this.Cancel();

  /// <summary>One folder's work: the files, what has become of each, and the switch that drops it all.</summary>
  private sealed class Batch {

    private const byte _PENDING = 0;
    private const byte _IN_FLIGHT = 1;
    private const byte _DELIVERED = 2;

    private readonly FileInfo[] _files;
    private readonly byte[] _state;
    private readonly bool[] _warmed;
    private readonly bool _cached;
    private readonly Func<bool> _backgroundAllowed;
    private readonly Func<bool> _foregroundBusy;
    private readonly int _backgroundLimit;
    private readonly List<int> _prioritised = [];
    private readonly object _gate = new();
    private int _visibleFirst;
    private int _visibleCount;
    private int _background;
    private int _backgroundInFlight;
    private int _backgroundDelivered;
    private bool _abandoned;

    internal readonly ConcurrentQueue<ThumbnailResult> Results = new();
    internal int DrainPosted;

    internal Batch(IReadOnlyList<FileInfo> files, bool cached, Func<bool> backgroundAllowed, Func<bool> foregroundBusy, int backgroundLimit) {
      this._backgroundAllowed = backgroundAllowed;
      this._foregroundBusy = foregroundBusy;
      this._backgroundLimit = backgroundLimit;
      this._files = new FileInfo[files.Count];
      for (var i = 0; i < files.Count; ++i)
        this._files[i] = files[i];

      this._state = new byte[files.Count];
      this._warmed = new bool[files.Count];
      this._cached = cached;
    }

    internal bool IsAbandoned => Volatile.Read(ref this._abandoned);

    internal void SetVisible(int first, int count) {
      lock (this._gate) {
        this._visibleFirst = Math.Max(0, first);
        this._visibleCount = Math.Max(0, count);
        Monitor.PulseAll(this._gate);
      }
    }

    internal void Prioritise(int first, int count) {
      if (count < 1)
        return;

      lock (this._gate) {
        var last = Math.Min(this._files.Length - 1, first + count - 1);
        for (var i = last; i >= Math.Max(0, first); --i)
          if (this._state[i] == _PENDING)
            this._prioritised.Add(i);

        Monitor.PulseAll(this._gate);
      }
    }

    internal void ForgetDelivered() {
      lock (this._gate) {
        for (var i = 0; i < this._state.Length; ++i)
          if (this._state[i] == _DELIVERED)
            this._state[i] = _PENDING;

        Monitor.PulseAll(this._gate);
      }
    }

    /// <summary>Waits for the next piece of work; false once the folder is abandoned.</summary>
    /// <param name="index">The folder position to work on.</param>
    /// <param name="file">The file at that position.</param>
    /// <param name="deliver">Whether the result goes to the window, or only into the cache.</param>
    internal bool Take(out int index, out FileInfo? file, out bool deliver) {
      lock (this._gate)
        while (true) {
          if (this._abandoned) {
            (index, file, deliver) = (-1, null, false);
            return false;
          }

          index = this._Next(out deliver);
          if (index == -2) {
            // Background work is held back for now; look again shortly rather than wait for a pulse
            // that the reason for holding back will never send.
            Monitor.Wait(this._gate, 50);
            continue;
          }

          if (index >= 0) {
            if (deliver)
              this._state[index] = _IN_FLIGHT;
            else
              this._warmed[index] = true;

            file = this._files[index];
            return true;
          }

          Monitor.Wait(this._gate);
        }
    }

    /// <summary>The next position to work on, -1 when there is none, -2 when only held-back background work is left; called under the lock.</summary>
    private int _Next(out bool deliver) {
      deliver = true;
      var count = this._files.Length;

      // While the window waits on a full-size picture nothing else is started, not even the cells on
      // screen: that picture is what the person is looking at, and a thumbnail taking a processor
      // from it is felt as the picture coming late.
      if (this._foregroundBusy())
        return -2;

      // On screen.
      var end = Math.Min(count, this._visibleFirst + this._visibleCount);
      for (var i = this._visibleFirst; i < end; ++i)
        if (this._state[i] == _PENDING)
          return i;

      // A screen below and half a screen above: where a scroll goes next.
      var below = Math.Min(count, end + Math.Max(this._visibleCount, 8));
      for (var i = end; i < below; ++i)
        if (this._state[i] == _PENDING)
          return i;

      for (var i = this._visibleFirst - 1; i >= Math.Max(0, this._visibleFirst - this._visibleCount / 2); --i)
        if (this._state[i] == _PENDING)
          return i;

      // Asked for explicitly, newest request first.
      while (this._prioritised.Count > 0) {
        var last = this._prioritised.Count - 1;
        var index = this._prioritised[last];
        this._prioritised.RemoveAt(last);
        if (this._state[index] == _PENDING)
          return index;
      }

      // The rest of the folder, in listing order, when nothing more urgent needs the processors —
      // and then on half of them at most, so a picture asked for meanwhile finds processors free
      // instead of queueing behind a dozen thumbnails nobody is looking at.
      if (this._background < count && (this._backgroundInFlight >= this._backgroundLimit || !this._backgroundAllowed()))
        return -2;

      while (this._background < count) {
        var index = this._background++;
        if (this._state[index] != _PENDING || this._warmed[index])
          continue;

        if (this._cached) {
          deliver = false;
          ++this._backgroundInFlight;
          return index;
        }

        if (this._backgroundDelivered < _BACKGROUND_DELIVERY_CAP) {
          ++this._backgroundDelivered;
          return index;
        }
      }

      return -1;
    }

    internal void Abandon() {
      lock (this._gate) {
        this._abandoned = true;
        this._prioritised.Clear();
        Monitor.PulseAll(this._gate);
      }
    }

    /// <summary>Records that a background decode into the cache finished.</summary>
    internal void BackgroundDone() {
      lock (this._gate) {
        --this._backgroundInFlight;
        Monitor.PulseAll(this._gate);
      }
    }

    /// <summary>Records that a thumbnail reached the window's queue.</summary>
    internal void Delivered(int index) {
      lock (this._gate)
        this._state[index] = _DELIVERED;
    }
  }
}
