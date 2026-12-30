using System;
using System.Collections.Generic;

namespace FileFormat.Sai2;

/// <summary>A layer or folder of a SAI 2 document.</summary>
public sealed class Sai2Layer {

  /// <summary>The number the document knows the layer by.</summary>
  public uint Id { get; init; }

  public Sai2LayerKind Kind { get; init; }
  public string Name { get; init; } = "";

  /// <summary>The opacity in percent.</summary>
  public int Opacity { get; init; } = 100;

  public bool IsVisible { get; init; } = true;

  /// <summary>Whether painting leaves the opacity of the pixels as it is.</summary>
  public bool IsOpacityKept { get; init; }

  /// <summary>Whether the layer shows only where the next one below that is not clipped has paint.</summary>
  public bool IsClipped { get; init; }

  /// <summary>Whether the layer has a mask.</summary>
  public bool HasMask { get; init; }

  public Sai2BlendMode BlendMode { get; init; }

  /// <summary>The layers in a folder, the topmost first.</summary>
  public IReadOnlyList<Sai2Layer> Children { get; internal init; } = [];

  /// <summary>Where the blocks of the layer begin on the canvas, and how many there are, in blocks.</summary>
  internal int Left { get; init; }

  internal int Top { get; init; }
  internal int Columns { get; init; }
  internal int Rows { get; init; }

  /// <summary>The packed pixels, or nothing.</summary>
  internal ReadOnlyMemory<byte> Body { get; init; }
}
