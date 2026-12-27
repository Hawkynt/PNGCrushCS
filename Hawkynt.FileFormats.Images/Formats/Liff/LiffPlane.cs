using FileFormat.Core;

namespace FileFormat.Liff;

/// <summary>One plane of an Openlab file: its name, its type and its picture.</summary>
public sealed class LiffPlane {

  /// <summary>The name Openlab shows; Bio-Formats reads Z=, C= and T= in it as positions.</summary>
  public string Name { get; init; } = "";

  /// <summary>What the plane holds.</summary>
  public LiffVolumeType Type { get; init; }

  /// <summary>Whether the plane is a QuickDraw picture (version 2) rather than LZO1X-packed samples (version 5).</summary>
  public bool IsPict { get; init; }

  /// <summary>The picture: 8-bit grey, 16-bit grey, RGB or indexed.</summary>
  public RawImage Image { get; init; } = null!;

  /// <summary>Whether two planes are one stack to Bio-Formats: same size, same type, deep greys of any depth alike.</summary>
  public bool StacksWith(LiffPlane other)
    => this.Image.Width == other.Image.Width && this.Image.Height == other.Image.Height
      && (this.Type == other.Type || (this.Type >= LiffVolumeType.DeepGrey9 && other.Type >= LiffVolumeType.DeepGrey9));
}
