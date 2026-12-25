using System;
using System.Numerics;

namespace FileFormat.Codecs;

/// <summary>
/// The models, increments and picture buffers an SCLS decoder and encoder keep between frames;
/// the names follow <c>SPEC.md</c>.
/// </summary>
internal sealed class SclsState {

  public const int BlockSize = 16;
  public const uint ColourIncrement = 400;
  public const uint BlockRunIncrement = 20;
  public const uint BoundIncrement = 1;

  public readonly SclsModel[] C0 = _Many(4096, 256);
  public readonly SclsModel[] C1 = _Many(4096, 256);
  public readonly SclsModel[] C2 = _Many(4096, 256);
  public readonly SclsModel[] Run = _Many(2048, 256);
  public readonly SclsModel Fill = new(4);
  public readonly SclsModel BlockType = new(5);
  public readonly SclsModel BlockRun = new(256);
  public readonly SclsModel Bound = new(256);
  public readonly SclsModel Sx1 = new(16);
  public readonly SclsModel Sy1 = new(16);
  public readonly SclsModel Sx2 = new(16);
  public readonly SclsModel Sy2 = new(16);
  public readonly SclsModel Mvx = new(16);
  public readonly SclsModel Mvy = new(16);

  /// <summary>The increments <c>P0..P3</c>.</summary>
  public uint P0 = 10, P1 = 100, P2 = 100, P3 = 1000;

  /// <summary>The colour context.</summary>
  public int Cx, Cx1;

  public readonly int Width;
  public readonly int Height;
  public readonly int BlocksWide;
  public readonly int BlocksHigh;

  /// <summary>The previous frame, packed three components a pixel in buffer order.</summary>
  public byte[]? Previous;

  /// <summary>The bit fields of a 16-bit stream, or <see langword="null"/> for 24 and 32 bits.</summary>
  public readonly SclsWordLayout? Words;

  /// <summary>How far a component is shifted right to form the colour context: 2 at 24 bits, 0 at 16.</summary>
  private readonly int _contextShift;

  public SclsState(int width, int height, SclsWordLayout? words = null) {
    this.Width = width;
    this.Height = height;
    this.BlocksWide = (width + BlockSize - 1) / BlockSize;
    this.BlocksHigh = (height + BlockSize - 1) / BlockSize;
    this.Words = words;
    this._contextShift = words == null ? 2 : 0;
  }

  /// <summary>The size of the component buffer: three bytes a pixel at every depth.</summary>
  public int Bytes => this.Width * this.Height * 3;

  /// <summary>The size of a stored key frame's picture: two bytes a pixel at 16 bits, three otherwise.</summary>
  public int StoredBytes => this.Width * this.Height * (this.Words == null ? 3 : 2);

  /// <summary>Every model back to its start; the increments are kept.</summary>
  public void ResetModels() {
    foreach (var set in (SclsModel[][])[this.C0, this.C1, this.C2, this.Run])
      foreach (var model in set)
        model.Reset();
    foreach (var model in (SclsModel[])[this.Fill, this.BlockType, this.BlockRun, this.Bound, this.Sx1, this.Sy1, this.Sx2, this.Sy2, this.Mvx, this.Mvy])
      model.Reset();
  }

  /// <summary>The increments a key frame starting with byte 0 selects.</summary>
  public void SelectSmallIncrements() => (this.P0, this.P1, this.P2, this.P3) = (1, 10, 10, 1);

  /// <summary>The model a pixel's run is coded with, from the context its colour left.</summary>
  public SclsModel RunModel => this.Run[this.Cx + ((this.Cx1 >> 1) & 0x7C0)];

  /// <summary>Sets the context a copied colour leaves.</summary>
  public void AfterCopiedColour(byte c1, byte c2) {
    this.Cx1 = ((c1 >> this._contextShift) & 63) << 6;
    this.Cx = c2 >> this._contextShift;
  }

  /// <summary>Advances the context over one coded colour component.</summary>
  public void AfterComponent(int value) {
    this.Cx1 = (this.Cx & 63) << 6;
    this.Cx = value >> this._contextShift;
  }

  private static SclsModel[] _Many(int count, int symbols) {
    var models = new SclsModel[count];
    for (var i = 0; i < count; ++i)
      models[i] = new(symbols);
    return models;
  }
}

/// <summary>
/// The three bit fields a 16-bit SCLS stream codes: masks in stream-format order (red, green, blue
/// for the usual masks), each field's shift and width.
/// </summary>
internal sealed class SclsWordLayout {

  /// <summary>The masks the vendor's encoder writes for a <c>BI_RGB</c> source: 5-5-5.</summary>
  public static readonly SclsWordLayout Rgb555 = new(0x7C00, 0x03E0, 0x001F);

  public readonly uint[] Masks;
  public readonly int[] Shifts = new int[3];
  public readonly int[] Widths = new int[3];

  /// <summary>Builds the layout; a mask that is 0 or wider than eight bits is refused.</summary>
  public SclsWordLayout(uint mask0, uint mask1, uint mask2) {
    this.Masks = [mask0, mask1, mask2];
    for (var i = 0; i < 3; ++i) {
      var mask = this.Masks[i];
      if (mask == 0 || mask > 0xFFFF)
        throw new NotSupportedException($"An SCLS 16-bit stream states the mask 0x{mask:X}; a mask must be a non-empty field of a 16-bit word.");
      this.Shifts[i] = BitOperations.TrailingZeroCount(mask);
      if ((mask >> this.Shifts[i]) > 0xFF)
        throw new NotSupportedException($"An SCLS 16-bit stream states the mask 0x{mask:X}; fields wider than eight bits do not fit its models.");
      this.Widths[i] = 32 - BitOperations.LeadingZeroCount(mask >> this.Shifts[i]);
    }
  }

  /// <summary>Splits a pixel word into its three components.</summary>
  public void Split(int word, Span<byte> components) {
    for (var i = 0; i < 3; ++i)
      components[i] = (byte)((word & this.Masks[i]) >> this.Shifts[i]);
  }

  /// <summary>A component widened to eight bits by repeating its bits.</summary>
  public byte Widen(int field, byte value) {
    var width = this.Widths[field];
    if (width >= 8)
      return value;

    int wide = 0, bits = 0;
    for (; bits < 8; bits += width)
      wide = wide << width | value;
    return (byte)(wide >> (bits - 8));
  }
}
