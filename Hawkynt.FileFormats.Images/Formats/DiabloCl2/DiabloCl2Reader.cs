using System;
using System.IO;
using FileFormat.Core;
using FileFormat.DiabloCel;

namespace FileFormat.DiabloCl2;

/// <summary>Reads Diablo CL2 sprites.</summary>
public static class DiabloCl2Reader {

  /// <summary>Reads the sprite and a palette beside it (see SPEC.md for the names tried).</summary>
  public static DiabloCl2File FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    if (!file.Exists)
      throw new FileNotFoundException("CL2 file not found.", file.FullName);

    var sprite = FromSpan(File.ReadAllBytes(file.FullName));
    return new() { Groups = sprite.Groups, Grouped = sprite.Grouped, Palette = DiabloSpriteReader.FindPalette(file) };
  }

  public static DiabloCl2File FromStream(Stream stream) => FromSpan(StreamBytes.ReadAll(stream));

  public static DiabloCl2File FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return FromSpan(data);
  }

  public static DiabloCl2File FromSpan(ReadOnlySpan<byte> data) {
    var result = DiabloSpriteReader.Read(data, cl2: true, validateOnly: false, out var error) ?? throw new InvalidDataException(error);
    return new() { Groups = result.Groups, Grouped = result.Grouped };
  }

  public static bool IsValid(ReadOnlySpan<byte> data) => DiabloSpriteReader.Read(data, cl2: true, validateOnly: true, out _) != null;
}
