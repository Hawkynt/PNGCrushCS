using System;
using System.Diagnostics;
using System.IO;

namespace Hawkynt.FileFormats.Video.Tests;

/// <summary>
/// Feeds damaged copies of a valid input to a reader or decoder: every truncation length up to a
/// bound, random bit flips, and runs of 0xFF that turn any length or count field they land on into
/// an absurd value. Each copy must either be consumed or refused with a data error; any other
/// exception, a long stall or a runaway allocation fails the test.
/// </summary>
internal static class MalformedInputProbe {

  private const long _ALLOCATION_BUDGET = 512L * 1024 * 1024;
  private static readonly TimeSpan _TimeBudget = TimeSpan.FromSeconds(15);

  /// <summary>Runs <paramref name="consume"/> on truncated, bit-flipped and size-inflated copies of <paramref name="valid"/>.</summary>
  /// <param name="valid">A well-formed input the consumer accepts.</param>
  /// <param name="consume">Reads the input completely, the way a caller would.</param>
  /// <param name="flips">How many randomly damaged copies to try.</param>
  /// <param name="seed">Seed for the damage, so a failure reproduces.</param>
  public static void Run(byte[] valid, Action<byte[]> consume, int flips = 200, int seed = 1) {
    ArgumentNullException.ThrowIfNull(valid);
    ArgumentNullException.ThrowIfNull(consume);

    var step = Math.Max(1, valid.Length / 256);
    for (var length = 0; length < valid.Length; length += step)
      _Once(valid.AsSpan(0, length).ToArray(), consume, $"truncated to {length} bytes");

    var random = new Random(seed);
    for (var i = 0; i < flips; ++i) {
      var copy = (byte[])valid.Clone();
      if (copy.Length == 0)
        break;

      if (i % 4 == 3) {
        var at = random.Next(copy.Length);
        for (var k = at; k < Math.Min(copy.Length, at + 4); ++k)
          copy[k] = 0xFF;
        _Once(copy, consume, $"0xFF run at {at} (seed {seed}, copy {i})");
      } else {
        var count = 1 + random.Next(8);
        for (var k = 0; k < count; ++k)
          copy[random.Next(copy.Length)] ^= (byte)(1 << random.Next(8));
        _Once(copy, consume, $"bit flips (seed {seed}, copy {i})");
      }
    }
  }

  private static void _Once(byte[] input, Action<byte[]> consume, string label) {
    var clock = Stopwatch.StartNew();
    var before = GC.GetAllocatedBytesForCurrentThread();
    try {
      consume(input);
    } catch (Exception e) when (e is InvalidDataException or NotSupportedException or EndOfStreamException) {
      // A clean refusal.
    } catch (Exception e) {
      Assert.Fail($"{label}: {e.GetType().Name} instead of a data error: {e.Message}");
    }

    var allocated = GC.GetAllocatedBytesForCurrentThread() - before;
    Assert.That(allocated, Is.LessThan(_ALLOCATION_BUDGET + 64L * input.Length), $"{label}: allocated {allocated} bytes");
    Assert.That(clock.Elapsed, Is.LessThan(_TimeBudget), $"{label}: took {clock.Elapsed}");
  }
}
