namespace FileFormat.MetaMorphStk;

/// <summary>How the value of a MetaMorph tag is laid out, after tifffile's <c>UIC_TAGS</c>.</summary>
public enum MetaMorphStkTagKind {
  /// <summary>A 32-bit number held in the tag itself.</summary>
  Integer,
  /// <summary>Two 32-bit numbers, numerator and denominator.</summary>
  Fraction,
  /// <summary>A 32-bit length and that many bytes of text, the last of them not part of it.</summary>
  Text,
  /// <summary>A Julian day and the milliseconds since midnight, both 32-bit.</summary>
  DateTime,
  /// <summary>A property: a named number or text (<c>ImageProperty</c>).</summary>
  Property,
  /// <summary>For each plane an x and a y fraction, sixteen bytes a plane.</summary>
  PlanePositions,
  /// <summary>For each plane a 32-bit length and that many bytes of text.</summary>
  PlaneTexts,
  /// <summary>For each plane a fraction, eight bytes a plane.</summary>
  PlaneFractions,
  /// <summary>For each plane a 32-bit number.</summary>
  PlaneIntegers,
  /// <summary>One 32-bit number kept elsewhere (<c>Gamma</c> and its colours).</summary>
  Number,
  /// <summary>Two 32-bit numbers kept elsewhere (<c>CameraBin</c>).</summary>
  NumberPair,
  /// <summary>A table of 256 RGB entries, 768 bytes (<c>UserLutTable</c>).</summary>
  LookupTable,
}
