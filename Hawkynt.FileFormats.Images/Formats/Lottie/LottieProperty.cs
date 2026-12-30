using System;
using System.Text.Json;

namespace FileFormat.Lottie;

/// <summary>A number, place, colour or list of them that may change over time.</summary>
internal sealed class LottieProperty {

  private readonly double[] _value;
  private readonly LottieKeyframe<double[]>[] _keyframes;

  private LottieProperty(double[] value, LottieKeyframe<double[]>[] keyframes) => (this._value, this._keyframes) = (value, keyframes);

  /// <summary>A property that never changes.</summary>
  public static LottieProperty Fixed(params double[] value) => new(value, []);

  /// <summary>Reads a property.</summary>
  /// <param name="element">The property, or what stands in its place.</param>
  /// <param name="context">Where slots are looked up.</param>
  /// <param name="otherwise">The value where there is none.</param>
  public static LottieProperty Read(JsonElement element, LottieContext context, params double[] otherwise) {
    element = context.Resolve(element);
    var value = element.ValueKind == JsonValueKind.Object ? element.Member("k") : element;
    if (!_HasKeyframes(value))
      return new(value.Numbers() is { } numbers ? _Filled(numbers, otherwise) : otherwise, []);

    var keyframes = LottieTimeline.Read(value, static item => item.Numbers());
    return keyframes.Length == 0 ? new(otherwise, []) : new(_Filled(keyframes[0].Start, otherwise), keyframes);
  }

  public static bool HasKeyframes(JsonElement property) => _HasKeyframes(property.Member("k"));

  private static bool _HasKeyframes(JsonElement value) {
    if (value.ValueKind == JsonValueKind.Array)
      foreach (var item in value.EnumerateArray())
        return item.ValueKind == JsonValueKind.Object;
    return false;
  }

  /// <summary>Whether it changes over time.</summary>
  public bool IsAnimated => this._keyframes.Length > 1;

  /// <summary>The first and the last frame of the change.</summary>
  public (double First, double Last) Span => this.IsAnimated ? (this._keyframes[0].Time, this._keyframes[^1].Time) : default;

  public double Scalar(double time) => this.At(time)[0];

  public LottiePoint Point(double time) => this.At(time) is { Length: >= 2 } value ? new(value[0], value[1]) : new(this.At(time)[0], this.At(time)[0]);

  /// <summary>The value at a frame, with at least as many components as the value it has by default. Not to be changed.</summary>
  public double[] At(double time) {
    if (this._keyframes.Length == 0)
      return this._value;

    var (keyframe, share) = LottieTimeline.At(this._keyframes, time);
    if (share <= 0)
      return _Filled(keyframe.Start, this._value);

    if (keyframe.Tangents is { } tangents) {
      keyframe.Motion ??= new(keyframe.Start, keyframe.End, tangents.Out, tangents.In);
      return _Filled(keyframe.Motion.At(keyframe.Eases[0].At(share)), this._value);
    }

    var result = new double[Math.Min(keyframe.Start.Length, keyframe.End.Length)];
    var eased = 0.0;
    for (var i = 0; i < result.Length; ++i) {
      if (i < keyframe.Eases.Length)
        eased = keyframe.Eases[i].At(share);
      else if (keyframe.Eases.Length > 1)
        eased = keyframe.Eases[0].At(share);
      result[i] = keyframe.Start[i] + (keyframe.End[i] - keyframe.Start[i]) * eased;
    }

    return _Filled(result, this._value);
  }

  /// <summary>The two values around a frame and the share between them, without the curve.</summary>
  public (double[] Start, double[] End, double Share) Around(double time) {
    if (this._keyframes.Length == 0)
      return (this._value, this._value, 0);

    var (keyframe, share) = LottieTimeline.At(this._keyframes, time);
    return (_Filled(keyframe.Start, this._value), _Filled(keyframe.End, this._value), share);
  }

  private static double[] _Filled(double[] value, double[] otherwise) {
    if (value.Length >= otherwise.Length)
      return value;

    var result = otherwise[..];
    value.CopyTo(result, 0);
    return result;
  }
}
