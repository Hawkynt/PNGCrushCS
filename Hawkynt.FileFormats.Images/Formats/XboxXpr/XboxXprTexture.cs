namespace FileFormat.XboxXpr;

/// <summary>A texture resource of an XPR0: the NV2A format word, the size word for linear textures, and its pixels.</summary>
public sealed class XboxXprTexture {

  /// <summary>The <c>NV097_SET_TEXTURE_FORMAT</c> word: dimensionality in bits 4–7, colour format in 8–15, mip-maps in 16–19, log2 width and height in 20–27.</summary>
  public uint Format { get; init; }

  /// <summary>For a linear texture: width less one in bits 0–11, height less one in 12–23, pitch in 64-byte units less one in 24–31. Zero for a swizzled one.</summary>
  public uint Size { get; init; }

  /// <summary>The texture's data as stored, the top mip-map first.</summary>
  public byte[] Data { get; init; } = [];

  /// <summary>The palette of a P8 texture, 32-bit D3DCOLOR (blue, green, red, alpha) entries; null otherwise.</summary>
  public byte[]? Palette { get; init; }

  public int ColorFormat => (int)(this.Format >> 8) & 0xFF;
  public int Dimensions => (int)(this.Format >> 4) & 0xF;
  public bool IsCubeMap => (this.Format & 4) != 0;
  public int MipMapCount => (int)(this.Format >> 16) & 0xF;

  public int Width => this.Size != 0 ? (int)(this.Size & 0xFFF) + 1 : 1 << (int)((this.Format >> 20) & 0xF);
  public int Height => this.Size != 0 ? (int)((this.Size >> 12) & 0xFFF) + 1 : 1 << (int)((this.Format >> 24) & 0xF);

  /// <summary>Bytes from one row to the next of a linear texture.</summary>
  public int Pitch => (int)((this.Size >> 24) + 1) * 64;
}
