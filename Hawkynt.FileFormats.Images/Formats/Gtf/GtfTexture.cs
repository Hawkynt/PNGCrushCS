namespace FileFormat.Gtf;

/// <summary>One texture of a GTF file: its attribute record (with the embedded <c>CellGcmTexture</c>) and its stored bytes.</summary>
public sealed record GtfTexture {

  /// <summary>Format bit: rows in order (pitch-linear) rather than swizzled.</summary>
  public const byte LinearFlag = 0x20;
  /// <summary>Format bit: texel coordinates are not normalized.</summary>
  public const byte UnnormalizedFlag = 0x40;

  /// <summary>Remap word routing A, R, G and B straight through.</summary>
  public const uint IdentityRemap = 0xAAE4;

  /// <summary>The texture's id within the file.</summary>
  public uint Id { get; init; }

  /// <summary>The format byte as stored: base format (0x81–0x9F, 0xAD, 0xAE) with the linear and unnormalized bits.</summary>
  public byte Format { get; init; }

  /// <summary>Mipmap levels stored, at least one.</summary>
  public int MipCount { get; init; } = 1;

  /// <summary>1, 2 or 3 dimensions.</summary>
  public int Dimension { get; init; } = 2;

  /// <summary>Whether six faces are stored.</summary>
  public bool Cubemap { get; init; }

  /// <summary>The channel routing word: an input selector per output in bits 0–7, an output kind per output in bits 8–15.</summary>
  public uint Remap { get; init; } = IdentityRemap;

  /// <summary>Width in texels.</summary>
  public int Width { get; init; }

  /// <summary>Height in texels.</summary>
  public int Height { get; init; }

  /// <summary>Depth in texels; 1 for flat textures.</summary>
  public int Depth { get; init; } = 1;

  /// <summary>The memory location byte, kept as read.</summary>
  public byte Location { get; init; }

  /// <summary>Bytes per stored row (per block row for DXT) of a linear texture; 0 for swizzled ones.</summary>
  public uint Pitch { get; init; }

  /// <summary>The GCM offset word, kept as read.</summary>
  public uint GcmOffset { get; init; }

  /// <summary>The stored bytes, all levels and faces included, big-endian texels.</summary>
  public byte[] Data { get; init; } = [];

  /// <summary>The base format, without the linear and unnormalized bits.</summary>
  public byte BaseFormat => (byte)(this.Format & ~(LinearFlag | UnnormalizedFlag));

  /// <summary>Whether the texels are pitch-linear rows.</summary>
  public bool IsLinear => (this.Format & LinearFlag) != 0;
}
