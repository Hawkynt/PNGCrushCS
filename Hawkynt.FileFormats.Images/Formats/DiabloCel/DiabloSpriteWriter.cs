using System;
using System.Collections.Generic;
using System.Linq;

namespace FileFormat.DiabloCel;

/// <summary>The frame tables of CEL and CL2.</summary>
internal static class DiabloSpriteWriter {

  public static byte[] ToBytes(IReadOnlyList<IReadOnlyList<DiabloFrame>> groups, bool grouped, bool cl2) {
    if (groups.Count == 0 || groups.Any(g => g.Count == 0))
      throw new ArgumentException("A sprite needs at least one frame in every group.");

    if (!grouped && groups.Count != 1)
      throw new ArgumentException("Several groups need the group list.");

    var tables = new List<byte[]>(groups.Count);
    foreach (var group in groups) {
      var frames = new List<byte[]>(group.Count);
      foreach (var frame in group) {
        if (frame.Width < 1 || frame.Height < 1 || frame.Pixels.Length < frame.Width * frame.Height || frame.Opaque.Length < frame.Width * frame.Height)
          throw new ArgumentException("Frame pixel data does not cover the frame.");

        frames.Add(DiabloSpriteCodec.EncodeWithHeader(frame, cl2));
      }

      tables.Add(DiabloSpriteCodec.WriteTable(frames));
    }

    return grouped ? DiabloSpriteCodec.WriteGroups(tables) : tables[0];
  }
}
