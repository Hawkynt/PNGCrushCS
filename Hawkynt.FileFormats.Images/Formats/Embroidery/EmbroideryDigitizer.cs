using System;
using System.Collections.Generic;
using FileFormat.Core;
using FileFormat.Dst;

namespace FileFormat.Embroidery;

/// <summary>Turns a raster into a stitch plan, and moves stitch lists between this model and DST's.</summary>
/// <remarks>
/// The plan is the DST writer's (<see cref="DstRasterDigitizer"/>): one sewn segment per same-colour
/// run, one colour block per thread. A format that changes colour by needle rather than by colour
/// change gets a needle change to needle n before the n-th block, the first included.
/// </remarks>
internal static class EmbroideryDigitizer {

  public static EmbroideryPattern FromRawImage(RawImage image, bool needles) {
    var dst = DstRasterDigitizer.FromRawImage(image);
    var threads = new List<EmbroideryThread>(dst.Threads.Count);
    foreach (var thread in dst.Threads)
      threads.Add(new(thread.Color, thread.Description, thread.Catalog));

    var stitches = new List<EmbroideryStitch>(dst.Stitches.Count + 1);
    var needle = 1;
    if (needles)
      stitches.Add(new(0, 0, EmbroideryCommand.NeedleSet, needle));

    foreach (var stitch in dst.Stitches)
      stitches.Add(needles && stitch.Command == DstCommand.ColorChange
        ? new(stitch.X, stitch.Y, EmbroideryCommand.NeedleSet, ++needle)
        : new(stitch.X, stitch.Y, (EmbroideryCommand)(int)stitch.Command));

    return new EmbroideryPattern { Label = dst.Label, Stitches = stitches, Threads = threads };
  }

  /// <summary>The pattern as a DST stitch list: needle changes and stops become colour changes.</summary>
  public static DstFile ToDst(EmbroideryPattern pattern) {
    ArgumentNullException.ThrowIfNull(pattern);
    var stitches = new List<DstStitch>(pattern.Stitches.Count);
    var first = true;
    foreach (var stitch in pattern.Stitches) {
      var command = stitch.Command switch {
        EmbroideryCommand.Stitch => DstCommand.Stitch,
        EmbroideryCommand.Jump => DstCommand.Jump,
        EmbroideryCommand.Trim => DstCommand.Trim,
        EmbroideryCommand.End => DstCommand.End,
        EmbroideryCommand.SequinMode => DstCommand.SequinMode,
        EmbroideryCommand.SequinEject => DstCommand.SequinEject,
        EmbroideryCommand.ColorChange or EmbroideryCommand.Stop or EmbroideryCommand.NeedleSet => DstCommand.ColorChange,
        _ => throw new ArgumentException($"Stitch command {stitch.Command} has no DST record.", nameof(pattern)),
      };

      // A needle change before anything is sewn picks the first thread; it is not a change.
      if (first && stitch.Command == EmbroideryCommand.NeedleSet)
        continue;
      if (stitch.Command is EmbroideryCommand.Stitch or EmbroideryCommand.SequinEject)
        first = false;

      stitches.Add(new(stitch.X, stitch.Y, command));
    }

    var threads = new List<DstThread>(pattern.Threads.Count);
    foreach (var thread in pattern.Threads)
      threads.Add(new(thread.Color, thread.Description, thread.Catalog));

    return new DstFile { Label = pattern.Label, Stitches = stitches, Threads = threads };
  }
}
