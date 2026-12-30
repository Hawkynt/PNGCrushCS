using System;
using System.Collections.Generic;

namespace FileFormat.Sai;

/// <summary>A layer or a set of layers of a SAI document.</summary>
public sealed class SaiLayer {

  /// <summary>The number the document knows the layer by.</summary>
  public uint Id { get; init; }

  public SaiLayerKind Kind { get; init; }
  public string Name { get; init; } = "";

  /// <summary>The opacity in percent.</summary>
  public int Opacity { get; init; } = 100;

  public bool IsVisible { get; init; } = true;

  /// <summary>Whether painting leaves the opacity of the pixels as it is.</summary>
  public bool IsOpacityKept { get; init; }

  /// <summary>Whether the layer shows only where the next one below that is not clipped has paint.</summary>
  public bool IsClipped { get; init; }

  public SaiBlendMode BlendMode { get; init; }

  /// <summary>The name of the paper texture, or null.</summary>
  public string? Texture { get; init; }

  /// <summary>The size of the texture in percent.</summary>
  public int TextureScale { get; init; } = 100;

  /// <summary>The strength of the texture in percent.</summary>
  public int TextureStrength { get; init; } = 20;

  /// <summary>Whether the layer has a fringe as of water colours.</summary>
  public bool HasFringe { get; init; }

  /// <summary>The opacity of the fringe in percent.</summary>
  public int FringeOpacity { get; init; } = 100;

  /// <summary>The width of the fringe in pixels.</summary>
  public int FringeWidth { get; init; } = 1;

  /// <summary>The layers in a set, the topmost first.</summary>
  public IReadOnlyList<SaiLayer> Children { get; internal set; } = [];

  /// <summary>The mask of the layer, or null.</summary>
  public SaiLayer? Mask { get; internal set; }

  /// <summary>The number of the set the layer is in or, of a mask, of the layer it belongs to. 0 is none.</summary>
  internal uint Owner { get; init; }

  /// <summary>What the flags of a mask say; 0 for all else.</summary>
  internal uint MaskFlags { get; init; }

  /// <summary>Where the tiles of the layer begin, in pixels of the canvas.</summary>
  internal int Left { get; init; }

  internal int Top { get; init; }

  /// <summary>How many tiles are in a row, and how many rows there are.</summary>
  internal int Columns { get; init; }

  internal int Rows { get; init; }

  /// <summary>The map of tiles and the tiles.</summary>
  internal ReadOnlyMemory<byte> Body { get; init; }
}
