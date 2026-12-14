using System;
using System.Runtime.ExceptionServices;
using System.Threading;

namespace Crush.Viewer;

/// <summary>A decode that ran out of time and was left behind.</summary>
internal sealed class DecodeTimeoutException(string message) : TimeoutException(message);

/// <summary>Runs decodes of untrusted files on a thread of its own, and gives up on one that takes too long.</summary>
/// <remarks>
/// <para>
/// A reader handed a broken file can loop for good, or for long enough that nobody would wait. The
/// readers take no cancellation, and a .NET thread cannot be stopped from outside, so the decode runs
/// on a thread the slot owns while the caller waits for it with a time limit. When the limit passes,
/// the caller reports the file as failed and gets on with the next one; the slot hands that decode
/// its thread to finish on alone and starts a fresh thread for the next.
/// </para>
/// <para>
/// A decode left behind still holds a processor and whatever it allocated, so it is put at the lowest
/// priority, and only <see cref="MaxRunaways"/> of them may be out at once across the process. With
/// that many out, a slot waits for one of them to end before starting another thread, and if none
/// ends within its time limit it refuses the decode rather than add to them.
/// </para>
/// </remarks>
internal sealed class DecodeSlot : IDisposable {

  /// <summary>The most decodes that may run on after being given up on, process-wide.</summary>
  internal const int MaxRunaways = 4;

  /// <summary>Stack for a decoding thread: deep enough for readers that recurse on nested structures.</summary>
  private const int _STACK_BYTES = 16 << 20;

  private static readonly object _runawayGate = new();
  private static int _runaways;

  private readonly string _name;
  private readonly bool _background;
  private _Worker? _worker;

  /// <param name="name">Names the threads, for a debugger.</param>
  /// <param name="background">Whether the slot's threads run below normal priority.</param>
  internal DecodeSlot(string name, bool background) {
    this._name = name;
    this._background = background;
  }

  /// <summary>Decodes given up on that are still running.</summary>
  internal static int Runaways {
    get {
      lock (_runawayGate)
        return _runaways;
    }
  }

  /// <summary>The priority the slot's thread decodes at; changing it reaches a decode already under way.</summary>
  /// <remarks>Without a value set, a slot's threads keep the priority they start with.</remarks>
  internal ThreadPriority? Priority {
    get => this._priority;
    set {
      this._priority = value;
      if (value is { } priority && this._worker is { } worker)
        _SetPriority(worker.Thread, priority);
    }
  }

  private ThreadPriority? _priority;

  private static void _SetPriority(Thread thread, ThreadPriority priority) {
    try {
      thread.Priority = priority;
    } catch (Exception ex) when (ex is ThreadStateException or PlatformNotSupportedException) {
      // The thread has ended, or this platform keeps priorities as they are.
    }
  }

  /// <summary>Runs <paramref name="work"/> on the slot's thread and waits for it no longer than <paramref name="limit"/>.</summary>
  /// <returns>What the work returned; an exception it threw is thrown here.</returns>
  /// <exception cref="DecodeTimeoutException">The work ran past the limit, or too many earlier ones are still running.</exception>
  internal T Run<T>(Func<T> work, TimeSpan limit) {
    var worker = this._Ready(limit);
    worker.Start(() => work());
    if (worker.Finished.Wait(limit))
      return (T)worker.Collect()!;

    if (!worker.Abandon()) {
      // It finished between the wait running out and the giving up; its signal is on the way.
      worker.Finished.Wait();
      return (T)worker.Collect()!;
    }

    this._worker = null;
    throw new DecodeTimeoutException($"Decoding took longer than {limit.TotalSeconds:0.#} s and was given up.");
  }

  private _Worker _Ready(TimeSpan limit) {
    if (this._worker != null)
      return this._worker;

    // A fresh thread is only needed after a decode was given up on, so this is where the cap bites.
    lock (_runawayGate) {
      var deadline = Environment.TickCount64 + (long)limit.TotalMilliseconds;
      while (_runaways >= MaxRunaways) {
        var left = deadline - Environment.TickCount64;
        if (left <= 0)
          throw new DecodeTimeoutException($"{_runaways} earlier decodes are still running past their time; this one was not started.");

        Monitor.Wait(_runawayGate, (int)Math.Min(left, int.MaxValue));
      }
    }

    var worker = new _Worker(this._name, this._background);
    if (this._priority is { } priority)
      _SetPriority(worker.Thread, priority);

    return this._worker = worker;
  }

  /// <summary>Lets the slot's thread end once it has nothing to do.</summary>
  public void Dispose() => Interlocked.Exchange(ref this._worker, null)?.Stop();

  private static void _RunawayEnded() {
    lock (_runawayGate) {
      --_runaways;
      Monitor.PulseAll(_runawayGate);
    }
  }

  /// <summary>One thread and the decode it is on; given up on, it finishes that decode and ends.</summary>
  private sealed class _Worker {
    private readonly SemaphoreSlim _go = new(0);
    private readonly object _gate = new();
    private readonly bool _background;
    private Func<object?>? _work;
    private object? _result;
    private ExceptionDispatchInfo? _error;
    private bool _abandoned;
    private bool _stopped;
    private bool _done;

    internal readonly SemaphoreSlim Finished = new(0);
    internal readonly Thread Thread;

    internal _Worker(string name, bool background) {
      this._background = background;
      this.Thread = new(this._Loop, _STACK_BYTES) { IsBackground = true, Name = name };
      this.Thread.Start();
    }

    internal void Start(Func<object?> work) {
      lock (this._gate) {
        this._work = work;
        this._result = null;
        this._error = null;
        this._done = false;
      }

      this._go.Release();
    }

    /// <summary>The finished decode's result, or its exception thrown.</summary>
    internal object? Collect() {
      lock (this._gate) {
        this._error?.Throw();
        var result = this._result;
        this._result = null;
        return result;
      }
    }

    /// <summary>Gives up on the decode under way; false when it finished in the meantime.</summary>
    internal bool Abandon() {
      lock (this._gate) {
        if (this._done)
          return false;

        this._abandoned = true;
      }

      lock (_runawayGate)
        ++_runaways;

      _SetPriority(this.Thread, ThreadPriority.Lowest);
      return true;
    }

    internal void Stop() {
      lock (this._gate)
        this._stopped = true;

      this._go.Release();
    }

    private void _Loop() {
      if (this._background)
        BackgroundPriority.Lower();

      while (true) {
        this._go.Wait();
        Func<object?>? work;
        lock (this._gate) {
          if (this._stopped)
            return;

          work = this._work;
          this._work = null;
        }

        object? result = null;
        ExceptionDispatchInfo? error = null;
        try {
          result = work?.Invoke();
        } catch (Exception ex) {
          error = ExceptionDispatchInfo.Capture(ex);
        }

        lock (this._gate) {
          this._result = result;
          this._error = error;
          this._done = true;
          if (this._abandoned) {
            this._result = null;
            _RunawayEnded();
            return;
          }
        }

        this.Finished.Release();
      }
    }
  }
}
