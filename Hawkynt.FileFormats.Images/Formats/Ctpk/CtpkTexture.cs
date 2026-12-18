using FileFormat.PicaTexture;

namespace FileFormat.Ctpk;

/// <summary>One texture of a CTPK package: its entry, its name and its tiled texel data.</summary>
public sealed record CtpkTexture {

  /// <summary>The source path the texture was converted from, as stored (usually Shift-JIS, read here as such).</summary>
  public string Name { get; init; } = "";

  /// <summary>The name exactly as stored, without its terminating zero.</summary>
  public byte[] NameBytes { get; init; } = [];

  /// <summary>The CRC-32 of <see cref="NameBytes"/> the hash section lists for this texture.</summary>
  public uint NameHash { get; init; }

  /// <summary>The texel format.</summary>
  public PicaTextureFormat Format { get; init; }

  /// <summary>Width of the largest mip level, a multiple of 8.</summary>
  public int Width { get; init; }

  /// <summary>Height of the largest mip level, a multiple of 8.</summary>
  public int Height { get; init; }

  /// <summary>How many mip levels <see cref="Data"/> holds, at least one.</summary>
  public int MipLevels { get; init; } = 1;

  /// <summary>Texture type: 0 cube map, 1 one-dimensional, 2 two-dimensional.</summary>
  public byte Type { get; init; } = 2;

  /// <summary>The cube-map field of the entry, kept as stored.</summary>
  public ushort CubeDirection { get; init; }

  /// <summary>The Unix time of the source file, kept as stored.</summary>
  public uint Timestamp { get; init; }

  /// <summary>The conversion-info byte after the format (unknown meaning), kept as stored.</summary>
  public byte ConversionUnknown { get; init; }

  /// <summary>The conversion-info compression byte, kept as stored.</summary>
  public byte Compression { get; init; }

  /// <summary>The conversion-info ETC1 quality byte, kept as stored.</summary>
  public byte CompressionMethod { get; init; }

  /// <summary>The bytes of every mip level, largest first, each tiled on its own.</summary>
  public byte[] Data { get; init; } = [];

  /// <summary>The size of one mip level, its sides halved per level.</summary>
  public long MipSize(int level)
    => PicaTextureCodec.DataSize(this.Width >> level, this.Height >> level, this.Format);
}
