using System;
using System.IO;
using FileFormat.Core;
using FileFormat.TrueType;

namespace FileFormat.Woff;

/// <summary>A font in the Web Open Font Format 1.0 (.woff), drawn as a sheet of its glyphs.</summary>
/// <remarks>
/// Built from the W3C recommendation <em>WOFF File Format 1.0</em>.
/// <para/>
/// The format is a font whose tables are compressed one by one with zlib, or stored where that would not make them
/// smaller, under a directory that has both sizes and the checksum of the original. After the tables there may be an
/// XML document about the font, compressed as well, and a block of private data that is nobody's business but its
/// maker's. Taking the tables out again gives the font that went in, byte for byte.
/// <para/>
/// What is drawn is the sheet <see cref="TrueTypeFile"/> or <see cref="FileFormat.OpenTypeCff.OpenTypeCffFile"/> draws
/// of the font inside.
/// </remarks>
[FormatMagicBytes([0x77, 0x4F, 0x46, 0x46])]
[FormatMimeType("font/woff", "application/font-woff", "application/x-font-woff")]
[VerifiedBy(ConformanceOracle.FontTools)]
public sealed record WoffFile
  : IImageFormatReader<WoffFile>, IImageToRawImage<WoffFile>,
    IImageFromRawImage<WoffFile>, IImageFormatWriter<WoffFile>, IImageInfoReader<WoffFile> {

  /// <summary>What a file opens with, <c>wOFF</c>.</summary>
  public const uint Signature = 0x774F4646;

  static string IImageFormatMetadata<WoffFile>.PrimaryExtension => ".woff";
  static string[] IImageFormatMetadata<WoffFile>.FileExtensions => [".woff"];
  static WoffFile IImageFormatReader<WoffFile>.FromSpan(ReadOnlySpan<byte> data) => WoffReader.FromSpan(data);
  static byte[] IImageFormatWriter<WoffFile>.ToBytes(WoffFile file) => WoffWriter.ToBytes(file);
  static VideoMode[] IImageFormatMetadata<WoffFile>.VideoModes => [
    new("Glyph sheet", [(IntegerRange.Any, IntegerRange.Any)], [2])
  ];

  /// <summary>The font inside; <see cref="SfntFont.ToBytes"/> makes a .ttf or .otf file of it.</summary>
  public SfntFont Font { get; init; } = new();

  /// <summary>The version its maker gave the file, which says nothing about the format.</summary>
  public ushort MajorVersion { get; init; }

  /// <inheritdoc cref="MajorVersion"/>
  public ushort MinorVersion { get; init; }

  /// <summary>The XML document about the font, in UTF-8; empty where there is none.</summary>
  public ReadOnlyMemory<byte> Metadata { get; init; }

  /// <summary>The private data; empty where there is none.</summary>
  public ReadOnlyMemory<byte> PrivateData { get; init; }

  public static ImageInfo? ReadImageInfo(ReadOnlySpan<byte> header) {
    try {
      var (width, height) = WoffReader.FromSpan(header).Font.SheetSize;
      return new(width, height, 32, "Rgba32", "zlib");
    } catch (InvalidDataException) {
      return null;
    }
  }

  public static RawImage ToRawImage(WoffFile file) {
    ArgumentNullException.ThrowIfNull(file);
    return file.Font.Draw();
  }

  /// <summary>A font whose one glyph is the picture as the TrueType writer traces it.</summary>
  public static WoffFile FromRawImage(RawImage image) => new() { Font = SfntFont.FromRawImage(image), MajorVersion = 1 };
}
