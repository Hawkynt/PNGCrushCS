namespace FileFormat.XboxXpr;

/// <summary>A <c>TX2D</c> resource of an XPR2 (Xbox 360): its name, the Xenos texture fetch constant and the stored texel data.</summary>
public sealed class XenosTexture {

  /// <summary>The resource name from the XPR2 string table.</summary>
  public string Name { get; init; } = "";

  /// <summary>The six words of the <c>GPUTEXTURE_FETCH_CONSTANT</c>, as numbers (stored big-endian in the file).</summary>
  public uint[] FetchConstant { get; init; } = new uint[6];

  /// <summary>The top level as stored from its base address: tiled or pitched, not yet endian-swapped.</summary>
  public byte[] Data { get; init; } = [];

  private uint _Word(int index) => index < this.FetchConstant.Length ? this.FetchConstant[index] : 0;

  /// <summary>Row pitch in texels (not blocks), a multiple of 32.</summary>
  public int Pitch => (int)((this._Word(0) >> 22) & 0x1FF) * 32;
  public bool IsTiled => (this._Word(0) >> 31) != 0;
  public int Format => (int)(this._Word(1) & 0x3F);

  /// <summary>Endian swap of the stored data: 0 none, 1 8in16, 2 8in32, 3 16in32.</summary>
  public int Endian => (int)((this._Word(1) >> 6) & 3);

  /// <summary>Base address of the top level in 4 KiB pages from the start of the data section.</summary>
  public int BaseAddress => (int)(this._Word(1) >> 12);

  public int Width => (int)(this._Word(2) & 0x1FFF) + 1;
  public int Height => (int)((this._Word(2) >> 13) & 0x1FFF) + 1;
  public bool IsStacked => ((this._Word(1) >> 10) & 1) != 0;

  /// <summary>Destination selection: 3 bits for each of x, y, z, w (0–3 a component, 4 zero, 5 one).</summary>
  public int Swizzle => (int)((this._Word(3) >> 1) & 0xFFF);

  /// <summary>0 1D, 1 2D or stacked, 2 3D, 3 cube.</summary>
  public int Dimension => (int)((this._Word(5) >> 9) & 3);

  public int MipMaxLevel => (int)((this._Word(4) >> 6) & 0xF);
  public bool HasPackedMips => ((this._Word(5) >> 11) & 1) != 0;
}
