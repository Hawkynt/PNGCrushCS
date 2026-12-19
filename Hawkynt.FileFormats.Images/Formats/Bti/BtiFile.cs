using System;
using System.IO;
using FileFormat.Core;
using FileFormat.Core.BlockDecoders;

namespace FileFormat.Bti;

/// <summary>A Nintendo GameCube J3D texture (BTI): a 32-byte big-endian header, then GX texels and an optional palette.</summary>
/// <remarks>
/// The file has no magic. It is recognised by its extension and every header field is checked
/// before anything is allocated. The pixels are any GX format, decoded by the shared
/// <see cref="GxTextureCodec"/>. See SPEC.md.
/// </remarks>
[FormatMimeType("image/x-nintendo-bti")]
public readonly record struct BtiFile
  : IImageFormatReader<BtiFile>, IImageToRawImage<BtiFile>, IImageFromRawImage<BtiFile>, IImageFormatWriter<BtiFile>, IImageInfoReader<BtiFile> {

  /// <summary>Size of the header.</summary>
  public const int HeaderSize = 0x20;

  /// <summary>The largest side the GX texture unit addresses.</summary>
  public const int MaxDimension = 1024;

  static string IImageFormatMetadata<BtiFile>.PrimaryExtension => ".bti";
  static string[] IImageFormatMetadata<BtiFile>.FileExtensions => [".bti"];
  static BtiFile IImageFormatReader<BtiFile>.FromSpan(ReadOnlySpan<byte> data) => BtiReader.FromSpan(data);
  static BtiFile IImageFormatReader<BtiFile>.FromFile(FileInfo file) => BtiReader.FromFile(file);
  static byte[] IImageFormatWriter<BtiFile>.ToBytes(BtiFile file) => BtiWriter.ToBytes(file);

  /// <summary>Sides from 1 to 1024.</summary>
  static VideoMode[] IImageFormatMetadata<BtiFile>.VideoModes => [new("Texture", [(new IntegerRange(1, MaxDimension), new IntegerRange(1, MaxDimension))])];

  /// <summary>The GX texture format.</summary>
  public GxTextureFormat Format { get; init; }

  /// <summary>The alpha setting: nought when the texture has no alpha, otherwise how the game blends it.</summary>
  public byte AlphaSetting { get; init; }

  public int Width { get; init; }
  public int Height { get; init; }

  /// <summary>Horizontal wrap mode: 0 clamp, 1 repeat, 2 mirror.</summary>
  public byte WrapS { get; init; }

  /// <summary>Vertical wrap mode: 0 clamp, 1 repeat, 2 mirror.</summary>
  public byte WrapT { get; init; }

  /// <summary>Byte 0x08, set when the texture uses a palette.</summary>
  public byte PalettesEnabled { get; init; }

  /// <summary>The palette format; meaningful for indexed formats.</summary>
  public GxPaletteFormat PaletteFormat { get; init; }

  /// <summary>The palette as stored, two bytes an entry, or <c>null</c> when the file has none.</summary>
  public byte[]? PaletteData { get; init; }

  /// <summary>Bytes 0x10 to 0x12, whose meaning is not known; kept so a rewrite reproduces them.</summary>
  public byte[] Reserved { get; init; }

  /// <summary>Maximum anisotropy (byte 0x13): 0 one, 1 two, 2 four.</summary>
  public byte MaxAnisotropy { get; init; }

  /// <summary>Minification filter (GX numbering: 0 near, 1 linear, 2 to 5 the mipmap filters).</summary>
  public byte MinFilter { get; init; }

  /// <summary>Magnification filter: 0 near, 1 linear.</summary>
  public byte MagFilter { get; init; }

  /// <summary>Smallest LOD in eighths.</summary>
  public sbyte MinLod { get; init; }

  /// <summary>Largest LOD in eighths.</summary>
  public sbyte MaxLod { get; init; }

  /// <summary>Byte 0x19, whose meaning is not known.</summary>
  public byte Unknown19 { get; init; }

  /// <summary>LOD bias in hundredths.</summary>
  public short LodBias { get; init; }

  /// <summary>The first level, encoded as stored.</summary>
  public byte[] TextureData { get; init; }

  /// <summary>The smaller levels, encoded as stored, largest first.</summary>
  public byte[][] MipMaps { get; init; }

  /// <summary>Reads width, height and format from the header alone.</summary>
  public static ImageInfo? ReadImageInfo(ReadOnlySpan<byte> header) {
    if (!BtiReader.TryReadHeader(header, out var format, out var width, out var height))
      return null;

    return new(width, height, GxTextureCodec.BlockShape(format).Bits, $"GX {format}", format == GxTextureFormat.Cmpr ? "CMPR" : null);
  }

  /// <summary>Decodes the first level to RGBA.</summary>
  /// <remarks>An indexed texture whose header names no palette is drawn with a grey ramp.</remarks>
  public static RawImage ToRawImage(BtiFile file) {
    var palette = GxTextureCodec.BuildPalette(file.Format, file.PaletteFormat, file.PaletteData, file.PaletteData is not { Length: > 0 });
    var rgba = new byte[checked(file.Width * file.Height * 4)];
    GxTextureCodec.Decode(file.Format, file.TextureData, file.Width, file.Height, rgba, palette);
    return new() { Width = file.Width, Height = file.Height, Format = PixelFormat.Rgba32, PixelData = rgba };
  }

  /// <summary>Builds a lossless RGBA8 texture without smaller levels, clamped and linearly filtered as J3D tools write it.</summary>
  public static BtiFile FromRawImage(RawImage image) {
    ArgumentNullException.ThrowIfNull(image);
    if (image.Width is <= 0 or > MaxDimension || image.Height is <= 0 or > MaxDimension)
      throw new ArgumentException($"A BTI texture of {image.Width}x{image.Height} cannot be stored; sides run from 1 to {MaxDimension}.", nameof(image));

    var rgba = image.ToRgba32();
    var data = new byte[GxTextureCodec.GetDataSize(GxTextureFormat.Rgba8, image.Width, image.Height)];
    GxTextureCodec.Encode(GxTextureFormat.Rgba8, rgba, image.Width, image.Height, data);
    var opaque = true;
    for (var i = 3; i < rgba.Length && opaque; i += 4)
      opaque = rgba[i] == 0xFF;

    return new() {
      Format = GxTextureFormat.Rgba8,
      AlphaSetting = (byte)(opaque ? 0 : 1),
      Width = image.Width,
      Height = image.Height,
      Reserved = new byte[3],
      MinFilter = 1,
      MagFilter = 1,
      TextureData = data,
      MipMaps = [],
    };
  }
}
