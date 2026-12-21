using System;
using System.Collections.Generic;
using FileFormat.Core;

namespace FileFormat.Crunch;

/// <summary>One mipmap level: its size and the transcoded blocks of each face.</summary>
public sealed record CrunchLevel {
  public int Width { get; init; }
  public int Height { get; init; }

  /// <summary>Blocks of each face, rows top first, 8 or 16 bytes each as the format has them.</summary>
  public byte[][] Faces { get; init; } = [];
}

/// <summary>A crunch (.crn) texture: DXT or ETC blocks squeezed through shared endpoint and selector palettes.</summary>
/// <remarks>
/// Rich Geldreich's format, written by Binomial's crunch and by Unity's fork of it, which share the
/// header but code the palettes and blocks differently; <see cref="Variant"/> says which this is.
/// Reading transcodes every level of every face to its blocks; <see cref="IImageToRawImage{TSelf}"/>
/// decodes those to RGBA, face-major, every level of a face in turn. DXT3 is refused by name, as
/// both crunch decoders refuse it.
/// <para/>
/// Writing returns <see cref="Stream"/>, the bytes as read, unchanged. With <see cref="Stream"/>
/// empty, as <see cref="FromRawImage"/> leaves it, the writer packs <see cref="Levels"/> into a new
/// Binomial stream instead — see <see cref="CrunchEncoder"/> for what that packer does and does not do.
/// </remarks>
[FormatMagicBytes([0x48, 0x78])]
public readonly record struct CrunchFile
  : IImageFormatReader<CrunchFile>, IImageToRawImage<CrunchFile>, IImageFromRawImage<CrunchFile>,
    IImageFormatWriter<CrunchFile>, IImageInfoReader<CrunchFile>, IMultiImageFileFormat<CrunchFile> {

  static string IImageFormatMetadata<CrunchFile>.PrimaryExtension => ".crn";
  static string[] IImageFormatMetadata<CrunchFile>.FileExtensions => [".crn"];
  static FormatCapability IImageFormatMetadata<CrunchFile>.Capabilities => FormatCapability.MultiImage;
  static CrunchFile IImageFormatReader<CrunchFile>.FromSpan(ReadOnlySpan<byte> data) => CrunchReader.FromSpan(data);
  static byte[] IImageFormatWriter<CrunchFile>.ToBytes(CrunchFile file) => CrunchWriter.ToBytes(file);

  /// <summary>The signature <c>Hx</c> with a header size that can hold the fixed header.</summary>
  static bool? IImageFormatMetadata<CrunchFile>.MatchesSignature(ReadOnlySpan<byte> header)
    => header.Length < 4 ? null : CrunchHeader.HasSignature(header);

  public CrunchFile() { }

  public int Width { get; init; }
  public int Height { get; init; }
  public CrunchFormat Format { get; init; }
  public CrunchVariant Variant { get; init; }
  public int FaceCount { get; init; } = 1;
  public ushort Flags { get; init; }
  public uint UserData0 { get; init; }
  public uint UserData1 { get; init; }

  /// <summary>Every mipmap level, largest first.</summary>
  public IReadOnlyList<CrunchLevel> Levels { get; init; } = [];

  /// <summary>The file as read; empty when the writer is to pack <see cref="Levels"/> afresh.</summary>
  public byte[] Stream { get; init; } = [];

  public static ImageInfo? ReadImageInfo(ReadOnlySpan<byte> header) {
    try {
      var h = CrunchHeader.Parse(header);
      return new ImageInfo(h.Width, h.Height, 32, "RGBA", h.Format.ToString(), h.Faces * h.Levels);
    } catch (Exception) {
      return null;
    }
  }

  public static int ImageCount(CrunchFile file) => file.FaceCount * file.Levels.Count;

  public static RawImage ToRawImage(CrunchFile file) => ToRawImage(file, 0);

  /// <summary>Decodes one level of one face; <paramref name="index"/> runs over the levels of face 0 first.</summary>
  public static RawImage ToRawImage(CrunchFile file, int index) {
    var levels = file.Levels.Count;
    if (index < 0 || index >= file.FaceCount * levels)
      throw new ArgumentOutOfRangeException(nameof(index), $"The crunch file holds {file.FaceCount * levels} images.");
    var level = file.Levels[index % levels];
    var rgba = CrunchPixels.Decode(file.Format, level.Faces[index / levels], level.Width, level.Height);
    return new RawImage { Width = level.Width, Height = level.Height, Format = PixelFormat.Rgba32, PixelData = rgba };
  }

  /// <summary>Compresses a picture to one DXT1 level, or DXT5 when it has transparency; see <see cref="CrunchEncoder"/>.</summary>
  public static CrunchFile FromRawImage(RawImage image) {
    ArgumentNullException.ThrowIfNull(image);
    if (image.Width is < 1 or > CrunchHeader.MaxSide || image.Height is < 1 or > CrunchHeader.MaxSide)
      throw new ArgumentException($"Crunch holds sides of 1 to {CrunchHeader.MaxSide} pixels.", nameof(image));
    var rgba = image.ToRgba32();
    var format = CrunchEncoder.IsOpaque(rgba) ? CrunchFormat.Dxt1 : CrunchFormat.Dxt5;
    var blocks = CrunchEncoder.CompressBlocks(rgba, image.Width, image.Height, format);
    return new CrunchFile {
      Width = image.Width,
      Height = image.Height,
      Format = format,
      Levels = [new CrunchLevel { Width = image.Width, Height = image.Height, Faces = [blocks] }],
    };
  }
}
