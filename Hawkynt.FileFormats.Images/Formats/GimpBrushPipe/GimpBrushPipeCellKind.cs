namespace FileFormat.GimpBrushPipe;

/// <summary>How the samples of one brush are kept.</summary>
public enum GimpBrushPipeCellKind {

  /// <summary>A byte a pixel saying how much paint it takes; the paint has the colour of the painter.</summary>
  Mask,

  /// <summary>Four bytes a pixel: red, green, blue and how much paint it takes.</summary>
  Color,

  /// <summary>A mask with a GIMP pattern of the same size behind it that has the colours, as GIMP wrote before 1.2.</summary>
  MaskAndPattern,

  /// <summary>CinePaint's mask: the upper half of a big-endian 32-bit float a pixel, 0 to 1.</summary>
  FloatMask,
}
