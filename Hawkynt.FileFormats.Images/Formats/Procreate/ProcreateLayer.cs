using System.Collections.Generic;

namespace FileFormat.Procreate;

/// <summary>A layer of a Procreate document, or a group of them.</summary>
public sealed class ProcreateLayer {

  internal ProcreateLayer() { }

  /// <summary>The name the layer has in the list, if any.</summary>
  public string? Name { get; init; }

  /// <summary>The folder of the package that holds the layer's tiles; empty for a group.</summary>
  public string Id { get; init; } = string.Empty;

  /// <summary>Whether this is a group, which has no pixels of its own.</summary>
  public bool IsGroup { get; init; }

  /// <summary>How the layer mixes with what is below it.</summary>
  public ProcreateBlendMode BlendMode { get; init; }

  /// <summary>From 0, not to be seen, to 1.</summary>
  public float Opacity { get; init; } = 1;

  /// <summary>Whether the layer is switched off.</summary>
  public bool IsHidden { get; init; }

  /// <summary>Whether the layer shows only where the layer below it has something.</summary>
  public bool IsClipped { get; init; }

  /// <summary>The mask that hides parts of the layer, if it has one.</summary>
  public ProcreateLayer? Mask { get; init; }

  /// <summary>What a group holds, the topmost first.</summary>
  public IReadOnlyList<ProcreateLayer> Children { get; init; } = [];
}
