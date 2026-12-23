using System;
using FileFormat.Core;

namespace FileFormat.Stos;

/// <summary>A Picture Packer low-resolution screen (<c>.pp1</c>). The file says only "medium resolution", so its extension is what
/// names the layout; it is never claimed by content.</summary>
public sealed record StosPp1File : IImageFormatReader<StosPp1File>, IImageToRawImage<StosPp1File>, IImageFromRawImage<StosPp1File>, IImageFormatWriter<StosPp1File>, IImageInfoReader<StosPp1File> {

  static string IImageFormatMetadata<StosPp1File>.PrimaryExtension => ".pp1";
  static string[] IImageFormatMetadata<StosPp1File>.FileExtensions => [".pp1"];
  static StosPp1File IImageFormatReader<StosPp1File>.FromSpan(ReadOnlySpan<byte> data) => FromSpan(data);
  static byte[] IImageFormatWriter<StosPp1File>.ToBytes(StosPp1File file) => ToBytes(file);

  public required StosPicture Picture { get; init; }

  public static StosPp1File FromSpan(ReadOnlySpan<byte> data) => new() { Picture = StosPicture.FromSpan(data, StosPictureMode.Pp1) };

  public static byte[] ToBytes(StosPp1File file) {
    ArgumentNullException.ThrowIfNull(file);
    return file.Picture.ToBytes();
  }

  public static RawImage ToRawImage(StosPp1File file) {
    ArgumentNullException.ThrowIfNull(file);
    return StosPicture._Copy(file.Picture.Image);
  }

  /// <summary>16 colours on the ST grid; width a multiple of 16.</summary>
  public static StosPp1File FromRawImage(RawImage image) => new() { Picture = StosPicture.FromRawImage(image, StosPictureMode.Pp1) };

  public static ImageInfo? ReadImageInfo(ReadOnlySpan<byte> header) => StosPicture.ReadImageInfo(header, StosPictureMode.Pp1);
}

/// <summary>A Picture Packer medium-resolution screen (<c>.pp2</c>). The file says only "medium resolution", so its extension is what
/// names the layout; it is never claimed by content.</summary>
public sealed record StosPp2File : IImageFormatReader<StosPp2File>, IImageToRawImage<StosPp2File>, IImageFromRawImage<StosPp2File>, IImageFormatWriter<StosPp2File>, IImageInfoReader<StosPp2File> {

  static string IImageFormatMetadata<StosPp2File>.PrimaryExtension => ".pp2";
  static string[] IImageFormatMetadata<StosPp2File>.FileExtensions => [".pp2"];
  static StosPp2File IImageFormatReader<StosPp2File>.FromSpan(ReadOnlySpan<byte> data) => FromSpan(data);
  static byte[] IImageFormatWriter<StosPp2File>.ToBytes(StosPp2File file) => ToBytes(file);

  public required StosPicture Picture { get; init; }

  public static StosPp2File FromSpan(ReadOnlySpan<byte> data) => new() { Picture = StosPicture.FromSpan(data, StosPictureMode.Pp2) };

  public static byte[] ToBytes(StosPp2File file) {
    ArgumentNullException.ThrowIfNull(file);
    return file.Picture.ToBytes();
  }

  public static RawImage ToRawImage(StosPp2File file) {
    ArgumentNullException.ThrowIfNull(file);
    return StosPicture._Copy(file.Picture.Image);
  }

  /// <summary>4 colours on the ST grid; width a multiple of 16.</summary>
  public static StosPp2File FromRawImage(RawImage image) => new() { Picture = StosPicture.FromRawImage(image, StosPictureMode.Pp2) };

  public static ImageInfo? ReadImageInfo(ReadOnlySpan<byte> header) => StosPicture.ReadImageInfo(header, StosPictureMode.Pp2);
}

/// <summary>A Picture Packer high-resolution screen (<c>.pp3</c>). The file says only "medium resolution", so its extension is what
/// names the layout; it is never claimed by content.</summary>
public sealed record StosPp3File : IImageFormatReader<StosPp3File>, IImageToRawImage<StosPp3File>, IImageFromRawImage<StosPp3File>, IImageFormatWriter<StosPp3File>, IImageInfoReader<StosPp3File> {

  static string IImageFormatMetadata<StosPp3File>.PrimaryExtension => ".pp3";
  static string[] IImageFormatMetadata<StosPp3File>.FileExtensions => [".pp3"];
  static StosPp3File IImageFormatReader<StosPp3File>.FromSpan(ReadOnlySpan<byte> data) => FromSpan(data);
  static byte[] IImageFormatWriter<StosPp3File>.ToBytes(StosPp3File file) => ToBytes(file);

  public required StosPicture Picture { get; init; }

  public static StosPp3File FromSpan(ReadOnlySpan<byte> data) => new() { Picture = StosPicture.FromSpan(data, StosPictureMode.Pp3) };

  public static byte[] ToBytes(StosPp3File file) {
    ArgumentNullException.ThrowIfNull(file);
    return file.Picture.ToBytes();
  }

  public static RawImage ToRawImage(StosPp3File file) {
    ArgumentNullException.ThrowIfNull(file);
    return StosPicture._Copy(file.Picture.Image);
  }

  /// <summary>Monochrome by brightness; width a multiple of 32, height even.</summary>
  public static StosPp3File FromRawImage(RawImage image) => new() { Picture = StosPicture.FromRawImage(image, StosPictureMode.Pp3) };

  public static ImageInfo? ReadImageInfo(ReadOnlySpan<byte> header) => StosPicture.ReadImageInfo(header, StosPictureMode.Pp3);
}

/// <summary>A Picture Packer DAJ four-plane medium-resolution screen of the ST+ diskmag (<c>.daj</c>). The file says only "medium resolution", so its extension is what
/// names the layout; it is never claimed by content.</summary>
public sealed record StosDajFile : IImageFormatReader<StosDajFile>, IImageToRawImage<StosDajFile>, IImageFromRawImage<StosDajFile>, IImageFormatWriter<StosDajFile>, IImageInfoReader<StosDajFile> {

  static string IImageFormatMetadata<StosDajFile>.PrimaryExtension => ".daj";
  static string[] IImageFormatMetadata<StosDajFile>.FileExtensions => [".daj"];
  static StosDajFile IImageFormatReader<StosDajFile>.FromSpan(ReadOnlySpan<byte> data) => FromSpan(data);
  static byte[] IImageFormatWriter<StosDajFile>.ToBytes(StosDajFile file) => ToBytes(file);

  public required StosPicture Picture { get; init; }

  public static StosDajFile FromSpan(ReadOnlySpan<byte> data) => new() { Picture = StosPicture.FromSpan(data, StosPictureMode.Daj) };

  public static byte[] ToBytes(StosDajFile file) {
    ArgumentNullException.ThrowIfNull(file);
    return file.Picture.ToBytes();
  }

  public static RawImage ToRawImage(StosDajFile file) {
    ArgumentNullException.ThrowIfNull(file);
    return StosPicture._Copy(file.Picture.Image);
  }

  /// <summary>4 colours on the ST grid; width a multiple of 32.</summary>
  public static StosDajFile FromRawImage(RawImage image) => new() { Picture = StosPicture.FromRawImage(image, StosPictureMode.Daj) };

  public static ImageInfo? ReadImageInfo(ReadOnlySpan<byte> header) => StosPicture.ReadImageInfo(header, StosPictureMode.Daj);
}
