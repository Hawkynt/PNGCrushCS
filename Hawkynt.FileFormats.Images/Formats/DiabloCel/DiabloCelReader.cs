using System;
using System.IO;
using FileFormat.Core;

namespace FileFormat.DiabloCel;

/// <summary>Reads Diablo CEL sprites.</summary>
public static class DiabloCelReader {

  /// <summary>Reads the sprite, a palette beside it (see SPEC.md for the names tried) and, for a level tile CEL, the <c>.min</c> and <c>.til</c> of its name.</summary>
  public static DiabloCelFile FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    if (!file.Exists)
      throw new FileNotFoundException("CEL file not found.", file.FullName);

    var data = File.ReadAllBytes(file.FullName);
    var sprite = FromSpan(data);
    var palette = DiabloSpriteReader.FindPalette(file);

    // A level tile CEL: the MIN beside it names each frame's type, and its sub-tiles and tiles become pictures too.
    if (!sprite.Grouped && DiabloLevel.FindBeside(file, sprite.Frames.Count) is { } level
        && DiabloSpriteReader.Read(data, cl2: false, validateOnly: false, out _, level.FrameTypes()) is { } typed
        && typed.Groups[0].TrueForAll(f => f.LevelType != null))
      return new() { Groups = typed.Groups, Grouped = false, Palette = palette, Level = level };

    return new() { Groups = sprite.Groups, Grouped = sprite.Grouped, Palette = palette };
  }

  public static DiabloCelFile FromStream(Stream stream) => FromSpan(StreamBytes.ReadAll(stream));

  public static DiabloCelFile FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return FromSpan(data);
  }

  public static DiabloCelFile FromSpan(ReadOnlySpan<byte> data) {
    var result = DiabloSpriteReader.Read(data, cl2: false, validateOnly: false, out var error) ?? throw new InvalidDataException(error);
    return new() { Groups = result.Groups, Grouped = result.Grouped };
  }

  public static bool IsValid(ReadOnlySpan<byte> data) => DiabloSpriteReader.Read(data, cl2: false, validateOnly: true, out _) != null;
}
