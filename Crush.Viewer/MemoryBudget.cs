using System;
using System.IO;

namespace Crush.Viewer;

/// <summary>How much memory the viewer's caches may hold on this machine, and whether the machine is running short.</summary>
/// <remarks>
/// <para>
/// The budget is a share of what the runtime says the process may use
/// (<see cref="GCMemoryInfo.TotalAvailableMemoryBytes"/>), which already follows a container's limit
/// and <c>DOTNET_GCHeapHardLimit</c>. Every cache counts the bytes it actually holds against its
/// share, so a folder of camera pictures and a folder of icons are held to the same memory, not to the
/// same number of pictures.
/// </para>
/// <para>
/// Pressure is read from two places: the runtime's own memory load against the threshold at which it
/// starts collecting aggressively, and on Linux the kernel's estimate of memory available without
/// swapping. Either one says the machine is short and the caches let go of everything not on screen.
/// </para>
/// </remarks>
internal static class MemoryBudget {

  private const long _MIB = 1024 * 1024;

  /// <summary>What the process may use, as the runtime sees it.</summary>
  internal static long Available => GC.GetGCMemoryInfo().TotalAvailableMemoryBytes;

  /// <summary>The decoded pictures' share: a quarter of <paramref name="available"/>, between 96 MiB and 2 GiB, and never more than half.</summary>
  internal static long PictureBytes(long available = 0) {
    if (available <= 0)
      available = Available;

    return Math.Min(Math.Clamp(available / 4, 96 * _MIB, 2048 * _MIB), available / 2);
  }

  /// <summary>How many thumbnails the list may hold: a sixteenth of <paramref name="available"/>, at two copies a thumbnail, between 300 and 3000.</summary>
  /// <param name="edge">The thumbnails' edge in pixels.</param>
  /// <param name="available">What the process may use; 0 for <see cref="Available"/>.</param>
  internal static int ThumbnailCount(int edge, long available = 0) {
    if (available <= 0)
      available = Available;

    // Each thumbnail is held as pixels and as the toolkit's surface made from them.
    var perThumbnail = 2L * 4 * edge * edge;
    return (int)Math.Clamp(available / 16 / perThumbnail, 300, 3000);
  }

  /// <summary>How many neighbours of the picture on screen may be decoded ahead, from none to <paramref name="most"/>.</summary>
  /// <param name="capacity">The pictures' budget.</param>
  /// <param name="largest">What the largest picture seen so far costs; 0 when none was decoded yet.</param>
  /// <param name="most">The most neighbours ever wanted.</param>
  internal static int Neighbours(long capacity, long largest, int most) {
    if (largest <= 0)
      return most;

    // The picture on screen comes first; the neighbours get what is left of the budget.
    return (int)Math.Clamp(capacity / largest - 1, 0, most);
  }

  /// <summary>Whether the machine, or the process's own limit, is running short of memory.</summary>
  internal static bool IsUnderPressure() {
    var info = GC.GetGCMemoryInfo();
    if (info.HighMemoryLoadThresholdBytes > 0 && info.MemoryLoadBytes >= info.HighMemoryLoadThresholdBytes * 9 / 10)
      return true;

    // A heap limit is a wall rather than a slope: stand back well before the heap reaches it. Without
    // one the total is the machine's memory, and a heap of three quarters of that is short as well.
    if (info.HeapSizeBytes > info.TotalAvailableMemoryBytes * 3 / 4)
      return true;

    return OperatingSystem.IsLinux() && _KernelSaysShort();
  }

  /// <summary>Whether Linux estimates less than a twentieth of its memory, or less than 256 MiB, available without swapping.</summary>
  private static bool _KernelSaysShort() {
    long total = -1, available = -1;
    try {
      foreach (var line in File.ReadLines("/proc/meminfo")) {
        if (line.StartsWith("MemTotal:", StringComparison.Ordinal))
          total = _Kilobytes(line);
        else if (line.StartsWith("MemAvailable:", StringComparison.Ordinal))
          available = _Kilobytes(line);

        if (total >= 0 && available >= 0)
          break;
      }
    } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
      return false;
    }

    return total > 0 && available >= 0 && (available < total / 20 || available < 256 * 1024);
  }

  /// <summary>The number of a "<c>Name:   1234 kB</c>" line.</summary>
  private static long _Kilobytes(string line) {
    var span = line.AsSpan(line.IndexOf(':') + 1).Trim();
    var end = span.IndexOf(' ');
    return long.TryParse(end < 0 ? span : span[..end], out var value) ? value : -1;
  }
}
