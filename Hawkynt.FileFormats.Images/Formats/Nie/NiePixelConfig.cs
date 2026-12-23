namespace FileFormat.Nie;

/// <summary>The four NIE/NIA version-1 configurations: alpha premultiplication and bytes per pixel.</summary>
/// <remarks>
/// On disk these are the configuration bytes <c>FF 'b' 'n'|'p' '4'|'8'</c>; see <see cref="NieConfiguration"/>.
/// </remarks>
public enum NiePixelConfig : byte {
  /// <summary>BGRA non-premultiplied, 8 bits per channel (<c>bn4</c>).</summary>
  Bgra8,
  /// <summary>BGRA premultiplied, 8 bits per channel (<c>bp4</c>).</summary>
  BgraPremul8,
  /// <summary>BGRA non-premultiplied, 16 bits per channel (<c>bn8</c>).</summary>
  Bgra16,
  /// <summary>BGRA premultiplied, 16 bits per channel (<c>bp8</c>).</summary>
  BgraPremul16,
}
