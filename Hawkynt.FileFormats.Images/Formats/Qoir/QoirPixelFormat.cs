namespace FileFormat.Qoir;

/// <summary>The three pixel formats a QOIR chunk can name.</summary>
public enum QoirPixelFormat : byte {

  /// <summary>Blue, green, red and an ignored fourth byte: the image is opaque.</summary>
  Bgrx = 1,

  /// <summary>Blue, green, red and non-premultiplied alpha.</summary>
  BgraNonPremultiplied = 2,

  /// <summary>Blue, green, red premultiplied by alpha, and alpha.</summary>
  BgraPremultiplied = 3,
}
