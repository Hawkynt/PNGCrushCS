using System;
using System.IO;
using FileFormat.Core;

namespace FileFormat.DiabloCel;

/// <summary>Reads Diablo CEL sprites.</summary>
public static class DiabloCelReader {

  /// <summary>Reads the sprite and a palette beside it (see SPEC.md for the names tried).</summary>
  public static DiabloCelFile FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    if (!file.Exists)
      throw new FileNotFoundException("CEL file not found.", file.FullName);

    var sprite = FromSpan(File.ReadAllBytes(file.FullName));
    return new() { Groups = sprite.Groups, Grouped = sprite.Grouped, Palette = DiabloSpriteReader.FindPalette(file) };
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
