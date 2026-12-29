using System;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;

namespace FileFormat.MacResource;

/// <summary>The resources of a classic Mac OS file (.rsrc), bare or in AppleSingle, AppleDouble or MacBinary.</summary>
/// <remarks>
/// Pictures are icons (<c>ICON</c>, <c>ICN#</c>, <c>icl4</c>, <c>icl8</c>, <c>ics#</c>, <c>ics4</c>, <c>ics8</c>,
/// <c>icm#</c>, <c>icm4</c>, <c>icm8</c>, <c>SICN</c>, <c>cicn</c>, <c>icns</c>), cursors (<c>CURS</c>, <c>crsr</c>),
/// patterns (<c>PAT </c>, <c>PAT#</c>, <c>ppat</c>, <c>ppt#</c>) and the <c>PICT</c>s that are made of rasters. Every
/// other resource is kept and written again. Resources that are packed for the System are not unpacked.
/// </remarks>
[FormatDetectionPriority(50)] // a fork opens with the four bytes of an icon of Windows
[VerifiedBy(ConformanceOracle.Deark)]
public sealed class MacResourceFile(IReadOnlyList<MacResource> resources)
  : IImageFormatReader<MacResourceFile>, IImageToRawImage<MacResourceFile>, IImageFromRawImage<MacResourceFile>,
    IImageFormatWriter<MacResourceFile>, IImageInfoReader<MacResourceFile>, IMultiImageFileFormat<MacResourceFile> {

  private const int _USUAL_SYSTEM_DATA = MacResourceReader.UsualDataOffset - MacResourceReader.ForkHeaderSize;

  static string IImageFormatMetadata<MacResourceFile>.PrimaryExtension => ".rsrc";
  static string[] IImageFormatMetadata<MacResourceFile>.FileExtensions => [".rsrc"];
  static MacResourceFile IImageFormatReader<MacResourceFile>.FromSpan(ReadOnlySpan<byte> data) => MacResourceReader.FromSpan(data);
  static byte[] IImageFormatWriter<MacResourceFile>.ToBytes(MacResourceFile file) => MacResourceWriter.ToBytes(file);

  /// <summary>
  /// Whether AppleSingle, AppleDouble or the header of a resource fork open the file. A file in MacBinary is only one
  /// where there is nothing in its data fork, which would be a document of another format.
  /// </summary>
  public static bool? MatchesSignature(ReadOnlySpan<byte> header)
    => MacResourceReader.IsApple(header) || MacResourceReader.IsFork(header)
      || MacResourceReader.IsMacBinary(header) && header.Slice(83, 4).IndexOfAnyExcept((byte)0) < 0 && header.Length > 144 && MacResourceReader.IsFork(header[MacResourceReader.MacBinaryHeaderSize..])
        ? true
        : null;

  /// <summary>The resources, as the file lists them.</summary>
  public IReadOnlyList<MacResource> Resources { get; } = resources;

  /// <summary>What there is in the file besides them.</summary>
  public MacForkWrapper Wrapper { get; init; } = MacForkWrapper.None;

  /// <summary>The attributes of the resource map.</summary>
  public ushort Attributes { get; init; }

  /// <summary>What stands between the header of the fork and its data: 112 bytes of the Finder and 128 of the program.</summary>
  public ReadOnlyMemory<byte> SystemData { get; init; } = new byte[_USUAL_SYSTEM_DATA];

  /// <summary>The pictures among the resources, in their order.</summary>
  public IReadOnlyList<MacResourcePicture> Pictures => field ??= MacResourceDecoder.List(this);

  /// <summary>Tells of the first picture, or null where that needs more of the file.</summary>
  public static ImageInfo? ReadImageInfo(ReadOnlySpan<byte> header) {
    if (header.Length < MacResourceReader.ForkHeaderSize)
      return null;

    try {
      var pictures = MacResourceReader.ReadAll(header.ToArray()).Pictures;
      return pictures.Count == 0 ? null : new(pictures[0].Width, pictures[0].Height, pictures[0].BitsPerPixel, pictures[0].Resource.Type, null, pictures.Count);
    } catch (InvalidDataException) {
      return null;
    }
  }

  /// <summary>How many pictures there are.</summary>
  public static int ImageCount(MacResourceFile file) {
    ArgumentNullException.ThrowIfNull(file);
    return file.Pictures.Count;
  }

  /// <summary>Draws the first picture.</summary>
  public static RawImage ToRawImage(MacResourceFile file) => ToRawImage(file, 0);

  /// <summary>Draws a picture.</summary>
  public static RawImage ToRawImage(MacResourceFile file, int index) {
    ArgumentNullException.ThrowIfNull(file);
    ArgumentOutOfRangeException.ThrowIfNegative(index);
    ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(index, file.Pictures.Count);
    return MacResourceDecoder.Draw(file, file.Pictures[index]);
  }

  /// <summary>Makes a resource fork of one picture.</summary>
  public static MacResourceFile FromRawImage(RawImage image) => FromRawImages([image]);

  /// <summary>Makes a resource fork with a resource for each picture.</summary>
  /// <remarks>
  /// A picture that came from a resource becomes one of the same type, number and name where it still fits. Any other
  /// becomes a <c>cicn</c>, which has any size, 256 colours of its own and a mask, or a <c>PICT</c> where it has more
  /// colours and nothing transparent.
  /// </remarks>
  public static MacResourceFile FromRawImages(IReadOnlyList<RawImage> images) => MacResourceEncoder.Encode(images);

  /// <summary>Makes a resource fork of one picture as a resource of a type.</summary>
  /// <param name="image">The picture, of the size that type has.</param>
  /// <param name="type">
  /// <c>ICON</c>, <c>ICN#</c>, <c>icl4</c>, <c>icl8</c>, <c>ics#</c>, <c>ics4</c>, <c>ics8</c>, <c>icm#</c>, <c>icm4</c>,
  /// <c>icm8</c>, <c>SICN</c>, <c>CURS</c>, <c>PAT </c>, <c>crsr</c>, <c>cicn</c>, <c>ppat</c> or <c>PICT</c>. Colours
  /// become the closest the type has. An icon whose mask is in another type comes with that.
  /// </param>
  /// <param name="id">Its number; those below 128 are for the System.</param>
  public static MacResourceFile FromRawImage(RawImage image, string type, short id = MacResourceEncoder.FirstId) {
    ArgumentNullException.ThrowIfNull(image);
    return new(MacResourceEncoder.Encode(image, type, id));
  }
}
