namespace FileFormat.Codecs.Pvw2;

/// <summary>How far a PVW2 stream decimates its two chroma planes; the values are the format's chroma classes.</summary>
public enum Pvw2ChromaSubsampling {

  /// <summary>Full-resolution chroma.</summary>
  Yuv444 = 0,

  /// <summary>Chroma halved horizontally.</summary>
  Yuv422 = 1,

  /// <summary>Chroma halved both ways; the vendor driver's default.</summary>
  Yuv420 = 2,

  /// <summary>Chroma quartered both ways.</summary>
  Yuv410 = 3,
}
