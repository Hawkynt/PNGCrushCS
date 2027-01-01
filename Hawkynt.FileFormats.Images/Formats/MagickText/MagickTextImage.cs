using System;

namespace FileFormat.MagickText;

/// <summary>One picture of a pixel enumeration, in the colour space and range the file states.</summary>
public sealed record MagickTextImage {

  /// <summary>Pixels in a row.</summary>
  public required int Width { get; init; }

  /// <summary>Rows.</summary>
  public required int Height { get; init; }

  /// <summary>Bits of a sample, 1 to 32.</summary>
  public int Depth { get; init; } = 8;

  /// <summary>What the colour samples mean.</summary>
  public MagickTextColorSpace ColorSpace { get; init; } = MagickTextColorSpace.Srgb;

  /// <summary>Whether a sample for alpha follows the colours.</summary>
  public bool HasAlpha { get; init; }

  /// <summary>How many samples follow that are no colour. They are kept, not drawn.</summary>
  public int MetaChannels { get; init; }

  /// <summary>The samples from the top left pixel on: colours, black, alpha, meta channels.</summary>
  public required uint[] Samples { get; init; }

  /// <summary>The sample of full intensity.</summary>
  public uint Maximum => uint.MaxValue >> (32 - this.Depth);

  /// <summary>Samples of a pixel that are colour.</summary>
  public int ColorChannels => this.ColorSpace switch {
    MagickTextColorSpace.Gray or MagickTextColorSpace.LinearGray => 1,
    MagickTextColorSpace.Cmyk => 4,
    _ => 3,
  };

  /// <summary>Samples of a pixel.</summary>
  public int Channels => this.ColorChannels + (this.HasAlpha ? 1 : 0) + this.MetaChannels;

  /// <summary>Samples a pixel has when it is drawn.</summary>
  internal int DrawnChannels => (this.ColorChannels == 1 ? 1 : 3) + (this.HasAlpha ? 1 : 0);

  /// <summary>Whether a sample is drawn with 16 bits.</summary>
  internal bool IsDeep => this.Depth > 8;

  /// <exception cref="ArgumentException">The samples do not fit the size, or the depth is impossible.</exception>
  internal void Validate() {
    if (this.Width <= 0 || this.Height <= 0 || this.Depth is < 1 or > 32 || this.MetaChannels is < 0 or > MagickTextReader.MaxMetaChannels)
      throw new ArgumentException($"A picture of {this.Width}x{this.Height} with {this.Depth} bits and {this.MetaChannels} meta channels cannot be written.");
    if (this.Samples.LongLength != (long)this.Width * this.Height * this.Channels)
      throw new ArgumentException($"A picture of {this.Width}x{this.Height} with {this.Channels} channels does not have {this.Samples.Length} samples.");
  }
}
