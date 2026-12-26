using System;

namespace FileFormat.Gnf;

/// <summary>One texture of a GNF file: its AMD GCN image resource descriptor (T#) and its stored bytes.</summary>
/// <remarks>Bit positions are those of the GCN T# (AMD ISA documentation), as Scarlet's GNF reader extracts them.</remarks>
public sealed record GnfTexture {

  /// <summary>The eight descriptor words as stored; the last one holds the texture's byte size in GNF files.</summary>
  public uint[] Descriptor { get; init; } = new uint[8];

  /// <summary>The stored bytes: every level, face and array slice, tiled as the descriptor says.</summary>
  public byte[] Data { get; init; } = [];

  /// <summary>The base address word: the texture's offset from the start of the data, in 256-byte units.</summary>
  public long DataOffset => (long)this._Word(0) << 8;

  /// <summary>The GCN <c>IMG_DATA_FORMAT</c> (word 1, bits 20–25).</summary>
  public int DataFormat => (int)(this._Word(1) >> 20 & 0x3F);

  /// <summary>The GCN <c>IMG_NUM_FORMAT</c> (word 1, bits 26–29).</summary>
  public int NumberFormat => (int)(this._Word(1) >> 26 & 0xF);

  /// <summary>Width in texels (word 2, bits 0–13, plus one).</summary>
  public int Width => (int)(this._Word(2) & 0x3FFF) + 1;

  /// <summary>Height in texels (word 2, bits 14–27, plus one).</summary>
  public int Height => (int)(this._Word(2) >> 14 & 0x3FFF) + 1;

  /// <summary>The source each of R, G, B, A reads (word 3, three bits each): 0 zero, 1 one, 4–7 components X–W.</summary>
  public int DstSel(int channel) => (int)(this._Word(3) >> (3 * channel) & 7);

  /// <summary>The last mip level (word 3, bits 16–19).</summary>
  public int LastLevel => (int)(this._Word(3) >> 16 & 0xF);

  /// <summary>The first mip level views start at (word 3, bits 12–15).</summary>
  public int BaseLevel => (int)(this._Word(3) >> 12 & 0xF);

  /// <summary>Whether every level is padded to power-of-two sizes (word 3, bit 25).</summary>
  public bool Pow2Pad => (this._Word(3) >> 25 & 1) != 0;

  /// <summary>The PS4 tile-mode index (word 3, bits 20–24).</summary>
  public int TileMode => (int)(this._Word(3) >> 20 & 0x1F);

  /// <summary>The resource type (word 3, bits 28–31): 8 = 1D, 9 = 2D, 10 = 3D, 11 = cube …</summary>
  public int ResourceType => (int)(this._Word(3) >> 28);

  /// <summary>Texels per stored row (word 4, bits 13–26, plus one).</summary>
  public int Pitch => (int)(this._Word(4) >> 13 & 0x3FFF) + 1;

  /// <summary>Depth of a 3D texture, array slices of an array, cubes of a cube map (word 4, bits 0–12, plus one).</summary>
  public int Depth => (int)(this._Word(4) & 0x1FFF) + 1;

  /// <summary>The first array slice views start at (word 5, bits 0–12).</summary>
  public int BaseArray => (int)(this._Word(5) & 0x1FFF);

  /// <summary>The last array slice views reach (word 5, bits 13–25).</summary>
  public int LastArray => (int)(this._Word(5) >> 13 & 0x1FFF);

  /// <summary>Whether the resource type is 3D.</summary>
  public bool IsVolume => this.ResourceType == ResourceType3D;

  /// <summary>Whether the resource type is a cube map.</summary>
  public bool IsCube => this.ResourceType == ResourceTypeCube;

  /// <summary>Picture slices per level 0 the data holds: depth for 3D, six faces per cube, else array slices.</summary>
  public int SliceCount => this.IsVolume ? this.Depth : this.IsCube ? this.Depth * 6 : this.Depth;

  /// <summary>Mip levels stored: the descriptor's last level plus one, at most the full chain.</summary>
  public int LevelCount {
    get {
      var largest = Math.Max(Math.Max(this.Width, this.Height), this.IsVolume ? this.Depth : 1);
      return Math.Min(this.LastLevel + 1, 32 - int.LeadingZeroCount(largest));
    }
  }

  internal const int ResourceType2D = 9;
  internal const int ResourceType3D = 10;
  internal const int ResourceTypeCube = 11;

  /// <summary>The byte size the GNF writer recorded in the descriptor's last word.</summary>
  public uint StoredSize => this._Word(7);

  private uint _Word(int index) => this.Descriptor.Length > index ? this.Descriptor[index] : 0;

  /// <summary>Builds the descriptor words for a texture.</summary>
  /// <param name="levels">Stored mip levels.</param>
  /// <param name="depth">Depth (3D), array slices or cubes, at least one.</param>
  /// <param name="type">The resource type: 9 = 2D, 10 = 3D, 11 = cube, 13 = 2D array.</param>
  internal static uint[] Build(int dataFormat, int numberFormat, int width, int height, int pitch, int tileMode, ReadOnlySpan<int> dstSel, uint size,
    int levels = 1, int depth = 1, int type = ResourceType2D, bool pow2Pad = false) {
    var words = new uint[8];
    words[1] = (uint)(dataFormat & 0x3F) << 20 | (uint)(numberFormat & 0xF) << 26;
    words[2] = (uint)(width - 1 & 0x3FFF) | (uint)(height - 1 & 0x3FFF) << 14;
    words[3] = (uint)(dstSel[0] & 7) | (uint)(dstSel[1] & 7) << 3 | (uint)(dstSel[2] & 7) << 6 | (uint)(dstSel[3] & 7) << 9
      | (uint)(levels - 1 & 0xF) << 16 | (uint)(tileMode & 0x1F) << 20 | (pow2Pad ? 1u << 25 : 0) | (uint)(type & 0xF) << 28;
    words[4] = (uint)(depth - 1 & 0x1FFF) | (uint)(pitch - 1 & 0x3FFF) << 13;
    words[5] = type == ResourceType3D ? 0 : (uint)(depth * (type == ResourceTypeCube ? 6 : 1) - 1 & 0x1FFF) << 13;
    words[7] = size;
    return words;
  }
}
