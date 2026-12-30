using System.Collections.Generic;

namespace FileFormat.ClipStudio;

/// <summary>A layer of a CLIP STUDIO PAINT document, or a folder of them.</summary>
public sealed class ClipStudioLayer {

  internal ClipStudioLayer() { }

  /// <summary>The name the layer has in the list.</summary>
  public string Name { get; init; } = string.Empty;

  /// <summary>What the layer is made of.</summary>
  public ClipStudioLayerKind Kind { get; init; }

  /// <summary>How the layer mixes with what is below it.</summary>
  public ClipStudioBlendMode BlendMode { get; init; }

  /// <summary>From 0, not to be seen, to 1.</summary>
  public float Opacity { get; init; } = 1;

  /// <summary>Whether the layer is switched on.</summary>
  public bool IsVisible { get; init; }

  /// <summary>Whether the layer shows only where the layer below it has something.</summary>
  public bool IsClipped { get; init; }

  /// <summary>Whether the layer has a mask that is in use.</summary>
  public bool IsMasked { get; init; }

  /// <summary>What a text layer says, or null.</summary>
  public string? Text { get; init; }

  /// <summary>What a folder holds, the lowest first.</summary>
  public IReadOnlyList<ClipStudioLayer> Children { get; init; } = [];

  internal bool IsFolder => this.Kind is ClipStudioLayerKind.Folder or ClipStudioLayerKind.FrameFolder;

  /// <summary>Whether everything that is known to show in this layer can be drawn.</summary>
  internal bool IsDrawable { get; init; } = true;

  /// <summary>Whether the layer is left out altogether, because only its settings would tell what it shows now.</summary>
  internal bool IsSkipped { get; init; }

  /// <summary>The number of the stored pixels in all their sizes, or 0.</summary>
  internal long Pixels { get; init; }
  internal (long X, long Y) PixelOrigin { get; init; }
  internal long Mask { get; init; }
  internal (long X, long Y) MaskOrigin { get; init; }

  /// <summary>Where text, gradients and materials have their origin.</summary>
  internal (long X, long Y) Offset { get; init; }

  /// <summary>The colour of the paper, or the two colours a layer is shown in.</summary>
  internal ClipStudioTint? Tint { get; init; }
  internal ClipStudioBorder? Border { get; init; }
  internal ClipStudioCorrection? Correction { get; init; }
  internal ClipStudioGradient? Gradient { get; init; }
  internal ClipStudioPlacement? Placement { get; init; }
  internal IReadOnlyList<ClipStudioTextBlock> TextBlocks { get; init; } = [];
}

/// <summary>Shows dark parts in one colour and light ones in another.</summary>
internal readonly record struct ClipStudioTint((byte R, byte G, byte B) Main, (byte R, byte G, byte B) Sub) {

  /// <summary>Changes straight pixels of red, green, blue and opacity.</summary>
  public void Apply(System.Span<byte> pixels) {
    for (var i = 0; i + 4 <= pixels.Length; i += 4) {
      if (pixels[i + 3] == 0)
        continue;

      var light = (pixels[i] * 299 + pixels[i + 1] * 587 + pixels[i + 2] * 114 + 500) / 1000;
      pixels[i] = _Mix(this.Main.R, this.Sub.R, light);
      pixels[i + 1] = _Mix(this.Main.G, this.Sub.G, light);
      pixels[i + 2] = _Mix(this.Main.B, this.Sub.B, light);
    }

    static byte _Mix(int dark, int bright, int light) => (byte)((dark * (255 - light) + bright * light + 127) / 255);
  }
}
