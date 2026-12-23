using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FileFormat.Core;
using FileFormat.DiabloCel;

namespace FileFormat.DiabloCl2;

/// <summary>A Diablo / Hellfire CL2 sprite (<c>.cl2</c>): CEL's layout with fill runs, for monsters, players and missiles.</summary>
/// <remarks>
/// The tables of CEL (one, or a list of groups, usually one a direction); every frame has the
/// five-word frame header; transparent runs may continue on the next line. See ../DiabloCel/SPEC.md.
/// </remarks>
public sealed class DiabloCl2File
  : IImageFormatReader<DiabloCl2File>, IImageToRawImage<DiabloCl2File>, IImageFromRawImage<DiabloCl2File>,
    IImageFormatWriter<DiabloCl2File>, IMultiImageFileFormat<DiabloCl2File> {

  static string IImageFormatMetadata<DiabloCl2File>.PrimaryExtension => ".cl2";
  static string[] IImageFormatMetadata<DiabloCl2File>.FileExtensions => [".cl2"];
  static FormatCapability IImageFormatMetadata<DiabloCl2File>.Capabilities => FormatCapability.MultiImage;
  static DiabloCl2File IImageFormatReader<DiabloCl2File>.FromSpan(ReadOnlySpan<byte> data) => DiabloCl2Reader.FromSpan(data);
  static DiabloCl2File IImageFormatReader<DiabloCl2File>.FromFile(FileInfo file) => DiabloCl2Reader.FromFile(file);
  static byte[] IImageFormatWriter<DiabloCl2File>.ToBytes(DiabloCl2File file) => DiabloCl2Writer.ToBytes(file);

  static VideoMode[] IImageFormatMetadata<DiabloCl2File>.VideoModes => [
    new("Default", [(new IntegerRange(1, 4096), new IntegerRange(1, 4096))], [256])
  ];

  /// <summary>No signature: the frame table must end at the end of the file and every frame must decode.</summary>
  static bool? IImageFormatMetadata<DiabloCl2File>.MatchesContent(ReadOnlySpan<byte> data) => DiabloCl2Reader.IsValid(data);

  /// <summary>The frames of each group; one group unless <see cref="Grouped"/>.</summary>
  public IReadOnlyList<IReadOnlyList<DiabloFrame>> Groups { get; init; } = [];

  /// <summary>Whether the file starts with a list of group offsets.</summary>
  public bool Grouped { get; init; }

  /// <summary>256 RGB colours, or null when no palette was found.</summary>
  public byte[]? Palette { get; init; }

  /// <summary>Every frame, group after group.</summary>
  public IReadOnlyList<DiabloFrame> Frames => this.Groups.SelectMany(g => g).ToList();

  public static int ImageCount(DiabloCl2File file) => file.Groups.Sum(g => g.Count);

  public static RawImage ToRawImage(DiabloCl2File file) => ToRawImage(file, 0);

  /// <summary>One frame; without a palette the VGA default stands in (see SPEC.md).</summary>
  public static RawImage ToRawImage(DiabloCl2File file, int index) {
    ArgumentOutOfRangeException.ThrowIfNegative(index);
    ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(index, ImageCount(file));
    return DiabloSpriteReader.ToRawImage(file.Frames[index], file.Palette);
  }

  /// <summary>A one-frame CL2; the palette is written beside it.</summary>
  public static DiabloCl2File FromRawImage(RawImage image) {
    var (frame, palette) = DiabloSpriteReader.FromRawImage(image);
    return new() { Groups = [[frame]], Palette = palette };
  }

  /// <summary>Writes the palette as a 768-byte <c>.pal</c> of the sprite's own name.</summary>
  static void IImageFormatWriter<DiabloCl2File>.WriteCompanions(DiabloCl2File file, FileInfo target) {
    ArgumentNullException.ThrowIfNull(target);
    if (file.Palette is { Length: 768 } palette)
      File.WriteAllBytes(Path.ChangeExtension(target.FullName, ".pal"), palette);
  }
}
