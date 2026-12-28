namespace FileFormat.Type1Font;

/// <summary>How the encrypted part of a Type 1 font is stored.</summary>
public enum Type1Container {

  /// <summary>A .pfb file: segments with a type and a length, the encrypted part as bytes.</summary>
  Pfb,

  /// <summary>A .pfa file: text only, the encrypted part as hexadecimal digits.</summary>
  Pfa,

  /// <summary>The program as an interpreter takes it, the encrypted part as bytes with no segments around it (.t1).</summary>
  Raw,
}
