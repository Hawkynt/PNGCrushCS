namespace FileFormat.Btpc.Codec;

/// <summary>The uniform quantizer of one band: spacing, range of codes and representative levels.</summary>
/// <remarks>Converted from BTPC 5's prepare_encoder/prepare_decoder (J. A. Robinson, IJG-style licence).</remarks>
internal sealed class BtpcQuantizer {

  private readonly int[] _decode = new int[513];
  private readonly int[] _outOfRange = new int[256];

  public BtpcQuantizer(int spacing, int maxValue) {
    this.Spacing = spacing;
    this.Range = maxValue / spacing + 1;
    var level = spacing + (spacing - 1) / 2;
    for (var i = 1; i <= this.Range && i <= 256; ++i, level += spacing) {
      this._decode[256 + i] = level;
      this._decode[256 - i] = -level;
    }

    for (var i = 0; i < 256; ++i)
      this._outOfRange[i] = (maxValue - i) / spacing;
  }

  public int Spacing { get; }

  /// <summary>Codes run 0..Range-1; negative errors wrap to Range minus their magnitude.</summary>
  public int Range { get; }

  /// <summary>The representative level of a signed quantizer index.</summary>
  public int Level(int index) => index is >= -256 and <= 256 ? this._decode[256 + index] : 0;

  /// <summary>The signed quantizer index of an error.</summary>
  public int Index(int error) => error / this.Spacing;

  /// <summary>Whether a code above this bound, at this estimate, stands for a negative error.</summary>
  public int OutOfRange(int estimate) => this._outOfRange[estimate];
}
