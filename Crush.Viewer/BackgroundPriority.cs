using System;
using System.Runtime.InteropServices;
using System.Threading;

namespace Crush.Viewer;

/// <summary>Marks the calling thread as background work the processors should give way on.</summary>
/// <remarks>
/// <para>
/// Thumbnails and prefetched pictures are decoded on threads of their own, and a decode already
/// under way cannot be stopped when a person asks for another picture. What can be done is to let
/// the operating system prefer the picture they are waiting for: these threads run at a lower
/// priority, so a decode for the screen takes the processors from them instead of sharing.
/// </para>
/// <para>
/// .NET passes <see cref="Thread.Priority"/> on to Windows and macOS, but not to Linux, where a
/// thread's priority is its nice value. There the thread is reniced as well; raising one's own nice
/// value needs no privilege. The managed priority is set everywhere, because the JPEG decoder reads
/// it: a thread below normal priority decodes on itself alone rather than spreading the work over
/// the thread pool, whose threads run at normal priority and would undo the point.
/// </para>
/// </remarks>
internal static partial class BackgroundPriority {

  /// <summary>The nice value background threads get on Linux: about a tenth of a normal thread's share when both want a processor.</summary>
  private const int _NICE = 10;

  /// <summary>Lowers the calling thread's priority; call first thing on a thread that does background work.</summary>
  internal static void Lower() {
    try {
      Thread.CurrentThread.Priority = ThreadPriority.BelowNormal;
    } catch (Exception ex) when (ex is ThreadStateException or PlatformNotSupportedException) {
      // Not every platform lets a thread change its priority; it then simply competes as before.
    }

    if (!OperatingSystem.IsLinux())
      return;

    try {
      _ = setpriority(_PRIO_PROCESS, gettid(), _NICE);
    } catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException) {
      // An unusual C library; the thread keeps the priority it has.
    }
  }

  private const int _PRIO_PROCESS = 0;

  [LibraryImport("libc", SetLastError = true)]
  private static partial int setpriority(int which, int who, int priority);

  [LibraryImport("libc")]
  private static partial int gettid();
}
