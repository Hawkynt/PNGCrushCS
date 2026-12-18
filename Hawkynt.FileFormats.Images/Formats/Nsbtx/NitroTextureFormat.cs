namespace FileFormat.Nsbtx;

/// <summary>The Nintendo DS 3D texture formats (texture parameter bits 26-28).</summary>
public enum NitroTextureFormat : byte {
  /// <summary>No texture.</summary>
  None = 0,
  /// <summary>8 bits: 5-bit palette index, 3-bit alpha.</summary>
  A3I5 = 1,
  /// <summary>2-bit palette index, 4 colours.</summary>
  Palette4 = 2,
  /// <summary>4-bit palette index, 16 colours.</summary>
  Palette16 = 3,
  /// <summary>8-bit palette index, 256 colours.</summary>
  Palette256 = 4,
  /// <summary>4x4-texel blocks of 2-bit indices with a per-block palette slot and mode.</summary>
  Compressed4x4 = 5,
  /// <summary>8 bits: 3-bit palette index, 5-bit alpha.</summary>
  A5I3 = 6,
  /// <summary>16-bit direct colour: BGR555 and a 1-bit alpha.</summary>
  Direct = 7,
}
