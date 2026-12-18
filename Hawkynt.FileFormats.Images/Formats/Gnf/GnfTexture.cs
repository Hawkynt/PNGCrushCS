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

  /// <summary>The PS4 tile-mode index (word 3, bits 20–24).</summary>
  public int TileMode => (int)(this._Word(3) >> 20 & 0x1F);

  /// <summary>The resource type (word 3, bits 28–31): 8 = 1D, 9 = 2D, 10 = 3D, 11 = cube …</summary>
  public int ResourceType => (int)(this._Word(3) >> 28);

  /// <summary>Texels per stored row (word 4, bits 13–26, plus one).</summary>
  public int Pitch => (int)(this._Word(4) >> 13 & 0x3FFF) + 1;

  /// <summary>The byte size the GNF writer recorded in the descriptor's last word.</summary>
  public uint StoredSize => this._Word(7);

  private uint _Word(int index) => this.Descriptor.Length > index ? this.Descriptor[index] : 0;

  /// <summary>Builds the descriptor words for a 2D texture with one level.</summary>
  internal static uint[] Build(int dataFormat, int numberFormat, int width, int height, int pitch, int tileMode, ReadOnlySpan<int> dstSel, uint size) {
    var words = new uint[8];
    words[1] = (uint)(dataFormat & 0x3F) << 20 | (uint)(numberFormat & 0xF) << 26;
    words[2] = (uint)(width - 1 & 0x3FFF) | (uint)(height - 1 & 0x3FFF) << 14;
    words[3] = (uint)(dstSel[0] & 7) | (uint)(dstSel[1] & 7) << 3 | (uint)(dstSel[2] & 7) << 6 | (uint)(dstSel[3] & 7) << 9
      | (uint)(tileMode & 0x1F) << 20 | 9u << 28;
    words[4] = (uint)(pitch - 1 & 0x3FFF) << 13;
    words[7] = size;
    return words;
  }
}
