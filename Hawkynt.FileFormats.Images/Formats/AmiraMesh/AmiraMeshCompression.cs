namespace FileFormat.AmiraMesh;

/// <summary>The per-section compression a binary data pointer can name: <c>@1(HxByteRLE,n)</c> or <c>@1(HxZip,n)</c>.</summary>
public enum AmiraMeshCompression {
  /// <summary>Plain samples.</summary>
  None,
  /// <summary><c>HxByteRLE</c>: per-byte run-length encoding.</summary>
  HxByteRle,
  /// <summary><c>HxZip</c>: a zlib (RFC 1950) stream.</summary>
  HxZip,
}
