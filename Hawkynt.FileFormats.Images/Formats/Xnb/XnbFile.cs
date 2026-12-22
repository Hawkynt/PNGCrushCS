using System;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Xnb;

/// <summary>Which XNA texture reader the primary asset of an XNB file belongs to.</summary>
public enum XnbTextureKind {
  Texture2D,
  Texture3D,
  TextureCube,
}

/// <summary>One entry of the XNB type-reader table.</summary>
/// <param name="Name">The reader's assembly-qualified .NET type name.</param>
/// <param name="Version">The reader's version number (usually 0).</param>
public readonly record struct XnbTypeReader(string Name, int Version);

/// <summary>
/// An XNA Game Studio / MonoGame compiled content file (<c>.xnb</c>) whose primary asset is a texture.
/// </summary>
/// <remarks>
/// The header (platform, version 5, HiDef and compression flags, file size), the type-reader table
/// and the shared-resource count precede the asset; LZX (XMemCompress framing, XNA) and LZ4 (MonoGame)
/// compression of everything after the header are undone on reading. Texture2D, Texture3D and
/// TextureCube assets are read with every mip level kept; the images are the slices of the largest
/// level (one for Texture2D, the depth of a Texture3D, six cube faces). The writer stores the model
/// uncompressed; <see cref="FromRawImage"/> makes a Texture2D in <see cref="XnbSurfaceFormat.Color"/>.
/// See SPEC.md.
/// </remarks>
[FormatMagicBytes([0x58, 0x4E, 0x42])]
public readonly record struct XnbFile :
  IImageFormatReader<XnbFile>, IImageToRawImage<XnbFile>, IImageFromRawImage<XnbFile>,
  IImageFormatWriter<XnbFile>, IMultiImageFileFormat<XnbFile>, IImageInfoReader<XnbFile> {

  static string IImageFormatMetadata<XnbFile>.PrimaryExtension => ".xnb";
  static string[] IImageFormatMetadata<XnbFile>.FileExtensions => [".xnb"];
  static XnbFile IImageFormatReader<XnbFile>.FromSpan(ReadOnlySpan<byte> data) => XnbReader.FromSpan(data);
  static byte[] IImageFormatWriter<XnbFile>.ToBytes(XnbFile file) => XnbWriter.ToBytes(file);
  static FormatCapability IImageFormatMetadata<XnbFile>.Capabilities => FormatCapability.MultiImage;

  /// <summary>The flag bit marking content built for the HiDef profile.</summary>
  public const byte FlagHiDef = 0x01;

  /// <summary>MonoGame's flag bit for LZ4-compressed content.</summary>
  public const byte FlagLz4 = 0x40;

  /// <summary>XNA's flag bit for XMemCompress (LZX) compressed content.</summary>
  public const byte FlagLzx = 0x80;

  /// <summary>The type reader <see cref="FromRawImage"/> names, as XNA Game Studio 4.0 writes it.</summary>
  public const string Texture2DReaderName =
    "Microsoft.Xna.Framework.Content.Texture2DReader, Microsoft.Xna.Framework.Graphics, Version=4.0.0.0, Culture=neutral, PublicKeyToken=842cf8be1de50553";

  /// <summary>The target platform letter: <c>w</c> Windows, <c>m</c> Windows Phone, <c>x</c> Xbox 360, MonoGame's others.</summary>
  public char Platform { get; init; } = 'w';

  /// <summary>The XNB format version; 5 is XNA Game Studio 4.0.</summary>
  public byte Version { get; init; } = 5;

  /// <summary>The flag byte as read; the writer keeps only <see cref="FlagHiDef"/>.</summary>
  public byte Flags { get; init; }

  public IReadOnlyList<XnbTypeReader> TypeReaders { get; init; } = [];

  /// <summary>The primary asset's 1-based index into <see cref="TypeReaders"/>.</summary>
  public int TypeId { get; init; } = 1;

  public int SharedResourceCount { get; init; }

  public XnbTextureKind Kind { get; init; }
  public XnbSurfaceFormat SurfaceFormat { get; init; }
  public int Width { get; init; }
  public int Height { get; init; }

  /// <summary>Slices of a Texture3D; 1 otherwise.</summary>
  public int Depth { get; init; } = 1;

  public int MipCount { get; init; } = 1;

  /// <summary>
  /// The stored levels in file order: the mip levels of a Texture2D or Texture3D, or face by face
  /// (+X, −X, +Y, −Y, +Z, −Z), each with all its mip levels, for a TextureCube.
  /// </summary>
  public IReadOnlyList<byte[]> Levels { get; init; } = [];

  /// <summary>Whatever follows the asset (shared resources), kept as stored.</summary>
  public byte[] Trailer { get; init; } = [];

  public XnbFile() { }

  public static XnbFile FromSpan(ReadOnlySpan<byte> data) => XnbReader.FromSpan(data);

  public static bool? MatchesSignature(ReadOnlySpan<byte> header) {
    if (header.Length < 6)
      return null;

    return header.StartsWith("XNB"u8) && header[3] is >= (byte)'a' and <= (byte)'z' or >= (byte)'A' and <= (byte)'Z'
      && header[4] is 4 or 5;
  }

  public static ImageInfo? ReadImageInfo(ReadOnlySpan<byte> header) {
    try {
      var file = XnbReader.FromSpan(header);
      return new(file.Width, file.Height, 32, "RGBA", file.SurfaceFormat.ToString(), ImageCount(file));
    } catch (Exception ex) when (ex is InvalidDataException or NotSupportedException) {
      return null;
    }
  }

  public static int ImageCount(XnbFile file) => file.Kind switch {
    XnbTextureKind.TextureCube => 6,
    XnbTextureKind.Texture3D => file.Depth,
    _ => 1,
  };

  public static RawImage ToRawImage(XnbFile file) => ToRawImage(file, 0);

  /// <summary>Decodes one slice of the largest level: a cube face or a volume slice.</summary>
  public static RawImage ToRawImage(XnbFile file, int index) {
    ArgumentOutOfRangeException.ThrowIfNegative(index);
    ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(index, ImageCount(file));

    switch (file.Kind) {
      case XnbTextureKind.TextureCube:
        return XnbSurfaceFormats.Decode(file.SurfaceFormat, file.Levels[index * file.MipCount], file.Width, file.Height);
      case XnbTextureKind.Texture3D: {
        var slice = XnbSurfaceFormats.LevelBytes(file.SurfaceFormat, file.Width, file.Height);
        var level = file.Levels[0];
        if (slice * file.Depth > level.Length)
          throw new InvalidDataException($"The Texture3D level holds {level.Length} bytes, fewer than {file.Depth} slices need.");
        return XnbSurfaceFormats.Decode(file.SurfaceFormat, level.AsSpan((int)(slice * index), (int)slice), file.Width, file.Height);
      }
      default:
        return XnbSurfaceFormats.Decode(file.SurfaceFormat, file.Levels[0], file.Width, file.Height);
    }
  }

  /// <summary>Wraps any picture as an uncompressed XNA 4.0 Texture2D in the <see cref="XnbSurfaceFormat.Color"/> format.</summary>
  public static XnbFile FromRawImage(RawImage image) {
    ArgumentNullException.ThrowIfNull(image);
    if (image.Width <= 0 || image.Height <= 0)
      throw new ArgumentException("An XNB texture needs at least one pixel.", nameof(image));

    return new() {
      TypeReaders = [new(Texture2DReaderName, 0)],
      Kind = XnbTextureKind.Texture2D, SurfaceFormat = XnbSurfaceFormat.Color,
      Width = image.Width, Height = image.Height, Levels = [XnbSurfaceFormats.EncodeColor(image)],
    };
  }
}
