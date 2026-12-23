using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Stos;

/// <summary>A STOS memory bank (<c>.MBK</c>) holding sprites, icons or a packed screen, or such a bank bare: a raw
/// sprite bank, or a raw packed screen (<c>.PAC</c>).</summary>
/// <remarks>Ported from Deark's <c>mbk.c</c> (MIT, Jason Summers); see SPEC.md. The header and payload are kept as
/// stored, so an unchanged bank writes back identically.</remarks>
public sealed record StosBankFile : IImageFormatReader<StosBankFile>, IImageToRawImage<StosBankFile>, IImageFromRawImage<StosBankFile>, IImageFormatWriter<StosBankFile>, IMultiImageFileFormat<StosBankFile>, IImageInfoReader<StosBankFile> {

  public const uint SpriteBankId = 0x19861987;
  public const uint IconBankId = 0x28091960;
  public const byte DataBankType = 0x81;
  internal static ReadOnlySpan<byte> Signature => "Lionpoubnk"u8;

  static string IImageFormatMetadata<StosBankFile>.PrimaryExtension => ".mbk";
  static string[] IImageFormatMetadata<StosBankFile>.FileExtensions => [".mbk", ".pac"];
  static FormatCapability IImageFormatMetadata<StosBankFile>.Capabilities => FormatCapability.MultiImage;
  static StosBankFile IImageFormatReader<StosBankFile>.FromSpan(ReadOnlySpan<byte> data) => StosBankReader.FromSpan(data);
  static byte[] IImageFormatWriter<StosBankFile>.ToBytes(StosBankFile file) => ToBytes(file);

  /// <summary>A memory bank holding pictures, or a bare sprite bank. A bare packed screen is left to its extension:
  /// its identifier alone cannot say which of the Picture Packer layouts it is in.</summary>
  static bool? IImageFormatMetadata<StosBankFile>.MatchesSignature(ReadOnlySpan<byte> header) {
    if (header.StartsWith(Signature)) {
      if (header.Length < 22 || BinaryPrimitives.ReadUInt32BigEndian(header[10..]) == 0 || header[14] != DataBankType)
        return null;
      var id = BinaryPrimitives.ReadUInt32BigEndian(header[18..]);
      return id is SpriteBankId or IconBankId || (id == StosPackedScreen.Id && StosPackedScreen.TryReadHeader(header[18..], out _)) ? true : null;
    }

    return StosBankReader.LooksLikeSpriteBank(header) ? true : null;
  }

  /// <summary>Among the formats sharing <c>.pac</c>: a bare packed screen with a sound header.</summary>
  static bool? IImageFormatMetadata<StosBankFile>.MatchesContent(ReadOnlySpan<byte> data)
    => StosPackedScreen.TryReadHeader(data, out _) ? true : null;

  /// <summary>The 18-byte memory bank header as stored, or empty for a bare bank.</summary>
  public byte[] Header { get; init; } = [];

  /// <summary>The bank's data, from its identifier on.</summary>
  public required byte[] Payload { get; init; }

  public required StosBankKind Kind { get; init; }

  /// <summary>The sprites, low then medium then high resolution, when <see cref="Kind"/> is <see cref="StosBankKind.Sprites"/>.</summary>
  public IReadOnlyList<StosSprite> Sprites { get; init; } = [];

  /// <summary>The 16×16 icons, when <see cref="Kind"/> is <see cref="StosBankKind.Icons"/>.</summary>
  public IReadOnlyList<RawImage> Icons { get; init; } = [];

  /// <summary>The screen, when <see cref="Kind"/> is <see cref="StosBankKind.PackedScreen"/>.</summary>
  public StosPicture? Screen { get; init; }

  /// <summary>The bank number of a memory bank, 0 for a bare one.</summary>
  public int BankNumber => Header.Length == 18 ? (int)BinaryPrimitives.ReadUInt32BigEndian(Header.AsSpan(10)) : 0;

  public static StosBankFile FromSpan(ReadOnlySpan<byte> data) => StosBankReader.FromSpan(data);

  public static byte[] ToBytes(StosBankFile file) {
    ArgumentNullException.ThrowIfNull(file);
    return [.. file.Header, .. file.Payload];
  }

  public static int ImageCount(StosBankFile file) {
    ArgumentNullException.ThrowIfNull(file);
    return file.Kind switch { StosBankKind.Sprites => file.Sprites.Count, StosBankKind.Icons => file.Icons.Count, _ => 1 };
  }

  public static RawImage ToRawImage(StosBankFile file) => ToRawImage(file, 0);

  public static RawImage ToRawImage(StosBankFile file, int index) {
    ArgumentNullException.ThrowIfNull(file);
    ArgumentOutOfRangeException.ThrowIfNegative(index);
    ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(index, ImageCount(file));
    var image = file.Kind switch {
      StosBankKind.Sprites => file.Sprites[index].Image,
      StosBankKind.Icons => file.Icons[index],
      _ => file.Screen!.Image,
    };
    return StosPicture._Copy(image);
  }

  /// <summary>A memory bank with one low-resolution sprite: transparency kept by the mask, colours reduced to 16 on the
  /// ST grid, width rounded up to whole 16-pixel words with transparent pixels.</summary>
  public static StosBankFile FromRawImage(RawImage image) => StosBankWriter.Sprites([image]);

  /// <summary>As <see cref="FromRawImage(RawImage)"/>, but a <c>.pac</c> target gets a bare low-resolution packed screen.</summary>
  public static StosBankFile FromRawImage(RawImage image, FileInfo target) {
    ArgumentNullException.ThrowIfNull(target);
    return string.Equals(target.Extension, ".pac", StringComparison.OrdinalIgnoreCase)
      ? StosBankReader.FromSpan(StosPicture.FromRawImage(image, StosPictureMode.Low).Data)
      : FromRawImage(image);
  }

  public static ImageInfo? ReadImageInfo(ReadOnlySpan<byte> header) => StosBankReader.ReadImageInfo(header);
}
