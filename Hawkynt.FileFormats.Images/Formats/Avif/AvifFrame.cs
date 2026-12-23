namespace FileFormat.Avif;

/// <summary>One frame of an AVIF image sequence (<c>avis</c>), decoded.</summary>
public readonly record struct AvifFrame {
  public int Width { get; init; }
  public int Height { get; init; }

  /// <summary>RGB24, or RGBA32 when <see cref="HasAlpha"/> is set.</summary>
  public byte[] PixelData { get; init; }

  /// <summary>Whether the sequence has an alpha track, making <see cref="PixelData"/> RGBA32.</summary>
  public bool HasAlpha { get; init; }

  /// <summary>How long the frame is shown, from the track's time-to-sample table.</summary>
  public int DurationMilliseconds { get; init; }

  /// <summary>Whether the sample is a sync sample, a point where decoding can start.</summary>
  public bool IsKeyFrame { get; init; }
}
