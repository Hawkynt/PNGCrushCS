using System.Collections.Generic;
using FileFormat.Core;

namespace FileFormat.Embroidery.Tests;

[TestFixture]
public sealed class EmbroideryCanvasTests {

  [Test]
  [Category("Unit")]
  public void TheFrameHoldsTheStartPointAndRoundsTiesToEven() {
    var stitches = new List<EmbroideryStitch> {
      new(2.5, 3.5, EmbroideryCommand.Stitch), // rounds to (2, 4)
      new(4, 1, EmbroideryCommand.Jump),
    };

    Assert.That(EmbroideryCanvas.Frame(stitches), Is.EqualTo((0, 0, 4, 4)));
  }

  [Test]
  [Category("Unit")]
  public void OnlyStitchesLeaveAMarkAndAColourChangeMovesToTheNextThread() {
    var stitches = new List<EmbroideryStitch> {
      new(0, 0, EmbroideryCommand.Jump),
      new(2, 0, EmbroideryCommand.Stitch),
      new(2, 0, EmbroideryCommand.ColorChange),
      new(2, 2, EmbroideryCommand.Jump),
      new(0, 2, EmbroideryCommand.Stitch),
      new(0, 2, EmbroideryCommand.End),
    };
    var threads = new List<EmbroideryThread> { new(0xFF0000), new(0x0000FF) };

    var picture = EmbroideryCanvas.Render(stitches, threads, "test");

    Assert.That((picture.Width, picture.Height, picture.Format), Is.EqualTo((3, 3, PixelFormat.Rgb24)));
    byte[] red = [0xFF, 0, 0], blue = [0, 0, 0xFF], white = [0xFF, 0xFF, 0xFF];
    byte[] expected = [.. red, .. red, .. red, .. white, .. white, .. white, .. blue, .. blue, .. blue];
    Assert.That(picture.PixelData, Is.EqualTo(expected));
  }

  [Test]
  [Category("Unit")]
  public void AThreadTheFileDoesNotNameIsDrawnFromTheFallbackColours()
    => Assert.That(EmbroideryCanvas.ThreadColor([], 9), Is.EqualTo(EmbroideryCanvas.FallbackColors[9]));

  [Test]
  [Category("Unit")]
  public void ARunOfJumpsLongerThanTheTrimDistanceGetsATrimAndAReturningRunIsClipped() {
    var stitches = new List<EmbroideryStitch> {
      new(0, 0, EmbroideryCommand.Stitch),
      new(50, 0, EmbroideryCommand.Jump),
      new(50, 0, EmbroideryCommand.Stitch),
      new(60, 0, EmbroideryCommand.Jump),
      new(50, 0, EmbroideryCommand.Jump),
      new(50, 5, EmbroideryCommand.Stitch),
    };

    EmbroideryInterpolation.InterpolateTrims(stitches, null, 30, clipping: true);

    Assert.That(stitches, Is.EqualTo(new List<EmbroideryStitch> {
      new(0, 0, EmbroideryCommand.Stitch),
      new(0, 0, EmbroideryCommand.Trim),
      new(50, 0, EmbroideryCommand.Jump),
      new(50, 0, EmbroideryCommand.Stitch),
      new(50, 5, EmbroideryCommand.Stitch),
    }));
  }
}
