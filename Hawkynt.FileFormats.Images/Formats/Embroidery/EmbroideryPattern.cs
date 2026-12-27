using System;
using System.Collections.Generic;

namespace FileFormat.Embroidery;

/// <summary>A needle path with the threads it is sewn in: what every stitch-list format reads into.</summary>
/// <remarks>
/// The canvas is the extent of the stitch list together with the start point, the origin every
/// format here counts its moves from, as <see cref="FileFormat.Dst.DstFile"/> frames a DST.
/// </remarks>
public sealed class EmbroideryPattern {

  /// <summary>
  /// The largest canvas, in pixels, a stitch list may need before drawing it is refused rather
  /// than attempted. The same limit the DST reader and <see cref="EmbroideryCanvas"/> draw to.
  /// </summary>
  public const long MaximumCanvasPixels = EmbroideryCanvas.MaximumCanvasPixels;

  /// <summary>The design name, where the file stores one.</summary>
  public string Label { get; init; } = "Untitled";

  /// <summary>The needle path, Y pointing down.</summary>
  public IReadOnlyList<EmbroideryStitch> Stitches { get; init; } = [];

  /// <summary>The threads the file names, in the order it names them.</summary>
  public IReadOnlyList<EmbroideryThread> Threads { get; init; } = [];

  /// <summary>Whether the list sews anything at all.</summary>
  public bool Sews {
    get {
      foreach (var stitch in this.Stitches)
        if (stitch.Command is EmbroideryCommand.Stitch or EmbroideryCommand.SequinEject)
          return true;

      return false;
    }
  }

  /// <summary>The leftmost column of the canvas.</summary>
  public int MinX => this._Bounds().MinX;

  /// <summary>The top row of the canvas.</summary>
  public int MinY => this._Bounds().MinY;

  /// <summary>The rightmost column of the canvas.</summary>
  public int MaxX => this._Bounds().MaxX;

  /// <summary>The bottom row of the canvas.</summary>
  public int MaxY => this._Bounds().MaxY;

  /// <summary>The canvas width the drawn path needs.</summary>
  public int Width => checked(this.MaxX - this.MinX + 1);

  /// <summary>The canvas height the drawn path needs.</summary>
  public int Height => checked(this.MaxY - this.MinY + 1);

  /// <summary>
  /// Draws the pattern by <see cref="EmbroideryRendering.StopAsColorBlock"/>: a stop moves on to the
  /// next thread, as pyembroidery's colour blocks do, and a needle change picks that needle's thread.
  /// </summary>
  /// <param name="formatName">The format's name, for the messages.</param>
  public FileFormat.Core.RawImage ToRawImage(string formatName)
    => EmbroideryCanvas.Render(this.Stitches, this.Threads, formatName, EmbroideryRendering.StopAsColorBlock);

  /// <summary>Refuses a pattern that sews nothing or would need a canvas past <see cref="MaximumCanvasPixels"/>.</summary>
  /// <param name="formatName">The format's name, for the message.</param>
  /// <exception cref="System.IO.InvalidDataException">The pattern cannot be drawn.</exception>
  public EmbroideryPattern Validated(string formatName) {
    if (!this.Sews)
      throw new System.IO.InvalidDataException($"{formatName} carries no stitches.");
    if ((long)this.Width * this.Height > MaximumCanvasPixels)
      throw new System.IO.InvalidDataException(
        $"{formatName} design spans {this.Width}x{this.Height} units, more than the {MaximumCanvasPixels} pixels this reader draws.");

    return this;
  }

  private (int MinX, int MinY, int MaxX, int MaxY) _Bounds() {
    if (this._bounds is { } known && ReferenceEquals(known.Source, this.Stitches))
      return known.Bounds;

    var bounds = EmbroideryCanvas.Frame(this.Stitches);
    this._bounds = (this.Stitches, bounds);
    return bounds;
  }

  private (IReadOnlyList<EmbroideryStitch> Source, (int MinX, int MinY, int MaxX, int MaxY) Bounds)? _bounds;
}
