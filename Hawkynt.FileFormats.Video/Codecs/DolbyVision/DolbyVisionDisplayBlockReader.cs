using System;
using System.Collections.Generic;
using System.IO;
using FileFormat.Codecs.H265;

namespace FileFormat.Codecs.DolbyVision;

/// <summary>Reads the display metadata blocks by a table of their fields.</summary>
internal static class DolbyVisionDisplayBlockReader {

  /// <summary>More blocks than any stream may hold, so that a damaged count cannot ask for endless ones.</summary>
  private const int _MAX_BLOCKS = 32;

  /// <param name="Name">The name of the field.</param>
  /// <param name="Bits">Its width; negative where it is signed.</param>
  /// <param name="From">The shortest block, in bytes, that holds the field.</param>
  private readonly record struct _Field(string Name, int Bits, int From = 0);

  private static readonly Dictionary<int, _Field[]> _Levels = new() {
    [1] = [new("min_pq", 12), new("max_pq", 12), new("avg_pq", 12)],
    [2] = [.. _Trims("target_max_pq", 12), new("ms_weight", -13)],
    [3] = [new("min_pq_offset", 12), new("max_pq_offset", 12), new("avg_pq_offset", 12)],
    [4] = [new("anchor_pq", 12), new("anchor_power", 12)],
    [5] = [new("left_offset", 13), new("right_offset", 13), new("top_offset", 13), new("bottom_offset", 13)],
    [6] = [new("max_luminance", 16), new("min_luminance", 16), new("max_cll", 16), new("max_fall", 16)],
    [8] = [
      .. _Trims("target_display_index", 8), new("ms_weight", 12),
      new("target_mid_contrast", 12, 12), new("clip_trim", 12, 13),
      .. _Numbered("saturation_vector_field", 6, 8, 19), .. _Numbered("hue_vector_field", 6, 8, 25),
    ],
    [9] = [new("source_primary_index", 8), .. _Primaries("source_display_primaries", 17)],
    [10] = [
      new("target_display_index", 8), new("target_max_pq", 12), new("target_min_pq", 12), new("target_primary_index", 8),
      .. _Primaries("target_display_primaries", 21),
    ],
    [11] = [new("content_type", 8), new("reserved", 3), new("reference_mode_flag", 1), new("whitepoint", 4)],
    [253] = [],
    [254] = [new("dm_mode", 8), new("dm_version_index", 8)],
    [255] = [new("dm_run_mode", 8), new("dm_run_version", 8), .. _Numbered("dm_debug", 4, 8, 0)],
  };

  private static _Field[] _Trims(string first, int bits) => [
    new(first, bits), new("trim_slope", 12), new("trim_offset", 12), new("trim_power", 12),
    new("trim_chroma_weight", 12), new("trim_saturation_gain", 12),
  ];

  private static IEnumerable<_Field> _Numbered(string name, int count, int bits, int from) {
    for (var i = 0; i < count; ++i)
      yield return new(name + i, bits, from);
  }

  private static IEnumerable<_Field> _Primaries(string name, int from) {
    foreach (var colour in (string[])["r", "g", "b", "wp"])
      foreach (var axis in (string[])["x", "y"])
        yield return new($"{name}_{colour}{axis}", -16, from);
  }

  /// <summary>Reads one list of blocks, which begins with their number.</summary>
  /// <param name="reader">Where the list begins.</param>
  /// <param name="end">The bit the metadata ends at.</param>
  /// <param name="target">What the blocks are added to.</param>
  internal static void Read(ref H265BitReader reader, int end, List<DolbyVisionDisplayBlock> target) {
    var count = reader.ReadUnsignedExpGolomb();
    if (count > _MAX_BLOCKS)
      throw new InvalidDataException($"The Dolby Vision metadata states {count} display blocks; {_MAX_BLOCKS} at most are possible.");

    reader.AlignToByte();
    for (var i = 0; i < count; ++i) {
      var length = Math.Min(reader.ReadUnsignedExpGolomb(), int.MaxValue >> 5);
      var level = reader.ReadBits(8);
      var next = reader.BitPosition + length * 8;
      if (next > end)
        throw new InvalidDataException($"A Dolby Vision display block of level {level} runs past the end of the metadata.");

      var values = new Dictionary<string, int>();
      if (_Levels.TryGetValue(level, out var fields))
        foreach (var field in fields) {
          if (length < field.From)
            break;

          var bits = Math.Abs(field.Bits);
          if (reader.BitPosition + bits > next)
            throw new InvalidDataException($"A Dolby Vision display block of level {level} is {length} bytes long, too short for its fields.");

          var value = reader.ReadBits(bits);
          values[field.Name] = field.Bits < 0 ? value << (32 - bits) >> (32 - bits) : value;
        }

      target.Add(new(level, values));
      reader.Skip(next - reader.BitPosition);
    }
  }
}
