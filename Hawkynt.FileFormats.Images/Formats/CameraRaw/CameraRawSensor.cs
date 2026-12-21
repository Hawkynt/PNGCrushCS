using System;

namespace FileFormat.CameraRaw;

/// <summary>
/// The samples a camera's sensor recorded, undone from whatever compression the maker put them in
/// and otherwise untouched: no black level taken off, no scaling, no white balance.
/// </summary>
/// <remarks>
/// This is the level LibRaw's <c>raw_image</c> works at and what <c>unprocessed_raw</c> writes out,
/// so a decoder here can be held to that tool sample for sample. Everything that turns the mosaic
/// into a picture — the black level, the white point, the colour filter layout, the white balance
/// the camera chose and the part of the sensor that was really exposed — is carried beside the
/// samples rather than applied to them.
/// </remarks>
public sealed class CameraRawSensor {

  /// <summary>Stored width of the sensor area in samples, including any masked border.</summary>
  public int Width { get; init; }

  /// <summary>Stored height of the sensor area in rows, including any masked border.</summary>
  public int Height { get; init; }

  /// <summary>Samples per pixel: 1 for a colour-filter mosaic, 3 or 4 for linear (already demosaiced) data.</summary>
  public int Channels { get; init; } = 1;

  /// <summary>The samples, row by row, <see cref="Channels"/> per pixel.</summary>
  public ushort[] Samples { get; init; } = [];

  /// <summary>How many bits the camera recorded per sample (12, 14, 16, …).</summary>
  public int BitsPerSample { get; init; } = 16;

  /// <summary>Width of the colour filter's repeating cell: 2 for Bayer, 6 for X-Trans, 0 for linear data.</summary>
  public int CfaWidth { get; init; }

  /// <summary>Height of the colour filter's repeating cell.</summary>
  public int CfaHeight { get; init; }

  /// <summary>The filter colour over each cell position, row-major: 0 red, 1 green, 2 blue.</summary>
  public byte[] CfaPattern { get; init; } = [];

  /// <summary>
  /// The black level: one value for every sample, or one per position of the filter cell
  /// (<see cref="CfaWidth"/> × <see cref="CfaHeight"/> values, row-major).
  /// </summary>
  public int[] BlackLevels { get; init; } = [0];

  /// <summary>DNG's BlackLevelDeltaH: an extra black level per sensor column, or <c>null</c>.</summary>
  public float[]? BlackDeltaColumns { get; init; }

  /// <summary>DNG's BlackLevelDeltaV: an extra black level per sensor row, or <c>null</c>.</summary>
  public float[]? BlackDeltaRows { get; init; }

  // Phase One supplies two signed black offsets per row and column, selected by the opposite quadrant split.
  internal short[]? PhaseOneRowBlack { get; init; }
  internal short[]? PhaseOneColumnBlack { get; init; }
  internal int PhaseOneSplitRow { get; init; }
  internal int PhaseOneSplitColumn { get; init; }
  internal ushort[]? DevelopedSamples { get; init; }

  /// <summary>The value a saturated photosite records.</summary>
  public int WhiteLevel { get; init; } = 65535;

  /// <summary>The camera's white balance as multipliers for red, green and blue, or <c>null</c> when it states none.</summary>
  public float[]? WhiteBalance { get; init; }

  /// <summary>
  /// The 3×3 matrix taking CIE XYZ (D65) to the camera's own primaries, row-major, as DNG's
  /// ColorMatrix states it; <c>null</c> where the file carries none.
  /// </summary>
  public float[]? ColorMatrix { get; init; }

  /// <summary>Left edge of the part of the sensor that holds the picture.</summary>
  public int CropLeft { get; init; }

  /// <summary>Top edge of the part of the sensor that holds the picture.</summary>
  public int CropTop { get; init; }

  /// <summary>Width of the part of the sensor that holds the picture; 0 means everything right of <see cref="CropLeft"/>.</summary>
  public int CropWidth { get; init; }

  /// <summary>Height of the part of the sensor that holds the picture; 0 means everything below <see cref="CropTop"/>.</summary>
  public int CropHeight { get; init; }

  /// <summary>
  /// Fujifilm's SuperCCD sensors lay their photosites out at 45 degrees; when this is not zero the
  /// mosaic is stored in that diagonal layout and this many samples of each row belong to the
  /// first diagonal. Rendering turns it back upright.
  /// </summary>
  public int FujiLayoutWidth { get; init; }

  /// <summary>The name of the encoding the samples came out of, e.g. <c>Panasonic v6</c>.</summary>
  public string Codec { get; init; } = string.Empty;

  /// <summary>The sample at a position, for a single-channel mosaic.</summary>
  public ushort this[int x, int y] => this.Samples[y * this.Width + x];

  /// <summary>The filter colour over a sensor position (0 red, 1 green, 2 blue).</summary>
  public int ColorAt(int x, int y)
    => this.CfaWidth <= 0 || this.CfaHeight <= 0
      ? 1
      : this.CfaPattern[(y % this.CfaHeight) * this.CfaWidth + x % this.CfaWidth];

  /// <summary>
  /// Width of the cell <see cref="BlackLevels"/> repeats over; 0 means the colour filter's cell
  /// (DNG's BlackLevelRepeatDim can differ from the filter's).
  /// </summary>
  public int BlackRepeatWidth { get; init; }

  /// <summary>Height of the cell <see cref="BlackLevels"/> repeats over; 0 means the colour filter's cell.</summary>
  public int BlackRepeatHeight { get; init; }

  /// <summary>The black level that applies at a sensor position.</summary>
  public int BlackAt(int x, int y) {
    var levels = this.BlackLevels;
    if (levels.Length == 0)
      return 0;

    var cellWidth = this.BlackRepeatWidth > 0 ? this.BlackRepeatWidth : this.CfaWidth;
    var cellHeight = this.BlackRepeatHeight > 0 ? this.BlackRepeatHeight : this.CfaHeight;
    if (levels.Length == 1 || cellWidth <= 0 || cellHeight <= 0 || levels.Length < cellWidth * cellHeight)
      return levels[0];

    return levels[(y % cellHeight) * cellWidth + x % cellWidth];
  }

  /// <summary>The black level at a sensor position including any per-row and per-column deltas.</summary>
  public float BlackWithDeltasAt(int x, int y) {
    var black = (float)this.BlackAt(x, y);
    if (this.BlackDeltaColumns is { } columns && x < columns.Length)
      black += columns[x];
    if (this.BlackDeltaRows is { } rows && y < rows.Length)
      black += rows[y];
    if (this.PhaseOneRowBlack is { } rowBlack && (uint)y < (uint)this.Height)
      black -= rowBlack[2 * y + (x >= this.PhaseOneSplitColumn ? 1 : 0)];
    if (this.PhaseOneColumnBlack is { } columnBlack && (uint)x < (uint)this.Width)
      black -= columnBlack[2 * x + (y >= this.PhaseOneSplitRow ? 1 : 0)];
    return black;
  }

  /// <summary>The rectangle that holds the picture, with zero sizes resolved against the sensor's.</summary>
  public (int Left, int Top, int Width, int Height) Crop {
    get {
      var left = Math.Clamp(this.CropLeft, 0, Math.Max(0, this.Width - 1));
      var top = Math.Clamp(this.CropTop, 0, Math.Max(0, this.Height - 1));
      var width = this.CropWidth > 0 ? Math.Min(this.CropWidth, this.Width - left) : this.Width - left;
      var height = this.CropHeight > 0 ? Math.Min(this.CropHeight, this.Height - top) : this.Height - top;
      return (left, top, width, height);
    }
  }
}
