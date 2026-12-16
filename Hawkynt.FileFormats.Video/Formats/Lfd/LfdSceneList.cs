using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;

namespace FileFormat.Lfd;

/// <summary>A CUTSCENE.LST entry with its external playback clock and game navigation metadata.</summary>
public sealed record LfdScene(int Id, string Archive, string Film, int Speed, int Next, int Skip, int MusicSequence, int MusicVolume);

/// <summary>Reads Dark Forces scene-list metadata separately from binary LFD resources.</summary>
public static class LfdSceneList {

  /// <summary>Parses a version 1.0 scene list, refusing duplicate IDs and invalid counts.</summary>
  public static IReadOnlyList<LfdScene> Parse(string text) {
    ArgumentNullException.ThrowIfNull(text);
    using var reader = new StringReader(text);
    var version = _Tokens(reader);
    if (version is not { Length: 2 } || !version[0].Equals("CUT", StringComparison.OrdinalIgnoreCase) || version[1] != "1.0")
      throw new InvalidDataException("A Dark Forces CUTSCENE.LST needs a CUT 1.0 header.");

    var count = _Tokens(reader);
    if (count is not { Length: 2 } || !count[0].Equals("CUTS", StringComparison.OrdinalIgnoreCase)
        || !_Integer(count[1], out var expected) || expected < 0)
      throw new InvalidDataException("The Dark Forces CUTSCENE.LST scene count is invalid.");

    var scenes = new List<LfdScene>();
    var ids = new HashSet<int>();
    while (_Tokens(reader) is { } fields) {
      // A colon may be separated from its number by whitespace.
      if (fields.Length != 9 || fields[1] != ":" || !_Integer(fields[0], out var id) || id < 0
          || !_Integer(fields[4], out var speed) || speed is < 5 or > 20
          || !_Integer(fields[5], out var next) || !_Integer(fields[6], out var skip)
          || !_Integer(fields[7], out var sequence) || !_Integer(fields[8], out var volume)
          || !ids.Add(id))
        throw new InvalidDataException($"Invalid Dark Forces CUTSCENE.LST entry '{string.Join(" ", fields)}'.");

      scenes.Add(new(id, fields[2], fields[3], speed, next, skip, sequence, volume));
    }

    if (scenes.Count != expected)
      throw new InvalidDataException("The Dark Forces CUTSCENE.LST scene count does not match the entries.");

    return scenes.AsReadOnly();
  }

  /// <summary>Finds the declared speed for an archive/FILM pair, refusing inconsistent duplicates.</summary>
  public static int? FindRate(IReadOnlyList<LfdScene> scenes, string archive, string film) {
    ArgumentNullException.ThrowIfNull(scenes);
    var archiveName = _Stem(archive);
    var filmName = _Stem(film);
    int? rate = null;
    foreach (var scene in scenes) {
      if (!string.Equals(_Stem(scene.Archive), archiveName, StringComparison.OrdinalIgnoreCase)
          || !string.Equals(_Stem(scene.Film), filmName, StringComparison.OrdinalIgnoreCase))
        continue;

      if (rate is { } previous && previous != scene.Speed)
        throw new InvalidDataException($"Dark Forces CUTSCENE.LST declares conflicting rates for '{archive}' / '{film}'.");

      rate = scene.Speed;
    }

    return rate;
  }

  private static string _Stem(string name) => Path.GetFileNameWithoutExtension(name.Replace('\\', '/'));

  private static bool _Integer(string text, out int value)
    => int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out value);

  private static string[]? _Tokens(StringReader reader) {
    while (reader.ReadLine() is { } line) {
      var comment = line.IndexOf('#');
      var slashComment = line.IndexOf("//", StringComparison.Ordinal);
      if (slashComment >= 0 && (comment < 0 || slashComment < comment))
        comment = slashComment;

      if (comment >= 0)
        line = line[..comment];

      var fields = line.Replace(":", " : ").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
      if (fields.Length != 0)
        return fields;
    }

    return null;
  }
}
