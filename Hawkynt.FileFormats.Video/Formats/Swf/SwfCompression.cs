namespace FileFormat.Swf;

/// <summary>Compression applied to the body of a Shockwave Flash movie.</summary>
public enum SwfCompression {
  /// <summary>Uncompressed FWS.</summary>
  Uncompressed,
  /// <summary>Zlib-compressed CWS.</summary>
  Zlib,
  /// <summary>LZMA-compressed ZWS.</summary>
  Lzma,
}
