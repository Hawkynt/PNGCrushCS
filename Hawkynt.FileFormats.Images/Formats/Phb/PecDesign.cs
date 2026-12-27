using System;
using System.Collections.Generic;
using System.Globalization;
using FileFormat.Dst;
using FileFormat.Pes;

namespace FileFormat.Phb;

/// <summary>What PHB and PHC, the Brother formats that embed a PEC stitch block, do after reading it.</summary>
internal static class PecDesign {

  /// <summary>A thread of the Brother chart, its index as its catalogue number, as pyembroidery names it.</summary>
  public static DstThread Thread(int index) => new(PesThreadChart.Colors[index & 0xFF], string.Empty, index.ToString(CultureInfo.InvariantCulture));

  /// <summary>
  /// pyembroidery's <c>interpolate_duplicate_color_as_stop</c>: where a colour change leads to the
  /// same thread as the block before it, the thread is dropped from the list and the change becomes
  /// a stop.
  /// </summary>
  /// <remarks>Threads are the same when they name the same chart entry.</remarks>
  public static void DuplicateColorsAsStops(List<DstStitch> stitches, List<DstThread> threads) {
    var thread = 0;
    var blockStarts = true;
    var lastChange = -1;
    for (var position = 0; position < stitches.Count; ++position) {
      var command = stitches[position].Command;
      if (command == DstCommand.Stitch) {
        if (!blockStarts)
          continue;

        if (lastChange >= 0 && thread != 0) {
          // pyembroidery stops at the first block it has no thread to compare.
          if (thread >= threads.Count)
            return;

          if (threads[thread - 1].Catalog == threads[thread].Catalog) {
            threads.RemoveAt(thread);
            stitches[lastChange] = stitches[lastChange] with { Command = DstCommand.Stop };
          } else {
            ++thread;
          }
        } else {
          ++thread;
        }

        blockStarts = false;
      } else if (command is DstCommand.ColorChange or DstCommand.NeedleSet) {
        blockStarts = true;
        lastChange = position;
      }
    }
  }
}
