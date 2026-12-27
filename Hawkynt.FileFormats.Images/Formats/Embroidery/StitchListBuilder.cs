using System.Collections.Generic;
using System.IO;

namespace FileFormat.Embroidery;

/// <summary>Collects a stitch list from relative moves, the way pyembroidery's <c>EmbPattern</c> does.</summary>
/// <remarks>
/// Every reader here is a conversion of a pyembroidery reader, and those readers speak to the
/// pattern through <c>stitch</c>, <c>move</c>, <c>trim</c>, <c>stop</c>, <c>color_change</c>,
/// <c>needle_change</c> and <c>end</c>, each a move relative to the last entry. Keeping the same
/// vocabulary keeps each conversion line for line comparable with its source.
/// </remarks>
internal sealed class StitchListBuilder {

  private readonly List<EmbroideryStitch> _stitches = [];
  private long _x;
  private long _y;

  public List<EmbroideryStitch> Stitches => this._stitches;

  public int Count => this._stitches.Count;

  public void Stitch(long dx, long dy) => this.Add(EmbroideryCommand.Stitch, dx, dy);

  public void Move(long dx, long dy) => this.Add(EmbroideryCommand.Jump, dx, dy);

  public void Trim(long dx = 0, long dy = 0) => this.Add(EmbroideryCommand.Trim, dx, dy);

  public void Stop(long dx = 0, long dy = 0) => this.Add(EmbroideryCommand.Stop, dx, dy);

  public void ColorChange(long dx = 0, long dy = 0) => this.Add(EmbroideryCommand.ColorChange, dx, dy);

  public void NeedleChange(int needle, long dx = 0, long dy = 0) => this.Add(EmbroideryCommand.NeedleSet, dx, dy, needle);

  public void End() => this.Add(EmbroideryCommand.End, 0, 0);

  public void Add(EmbroideryCommand command, long dx, long dy, int needle = 0) {
    var x = this._x + dx;
    var y = this._y + dy;
    if (x is < int.MinValue or > int.MaxValue || y is < int.MinValue or > int.MaxValue)
      throw new InvalidDataException("Stitch coordinates overflow the supported integer range.");

    this._x = x;
    this._y = y;
    this._stitches.Add(new((int)x, (int)y, command, needle));
  }
}
