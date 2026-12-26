using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FileFormat.Core;

namespace FileFormat.DiabloCel;

/// <summary>A Diablo / Hellfire CEL sprite (<c>.cel</c>): run-length frames with transparency, or level tiles.</summary>
/// <remarks>
/// A frame table (count, offsets, file size), or a list of such tables for a sprite with one
/// group a direction. Frames are stored bottom line first; widths come from the frame header or
/// from the runs. The palette is a separate <c>.pal</c>. See SPEC.md.
/// </remarks>
public sealed class DiabloCelFile
  : IImageFormatReader<DiabloCelFile>, IImageToRawImage<DiabloCelFile>, IImageFromRawImage<DiabloCelFile>,
    IImageFormatWriter<DiabloCelFile>, IMultiImageFileFormat<DiabloCelFile> {

  static string IImageFormatMetadata<DiabloCelFile>.PrimaryExtension => ".cel";
  static string[] IImageFormatMetadata<DiabloCelFile>.FileExtensions => [".cel"];
  static FormatCapability IImageFormatMetadata<DiabloCelFile>.Capabilities => FormatCapability.MultiImage;
  static DiabloCelFile IImageFormatReader<DiabloCelFile>.FromSpan(ReadOnlySpan<byte> data) => DiabloCelReader.FromSpan(data);
  static DiabloCelFile IImageFormatReader<DiabloCelFile>.FromFile(FileInfo file) => DiabloCelReader.FromFile(file);
  static byte[] IImageFormatWriter<DiabloCelFile>.ToBytes(DiabloCelFile file) => DiabloCelWriter.ToBytes(file);

  static VideoMode[] IImageFormatMetadata<DiabloCelFile>.VideoModes => [
    new("Default", [(new IntegerRange(1, 4096), new IntegerRange(1, 4096))], [256])
  ];

  /// <summary>No signature: the frame table must end at the end of the file and every frame must decode.</summary>
  static bool? IImageFormatMetadata<DiabloCelFile>.MatchesContent(ReadOnlySpan<byte> data) => DiabloCelReader.IsValid(data);

  /// <summary>The frames of each group; one group unless <see cref="Grouped"/>.</summary>
  public IReadOnlyList<IReadOnlyList<DiabloFrame>> Groups { get; init; } = [];

  /// <summary>Whether the file starts with a list of group offsets.</summary>
  public bool Grouped { get; init; }

  /// <summary>256 RGB colours, or null when no palette was found.</summary>
  public byte[]? Palette { get; init; }

  /// <summary>For a level tile CEL read with its <c>.min</c> (and <c>.til</c>), the sub-tiles and tiles; null otherwise.</summary>
  public DiabloLevel? Level { get; init; }

  /// <summary>Every frame, group after group.</summary>
  public IReadOnlyList<DiabloFrame> Frames => this.Groups.SelectMany(g => g).ToList();

  public static int ImageCount(DiabloCelFile file) => file.Groups.Sum(g => g.Count) + (file.Level?.SubTiles.Count ?? 0) + (file.Level?.Tiles.Count ?? 0);

  public static RawImage ToRawImage(DiabloCelFile file) => ToRawImage(file, 0);

  /// <summary>One frame, or after the frames a level's sub-tile or tile; without a palette the VGA default stands in (see SPEC.md).</summary>
  public static RawImage ToRawImage(DiabloCelFile file, int index) {
    ArgumentOutOfRangeException.ThrowIfNegative(index);
    ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(index, ImageCount(file));
    var frames = file.Frames;
    if (index < frames.Count)
      return DiabloSpriteReader.ToRawImage(frames[index], file.Palette);

    // After the frames: the level's sub-tiles, then its tiles.
    var level = file.Level!;
    index -= frames.Count;
    return DiabloSpriteReader.ToRawImage(index < level.SubTiles.Count ? level.DrawSubTile(index, frames) : level.DrawTile(index - level.SubTiles.Count, frames), file.Palette);
  }

  /// <summary>A one-frame CEL with a frame header; the palette is written beside it.</summary>
  public static DiabloCelFile FromRawImage(RawImage image) {
    var (frame, palette) = DiabloSpriteReader.FromRawImage(image);
    return new() { Groups = [[frame]], Palette = palette };
  }

  /// <summary>Writes the palette as a 768-byte <c>.pal</c> of the sprite's own name, and a level's <c>.min</c> and <c>.til</c>.</summary>
  static void IImageFormatWriter<DiabloCelFile>.WriteCompanions(DiabloCelFile file, FileInfo target) {
    ArgumentNullException.ThrowIfNull(target);
    if (file.Palette is { Length: 768 } palette)
      File.WriteAllBytes(Path.ChangeExtension(target.FullName, ".pal"), palette);

    if (file.Level is not { } level)
      return;

    File.WriteAllBytes(Path.ChangeExtension(target.FullName, ".min"), level.ToMin(file.Frames));
    if (level.Tiles.Count > 0)
      File.WriteAllBytes(Path.ChangeExtension(target.FullName, ".til"), level.ToTil());
  }
}
