namespace FileFormat.JpegXs;

/// <summary>One wavelet band of one component: where its coefficients stand and how strongly they are weighted.</summary>
/// <param name="Component">The component the band belongs to.</param>
/// <param name="LevelX">Horizontal decomposition level, 0 for a component that is not transformed.</param>
/// <param name="LevelY">Vertical decomposition level of the component, 0 for a purely horizontal band.</param>
/// <param name="HighX">Whether the band holds horizontal high-pass coefficients.</param>
/// <param name="HighY">Whether the band holds vertical high-pass coefficients.</param>
/// <param name="Width">Coefficients per line over the whole picture.</param>
/// <param name="Height">Lines over the whole picture.</param>
/// <param name="PrecinctWidth">Coefficients per line of a full precinct.</param>
/// <param name="PrecinctHeight">Lines of a full precinct.</param>
/// <param name="Gain">The weight table's gain.</param>
/// <param name="Priority">The weight table's refinement priority.</param>
/// <param name="RefreshGain">The gain while the band is refreshed.</param>
/// <param name="RefreshPriority">The refinement priority while the band is refreshed.</param>
/// <remarks>
/// Coefficients are kept in place, interleaved as the lifting leaves them, so a band is a grid of
/// samples in its component's plane rather than a plane of its own.
/// </remarks>
internal readonly record struct JpegXsBand(
  int Component, int LevelX, int LevelY, bool HighX, bool HighY,
  int Width, int Height, int PrecinctWidth, int PrecinctHeight, int Gain, int Priority,
  int RefreshGain, int RefreshPriority) {

  public int StepX => 1 << this.LevelX;
  public int StepY => 1 << this.LevelY;
  public int OffsetX => this.HighX ? 1 << (this.LevelX - 1) : 0;
  public int OffsetY => this.HighY ? 1 << (this.LevelY - 1) : 0;

  /// <summary>Coefficients of a precinct line, fewer at the right edge.</summary>
  public int ColumnsIn(int precinctX) => int.Clamp(this.Width - precinctX * this.PrecinctWidth, 0, this.PrecinctWidth);

  /// <summary>Lines of a precinct, fewer at the bottom edge.</summary>
  public int LinesIn(int precinctY) => int.Clamp(this.Height - precinctY * this.PrecinctHeight, 0, this.PrecinctHeight);
}
