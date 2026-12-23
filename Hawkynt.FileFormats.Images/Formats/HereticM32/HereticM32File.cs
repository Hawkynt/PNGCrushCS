using System;
using System.Collections.Generic;
using FileFormat.Core;

namespace FileFormat.HereticM32;

/// <summary>In-memory representation of a Heretic II / Soldier of Fortune 32-bit mipmap texture (.m32).</summary>
/// <remarks>
/// The file is Raven's <c>miptex32_t</c>: a version of 4, four names of 128 bytes, sixteen widths,
/// sixteen heights and sixteen offsets, the surface properties, a detail-texture block and an
/// 80-byte tail, 968 bytes in all. Each mipmap level is RGBA, four bytes a pixel, at its absolute
/// offset; the chain ends at the first level whose width is nought. See SPEC.md.
/// </remarks>
public readonly record struct HereticM32File
  : IImageFormatReader<HereticM32File>, IImageToRawImage<HereticM32File>,
    IImageFromRawImage<HereticM32File>, IImageFormatWriter<HereticM32File> {

  static string IImageFormatMetadata<HereticM32File>.PrimaryExtension => ".m32";
  static string[] IImageFormatMetadata<HereticM32File>.FileExtensions => [".m32"];
  static HereticM32File IImageFormatReader<HereticM32File>.FromSpan(ReadOnlySpan<byte> data) => HereticM32Reader.FromSpan(data);
  static byte[] IImageFormatWriter<HereticM32File>.ToBytes(HereticM32File file) => HereticM32Writer.ToBytes(file);

  /// <summary>The version every file states (<c>MIP32_VERSION</c>).</summary>
  internal const int Version = 4;

  /// <summary>Mipmap levels the tables have room for (<c>MIPLEVELS</c>).</summary>
  internal const int Levels = 16;

  /// <summary>Length of each name field.</summary>
  internal const int NameLength = 128;

  /// <summary>Where the widths begin: after the version and four names.</summary>
  internal const int WidthsOffset = 4 + 4 * NameLength;

  /// <summary>Where the heights begin.</summary>
  internal const int HeightsOffset = WidthsOffset + Levels * 4;

  /// <summary>Where the offsets begin.</summary>
  internal const int OffsetsOffset = HeightsOffset + Levels * 4;

  /// <summary>Where flags, contents, value, the scales and the mip scale begin.</summary>
  internal const int SurfaceOffset = OffsetsOffset + Levels * 4;

  /// <summary>Where the detail-texture block begins.</summary>
  internal const int DetailOffset = SurfaceOffset + 6 * 4;

  /// <summary>Where <c>flags2</c> and the variant-specific tail begin.</summary>
  internal const int TailOffset = DetailOffset + NameLength + 7 * 4;

  /// <summary>Length of the tail: <c>flags2</c> and nineteen further words.</summary>
  internal const int TailLength = 20 * 4;

  /// <summary>Size of the whole header.</summary>
  internal const int HeaderSize = TailOffset + TailLength;

  /// <summary>Texture name.</summary>
  public string Name { get; init; }

  /// <summary>Substitution texture name.</summary>
  public string AltName { get; init; }

  /// <summary>Next frame in an animation chain.</summary>
  public string AnimName { get; init; }

  /// <summary>Texture shown when the surface is damaged.</summary>
  public string DamageName { get; init; }

  /// <summary>Width of the first (full-size) level.</summary>
  public int Width { get; init; }

  /// <summary>Height of the first (full-size) level.</summary>
  public int Height { get; init; }

  /// <summary>The first level, four bytes (R, G, B, A) a pixel.</summary>
  public byte[] PixelData { get; init; }

  /// <summary>The further levels the file states, largest first; each four bytes a pixel.</summary>
  public IReadOnlyList<HereticM32MipLevel> MipMaps { get; init; }

  /// <summary>Surface flags.</summary>
  public int Flags { get; init; }

  /// <summary>Content flags.</summary>
  public int Contents { get; init; }

  /// <summary>Surface value (light value, or the animation frame count in Heretic II).</summary>
  public int Value { get; init; }

  public float ScaleX { get; init; }
  public float ScaleY { get; init; }
  public int MipScale { get; init; }

  /// <summary>Name of the detail texture.</summary>
  public string DetailName { get; init; }
  public float DetailScaleX { get; init; }
  public float DetailScaleY { get; init; }
  public float DetailU { get; init; }
  public float DetailV { get; init; }
  public float DetailAlpha { get; init; }
  public int DetailSourceBlendMode { get; init; }
  public int DetailDestinationBlendMode { get; init; }

  /// <summary>
  /// The last 80 bytes, kept verbatim: <c>flags2</c>, then nineteen words that Heretic II leaves
  /// unused and Soldier of Fortune begins with a <c>damage_health</c> float.
  /// </summary>
  public byte[] Tail { get; init; }

  /// <summary>The <c>flags2</c> word at the start of <see cref="Tail"/> (1 no mipmaps, 2 detailer, 8 spherical in Soldier of Fortune).</summary>
  public int Flags2 => this.Tail is { Length: >= 4 } tail ? tail[0] | tail[1] << 8 | tail[2] << 16 | tail[3] << 24 : 0;

  public static RawImage ToRawImage(HereticM32File file) => new() {
    Width = file.Width,
    Height = file.Height,
    Format = PixelFormat.Rgba32,
    PixelData = file.PixelData[..],
  };

  /// <summary>Builds a texture holding only the full-size level.</summary>
  public static HereticM32File FromRawImage(RawImage image) {
    ArgumentNullException.ThrowIfNull(image);
    return new() {
      Name = "",
      AltName = "",
      AnimName = "",
      DamageName = "",
      DetailName = "",
      Width = image.Width,
      Height = image.Height,
      PixelData = image.ToRgba32()[..],
      MipMaps = [],
      ScaleX = 1f,
      ScaleY = 1f,
      Tail = new byte[TailLength],
    };
  }
}

/// <summary>One of the smaller mipmap levels of an M32 texture.</summary>
/// <param name="Width">Width in pixels.</param>
/// <param name="Height">Height in pixels.</param>
/// <param name="PixelData">Four bytes (R, G, B, A) a pixel.</param>
public sealed record HereticM32MipLevel(int Width, int Height, byte[] PixelData);
