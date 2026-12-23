using System;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;
using FileFormat.DoomPicture;
using FileFormat.Wad;

namespace FileFormat.DoomWad;

/// <summary>What kind of graphic a lump holds.</summary>
public enum DoomWadImageKind {
  /// <summary>A Doom picture (patch, sprite or menu graphic) in column posts.</summary>
  Picture,
  /// <summary>A raw square of indices between the flat markers.</summary>
  Flat,
  /// <summary>A raw 320x200 screen, as Heretic, Hexen and Strife store their title and help pages.</summary>
  Fullscreen,
}

/// <summary>A graphic found in the WAD.</summary>
/// <param name="LumpIndex">Its lump in <see cref="DoomWadFile.Lumps"/>.</param>
/// <param name="Name">The lump's name.</param>
/// <param name="Kind">How the lump is stored.</param>
/// <param name="Width">Pixels across.</param>
/// <param name="Height">Rows.</param>
public sealed record DoomWadImage(int LumpIndex, string Name, DoomWadImageKind Kind, int Width, int Height);

/// <summary>An id Tech 1 WAD (<c>IWAD</c>/<c>PWAD</c>) read as the graphics it holds (<c>.wad</c>).</summary>
/// <remarks>
/// Every lump is kept, so writing a WAD back keeps its levels, sounds and music. The images are
/// the pictures, the flats between <c>F_START</c>/<c>F_END</c> (or <c>FF_</c>) and the raw
/// 320x200 screens, drawn through the WAD's own PLAYPAL or Doom's. See SPEC.md.
/// </remarks>
[FormatMagicBytes([0x49, 0x57, 0x41, 0x44])]
[FormatMagicBytes([0x50, 0x57, 0x41, 0x44])]
public sealed class DoomWadFile
  : IImageFormatReader<DoomWadFile>, IImageToRawImage<DoomWadFile>, IImageFromRawImage<DoomWadFile>,
    IImageFormatWriter<DoomWadFile>, IMultiImageFileFormat<DoomWadFile> {

  /// <summary>The name of the lump a picture made from an image is stored under.</summary>
  public const string ImageLumpName = "IMAGE";

  static string IImageFormatMetadata<DoomWadFile>.PrimaryExtension => ".wad";
  static string[] IImageFormatMetadata<DoomWadFile>.FileExtensions => [".wad"];
  static FormatCapability IImageFormatMetadata<DoomWadFile>.Capabilities => FormatCapability.MultiImage;
  static DoomWadFile IImageFormatReader<DoomWadFile>.FromSpan(ReadOnlySpan<byte> data) => DoomWadReader.FromSpan(data);
  static byte[] IImageFormatWriter<DoomWadFile>.ToBytes(DoomWadFile file) => DoomWadWriter.ToBytes(file);

  static VideoMode[] IImageFormatMetadata<DoomWadFile>.VideoModes => [
    new("Default", [(new IntegerRange(1, DoomPictureFile.MaxDimension), new IntegerRange(1, DoomPictureFile.MaxDimension))], [256])
  ];

  public WadType Type { get; init; }

  /// <summary>Every lump, in directory order.</summary>
  public IReadOnlyList<WadLump> Lumps { get; init; } = [];

  /// <summary>The lumps that are graphics, in directory order.</summary>
  public IReadOnlyList<DoomWadImage> Images { get; init; } = [];

  /// <summary>The first palette of the WAD's PLAYPAL, or null when it has none.</summary>
  public byte[]? Palette { get; init; }

  public static int ImageCount(DoomWadFile file) => file.Images.Count;

  public static RawImage ToRawImage(DoomWadFile file) => file.Images.Count > 0
    ? ToRawImage(file, 0)
    : throw new InvalidDataException("The WAD holds no graphics.");

  public static RawImage ToRawImage(DoomWadFile file, int index) {
    ArgumentOutOfRangeException.ThrowIfNegative(index);
    ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(index, file.Images.Count);

    var image = file.Images[index];
    var data = file.Lumps[image.LumpIndex].Data;
    if (image.Kind == DoomWadImageKind.Picture)
      return DoomPictureFile.ToRawImage(DoomPictureReader.FromSpan(data) with { Palette = file.Palette });

    return new() {
      Width = image.Width,
      Height = image.Height,
      Format = PixelFormat.Indexed8,
      PixelData = data[..(image.Width * image.Height)],
      Palette = file.Palette is { } palette ? palette[..] : DoomPlaypal.ToRgb(),
      PaletteCount = 256,
    };
  }

  /// <summary>A PWAD with the image as one picture lump, <c>IMAGE</c>, in Doom's palette.</summary>
  public static DoomWadFile FromRawImage(RawImage image) {
    var lump = new WadLump { Name = ImageLumpName, Data = DoomPictureWriter.ToBytes(DoomPictureFile.FromRawImage(image)) };
    return new() {
      Type = WadType.Pwad,
      Lumps = [lump],
      Images = [new(0, ImageLumpName, DoomWadImageKind.Picture, image.Width, image.Height)],
    };
  }
}
