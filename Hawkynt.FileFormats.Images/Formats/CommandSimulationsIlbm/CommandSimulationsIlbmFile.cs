using System;
using System.IO;
using FileFormat.Core;
using FileFormat.Ilbm;

namespace FileFormat.CommandSimulationsIlbm;

/// <summary>A Command Simulations picture: an IFF ILBM written little-endian, its chunk names reversed.</summary>
/// <remarks>
/// Used by <i>Blitzkrieg at the Ardennes</i> and <i>White Death</i> (DOS, 1989–90). <c>MROF</c>,
/// <c>MBLI</c>, <c>DHMB</c>, <c>PAMC</c>, <c>YDOB</c> are FORM, ILBM, BMHD, CMAP and BODY with their
/// bytes reversed, every length and every BMHD word is little-endian, and the BODY is an ordinary
/// planar ILBM body, ByteRun1 or uncompressed. The games give the files no extension; see SPEC.md.
/// </remarks>
[FormatMagicBytes([0x4D, 0x52, 0x4F, 0x46])]
public readonly record struct CommandSimulationsIlbmFile
  : IImageFormatReader<CommandSimulationsIlbmFile>, IImageToRawImage<CommandSimulationsIlbmFile>,
    IImageFromRawImage<CommandSimulationsIlbmFile>, IImageFormatWriter<CommandSimulationsIlbmFile>,
    IImageInfoReader<CommandSimulationsIlbmFile> {

  static string IImageFormatMetadata<CommandSimulationsIlbmFile>.PrimaryExtension => ".csilbm";
  static string[] IImageFormatMetadata<CommandSimulationsIlbmFile>.FileExtensions => [".csilbm"];

  static VideoMode[] IImageFormatMetadata<CommandSimulationsIlbmFile>.VideoModes => [
    new("Default", [(new IntegerRange(1, ushort.MaxValue), new IntegerRange(1, ushort.MaxValue))], [new IntegerRange(2, 256)])
  ];

  /// <summary><c>MROF</c> at 0 with a small little-endian length, then <c>MBLI</c>: what Deark requires.</summary>
  static bool? IImageFormatMetadata<CommandSimulationsIlbmFile>.MatchesSignature(ReadOnlySpan<byte> header)
    => header.Length >= 12 && CommandSimulationsIlbmCodec.IsCommandSimulations(header);

  /// <summary>The picture as the standard big-endian ILBM it is a mirror of.</summary>
  public IlbmFile Picture { get; init; }

  public int Width => this.Picture.Width;

  public int Height => this.Picture.Height;

  public static CommandSimulationsIlbmFile FromSpan(ReadOnlySpan<byte> data)
    => new() { Picture = IlbmReader.FromSpan(CommandSimulationsIlbmCodec.ToBigEndian(data)) };

  public static CommandSimulationsIlbmFile FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return FromSpan(data);
  }

  public static CommandSimulationsIlbmFile FromStream(Stream stream) => FromSpan(StreamBytes.ReadAll(stream));

  public static byte[] ToBytes(CommandSimulationsIlbmFile file)
    => CommandSimulationsIlbmCodec.ToLittleEndian(IlbmWriter.ToBytes(file.Picture));

  /// <summary>The picture; with masking 2 (every known file) its transparent colour index is clear, as Deark draws it.</summary>
  public static RawImage ToRawImage(CommandSimulationsIlbmFile file) {
    var image = IlbmFile.ToRawImage(file.Picture);
    if (file.Picture.Masking != IlbmMasking.HasTransparentColor || image.Format != PixelFormat.Indexed8 || file.Picture.TransparentColor is < 0 or > 255)
      return image;

    var alpha = new byte[256];
    alpha.AsSpan().Fill(255);
    alpha[file.Picture.TransparentColor] = 0;
    return new() {
      Width = image.Width,
      Height = image.Height,
      Format = image.Format,
      PixelData = image.PixelData,
      Palette = image.Palette,
      PaletteCount = image.PaletteCount,
      AlphaTable = alpha,
    };
  }

  /// <summary>The picture reduced to at most 256 colours, as the ILBM writer does.</summary>
  public static CommandSimulationsIlbmFile FromRawImage(RawImage image) => new() { Picture = IlbmFile.FromRawImage(image) };

  public static ImageInfo? ReadImageInfo(ReadOnlySpan<byte> header) {
    if (header.Length < 12 + 8 + 20 || !CommandSimulationsIlbmCodec.IsCommandSimulations(header))
      return null;

    // The first chunk of every known file is the header; anything else is left to a full read.
    if (!header.Slice(12, 4).SequenceEqual("DHMB"u8))
      return null;

    var bmhd = header[20..];
    var compression = bmhd[10];
    return new(bmhd[0] | bmhd[1] << 8, bmhd[2] | bmhd[3] << 8, bmhd[8], "Indexed", compression == 1 ? "ByteRun1" : "None");
  }
}
