using System;
using System.Collections.Generic;

namespace FileFormat.Embroidery;

/// <summary>The clean-ups pyembroidery applies to a stitch list after reading some formats.</summary>
/// <remarks>
/// Converted from pyembroidery 1.5.1 <c>EmbPattern.py</c> (MIT, see THIRD-PARTY-NOTICE.pyembroidery.txt):
/// <c>interpolate_trims</c> and <c>interpolate_duplicate_color_as_stop</c>. A reader that applies
/// the same clean-up as pyembroidery's reader of its format produces the same stitch list entry
/// for entry.
/// </remarks>
public static class EmbroideryInterpolation {

  /// <summary>
  /// Inserts a trim in front of each run of jumps that is long enough to need one, and drops runs of
  /// jumps that end where they started.
  /// </summary>
  /// <param name="stitches">The list, changed in place.</param>
  /// <param name="jumpsToRequireTrim">A run of this many jumps gets a trim, or null for no such rule.</param>
  /// <param name="distanceToRequireTrim">A run moving further than this on either axis gets a trim, or null.</param>
  /// <param name="clipping">Whether runs of jumps with no net displacement are removed.</param>
  public static void InterpolateTrims(List<EmbroideryStitch> stitches, int? jumpsToRequireTrim, double? distanceToRequireTrim, bool clipping) {
    ArgumentNullException.ThrowIfNull(stitches);
    var i = -1;
    var ie = stitches.Count - 1;
    double x = 0, y = 0;
    var jumpCount = 0;
    var jumpStart = 0;
    double jumpDx = 0, jumpDy = 0;
    var jumping = false;
    var trimmed = true;

    while (i < ie) {
      ++i;
      var stitch = stitches[i];
      var dx = stitch.X - x;
      var dy = stitch.Y - y;
      x = stitch.X;
      y = stitch.Y;
      var command = stitch.Command;
      if (command is EmbroideryCommand.Stitch or EmbroideryCommand.SequinEject) {
        trimmed = false;
        jumping = false;
      } else if (command is EmbroideryCommand.ColorChange or EmbroideryCommand.Trim) {
        trimmed = true;
        jumping = false;
      }

      if (command != EmbroideryCommand.Jump)
        continue;

      if (!jumping) {
        jumpDx = 0;
        jumpDy = 0;
        jumpCount = 0;
        jumpStart = i;
        jumping = true;
      }

      ++jumpCount;
      jumpDx += dx;
      jumpDy += dy;
      if (!trimmed
          && (jumpCount == jumpsToRequireTrim
              || distanceToRequireTrim is { } distance && (Math.Abs(jumpDy) > distance || Math.Abs(jumpDx) > distance))) {
        // pyembroidery's trim(position=...): relative (0, 0) to the entry before, or the origin.
        var (tx, ty) = jumpStart == 0 ? (0d, 0d) : (stitches[jumpStart - 1].X, stitches[jumpStart - 1].Y);
        stitches.Insert(jumpStart, new(tx, ty, EmbroideryCommand.Trim));
        ++jumpStart;
        ++i;
        ++ie;
        trimmed = true;
      }

      if (clipping && jumpDx == 0 && jumpDy == 0) {
        stitches.RemoveRange(jumpStart, i + 1 - jumpStart);
        i = jumpStart - 1;
        ie = stitches.Count - 1;
      }
    }
  }

  /// <summary>
  /// Turns a colour change into a stop where the thread after it is the same as the thread before
  /// it, and drops the repeated thread from the list.
  /// </summary>
  /// <param name="stitches">The list, changed in place.</param>
  /// <param name="threads">The threads of the colour blocks, changed in place.</param>
  public static void InterpolateDuplicateColorAsStop(List<EmbroideryStitch> stitches, List<EmbroideryThread> threads) {
    ArgumentNullException.ThrowIfNull(stitches);
    ArgumentNullException.ThrowIfNull(threads);
    var threadIndex = 0;
    var initColor = true;
    int? lastChange = null;

    for (var position = 0; position < stitches.Count; ++position) {
      var command = stitches[position].Command;
      if (command == EmbroideryCommand.Stitch) {
        if (!initColor)
          continue;

        if (lastChange is { } change && threadIndex != 0) {
          if (threadIndex >= threads.Count)
            return; // pyembroidery: non-existent threads cannot double.

          if (threads[threadIndex - 1] == threads[threadIndex]) {
            threads.RemoveAt(threadIndex);
            stitches[change] = stitches[change] with { Command = EmbroideryCommand.Stop };
          } else
            ++threadIndex;
        } else
          ++threadIndex;

        initColor = false;
      } else if (command == EmbroideryCommand.ColorChange) {
        initColor = true;
        lastChange = position;
      }
    }
  }
}
