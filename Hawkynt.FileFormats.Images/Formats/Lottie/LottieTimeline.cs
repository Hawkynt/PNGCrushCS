using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;

namespace FileFormat.Lottie;

/// <summary>A value at a moment and how it goes on from there.</summary>
/// <param name="Time">The frame.</param>
/// <param name="Start">The value at that frame.</param>
/// <param name="End">The value the curve heads for; that of the next keyframe where that has one.</param>
/// <param name="IsHeld">Whether the value stays until the next keyframe.</param>
/// <param name="Eases">How it gets to the end.</param>
/// <param name="Tangents">Where a place moves along a curve: the handles, relative to its ends.</param>
internal sealed record LottieKeyframe<T>(double Time, T Start, T End, bool IsHeld, LottieEase[] Eases, (double[] Out, double[] In)? Tangents) where T : class {
  /// <summary>The curve a place moves along, measured when it is first needed.</summary>
  public LottieMotion? Motion { get; set; }
}

/// <summary>The keyframes of one property.</summary>
internal static class LottieTimeline {

  public static LottieKeyframe<T>[] Read<T>(JsonElement keyframes, Func<JsonElement, T?> read) where T : class {
    var raw = new List<(double Time, T? Start, T? End, JsonElement Frame)>();
    foreach (var frame in keyframes.Items())
      raw.Add((frame.Member("t").Number(0), read(frame.Member("s")), read(frame.Member("e")), frame));

    // A keyframe without a value goes on with what the one before it headed for.
    var result = new List<LottieKeyframe<T>>(raw.Count);
    T? before = null;
    for (var i = 0; i < raw.Count; ++i) {
      var (time, start, end, frame) = raw[i];
      start ??= before;
      if (start == null)
        continue;

      end = (i + 1 < raw.Count ? raw[i + 1].Start : null) ?? end ?? start;
      before = end;
      var isPlace = frame.Member("to").Numbers() is { Length: >= 2 } to && frame.Member("ti").Numbers() is { Length: >= 2 };
      result.Add(new(
        time, start, end, frame.Member("h").Flag(), LottieEase.Read(frame),
        isPlace ? (frame.Member("to").Numbers()!, frame.Member("ti").Numbers()!) : null
      ));
    }

    // Of two at one time the later one counts, so their order has to stay.
    return [.. result.OrderBy(static keyframe => keyframe.Time)];
  }

  /// <summary>The keyframe that rules a moment, and the share of the time to the next one; nought where it is held, before the first or after the last.</summary>
  public static (LottieKeyframe<T> Keyframe, double Share) At<T>(LottieKeyframe<T>[] keyframes, double time) where T : class {
    var (low, high) = (0, keyframes.Length - 1);
    while (low < high) {
      var middle = (low + high + 1) / 2;
      if (keyframes[middle].Time <= time)
        low = middle;
      else
        high = middle - 1;
    }

    var keyframe = keyframes[low];
    if (keyframe.IsHeld || low == keyframes.Length - 1 || time <= keyframe.Time)
      return (keyframe, 0);
    return (keyframe, (time - keyframe.Time) / (keyframes[low + 1].Time - keyframe.Time));
  }
}
