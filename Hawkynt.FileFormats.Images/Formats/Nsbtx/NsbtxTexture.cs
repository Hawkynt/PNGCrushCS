namespace FileFormat.Nsbtx;

/// <summary>One texture of a TEX0 block: its name, parameters and texel data.</summary>
public sealed record NsbtxTexture {

  /// <summary>The name, up to 16 ASCII characters.</summary>
  public string Name { get; init; } = "";

  /// <summary>The texel format.</summary>
  public NitroTextureFormat Format { get; init; }

  /// <summary>Width in texels, 8 &lt;&lt; n up to 1024.</summary>
  public int Width { get; init; }

  /// <summary>Height in texels, 8 &lt;&lt; n up to 1024.</summary>
  public int Height { get; init; }

  /// <summary>Whether palette index 0 is drawn transparent (parameter bit 29).</summary>
  public bool Color0Transparent { get; init; }

  /// <summary>Repeat and flip flags (parameter bits 16-19), kept as stored.</summary>
  public byte RepeatFlags { get; init; }

  /// <summary>Texture coordinate transformation mode (parameter bits 30-31), kept as stored.</summary>
  public byte CoordinateTransform { get; init; }

  /// <summary>The second word of the texture's info entry, kept as stored.</summary>
  public uint Extra { get; init; }

  /// <summary>The texel data; for <see cref="NitroTextureFormat.Compressed4x4"/> the 32-bit block words.</summary>
  public byte[] Data { get; init; } = [];

  /// <summary>For <see cref="NitroTextureFormat.Compressed4x4"/>, the 16-bit palette slot of every block.</summary>
  public byte[] PaletteIndexData { get; init; } = [];

  /// <summary>Bytes of texel data the format needs at this size.</summary>
  public int DataLength => NsbtxFile.DataLength(this.Format, this.Width, this.Height);
}
