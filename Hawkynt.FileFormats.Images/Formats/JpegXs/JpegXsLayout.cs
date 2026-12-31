using System;
using System.Collections.Generic;
using System.IO;

namespace FileFormat.JpegXs;

/// <summary>How a picture falls into bands, precincts and packets (ISO/IEC 21122-1 Annex B).</summary>
internal sealed class JpegXsLayout {

  /// <summary>The bands that exist, in the order of the weight table and the precinct header.</summary>
  public JpegXsBand[] Bands { get; }

  /// <summary>The packets of a full precinct, in coding order.</summary>
  public JpegXsPacket[] Packets { get; }

  public int PrecinctsAcross { get; }
  public int PrecinctsDown { get; }

  /// <summary>Bytes of a precinct header: with temporal coding two more for the kept picture, and two more bits for every band.</summary>
  public int PrecinctHeaderBytes { get; }

  public JpegXsLayout(JpegXsHeader header) {
    int levelsX = header.LevelsX, levelsY = header.LevelsY;
    var components = header.Components;
    var transformed = components.Length - header.UntransformedComponents;
    var widest = 1;
    foreach (var component in components)
      widest = Math.Max(widest, component.SubsamplingX);

    var precinctWidth = header.PrecinctWidthUnits == 0 ? int.MaxValue : checked((8 * header.PrecinctWidthUnits * widest) << levelsX);
    if (precinctWidth >= header.Width)
      precinctWidth = header.Width;
    this.PrecinctsAcross = (header.Width + precinctWidth - 1) / precinctWidth;
    this.PrecinctsDown = (header.Height + (1 << levelsY) - 1) >> levelsY;

    List<JpegXsBand> bands = [];
    var weights = header.Weights;
    var refresh = header.RefreshWeights ?? weights;
    if (refresh.Length != weights.Length)
      throw new InvalidDataException($"A JPEG XS weight table for refresh has {refresh.Length} bytes, the one it stands in for {weights.Length}.");
    var single = this.PrecinctsAcross == 1;
    JpegXsBand Band(int component, int levelX, int levelY, bool highX, bool highY) {
      if (2 * bands.Count + 2 > weights.Length)
        throw new InvalidDataException($"A JPEG XS weight table of {weights.Length} bytes is too short for its bands.");
      int gain = weights[2 * bands.Count], priority = weights[2 * bands.Count + 1];
      int refreshGain = refresh[2 * bands.Count], refreshPriority = refresh[2 * bands.Count + 1];
      if (gain > 15 || refreshGain > 15)
        throw new InvalidDataException($"A JPEG XS band gain of {Math.Max(gain, refreshGain)} is above 15.");

      var bandWidth = _Count(header.ComponentWidth(component), levelX, highX);
      return new(
        component, levelX, levelY, highX, highY, bandWidth, _Count(header.ComponentHeight(component), levelY, highY),
        single ? bandWidth : precinctWidth / components[component].SubsamplingX >> levelX,
        1 << (levelsY - components[component].SubsamplingY + 1 - levelY), gain, priority, refreshGain, refreshPriority);
    }

    // Every step takes one band from each component. A component with fewer vertical levels has no
    // vertical high-pass band at the coarsest ones, and only a horizontal split in their place.
    List<(int LevelY, int First, int Count)> steps = [];
    void Step(int levelX, int levelY, bool highX, bool highY) {
      var first = bands.Count;
      for (var i = 0; i < transformed; ++i) {
        var own = levelsY - components[i].SubsamplingY + 1;
        if (!highY || levelY <= own)
          bands.Add(Band(i, levelX, Math.Min(levelY, own), highX, highY));
      }
      steps.Add((levelY, first, bands.Count - first));
    }

    Step(levelsX, levelsY, false, false);
    for (var level = levelsX; level > levelsY; --level)
      Step(level, levelsY, true, false);
    var leading = steps.Count;
    for (var level = levelsY; level > 0; --level) {
      Step(level, level, true, false);
      Step(level, level, false, true);
      Step(level, level, true, true);
    }

    for (var i = transformed; i < components.Length; ++i) {
      if (components[i].SubsamplingX != 1 || components[i].SubsamplingY != 1)
        throw new InvalidDataException($"The untransformed JPEG XS component {i} is sub-sampled.");
      bands.Add(Band(i, 0, 0, false, false));
    }

    if (weights.Length != 2 * bands.Count)
      throw new InvalidDataException($"A JPEG XS weight table of {weights.Length} bytes does not go with {bands.Count} bands.");
    if (header.Temporal.RefreshCycles.Length is var cycles && cycles != 0 && cycles != bands.Count)
      throw new InvalidDataException($"The JPEG XS temporal parameters describe {cycles} bands where there are {bands.Count}.");

    List<JpegXsPacket> packets = [];
    void Packet(int first, int count, int line) {
      List<int> members = [], lines = [];
      for (var b = first; b < first + count; ++b) {
        var sy = components[bands[b].Component].SubsamplingY;
        if (line % sy != 0 || line / sy >= bands[b].PrecinctHeight)
          continue;
        members.Add(b);
        lines.Add(line / sy);
      }
      if (members.Count > 0)
        packets.Add(new([.. members], [.. lines]));
    }

    var head = 0;
    for (var s = 0; s < leading; ++s)
      head += steps[s].Count;
    Packet(0, head, 0);
    for (var s = leading; s < steps.Count; s += 3)
      for (var line = 0; line < 1 << (levelsY - steps[s].LevelY); ++line)
        for (var k = 0; k < 3; ++k)
          Packet(steps[s + k].First, steps[s + k].Count, line);

    for (var line = 0; line < 1 << levelsY; ++line)
      for (var i = transformed; i < components.Length; ++i)
        Packet(bands.Count - components.Length + i, 1, line);

    this.Bands = [.. bands];
    this.Packets = [.. packets];
    this.PrecinctHeaderBytes = header.IsTemporal ? 7 + (bands.Count * 4 + 7) / 8 : 5 + (bands.Count * 2 + 7) / 8;
  }

  /// <summary>How many of <paramref name="length"/> samples a level's low or high half takes.</summary>
  private static int _Count(int length, int level, bool high)
    => high ? (length + (1 << (level - 1)) - 1 >> (level - 1)) / 2 : length + (1 << level) - 1 >> level;
}
