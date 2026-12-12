using System;

namespace FileFormat.Core;

/// <summary>Timing arithmetic the video codecs share: how long a picture is, in a stream's own ticks.</summary>
public static class VideoTiming {

  /// <summary>
  /// How many ticks of <paramref name="timeBase"/> one picture at <paramref name="frameRate"/> lasts,
  /// rounded to the nearest tick.
  /// </summary>
  /// <remarks>
  /// A codec that reorders pictures states its reorder delay as a number of pictures; a container
  /// states time in ticks of its own. This is the bridge between the two: the delay in ticks is the
  /// picture count times this. Zero where either rate is unstated or meaningless — a codec that
  /// cannot state a delay in ticks then states none rather than a wrong one.
  /// </remarks>
  public static long FrameDurationIn(Rational frameRate, Rational timeBase) {
    if (!frameRate.IsKnown || !timeBase.IsKnown || frameRate.Numerator <= 0 || timeBase.Numerator <= 0)
      return 0;

    // One picture lasts frameRate.Denominator / frameRate.Numerator seconds and one tick lasts
    // timeBase.Numerator / timeBase.Denominator, so a picture lasts
    // frameRate.Denominator * timeBase.Denominator / (frameRate.Numerator * timeBase.Numerator) ticks.
    var ticks = (Int128)frameRate.Denominator * timeBase.Denominator;
    var denominator = (Int128)frameRate.Numerator * timeBase.Numerator;
    return (long)((ticks + denominator / 2) / denominator);
  }
}