using System;
using FileFormat.Core;

namespace FileFormat.Q0;

/// <summary>In-memory representation of a Q0 raw RGB format image.</summary>
/// <remarks>
/// The layout read and written here is this library's own: width and height as 32-bit little-endian
/// integers at offsets 0 and 4, zeros up to the header size, then the pixels uncompressed. RECOIL
/// 6.4.5 does not read .q0, and no specification or sample was found to check this against; a file
/// another program wrote is not expected to open.
/// </remarks>
public readonly record struct Q0File : IImageFormatReader<Q0File>, IImageToRawImage<Q0File>, IImageFromRawImage<Q0File>, IImageFormatWriter<Q0File> {

  internal const int HeaderSize = 8;

  static string IImageFormatMetadata<Q0File>.PrimaryExtension => ".q0";
  static string[] IImageFormatMetadata<Q0File>.FileExtensions => [".q0"];
  static Q0File IImageFormatReader<Q0File>.FromSpan(ReadOnlySpan<byte> data) => Q0Reader.FromSpan(data);
  static byte[] IImageFormatWriter<Q0File>.ToBytes(Q0File file) => Q0Writer.ToBytes(file);

  public int Width { get; init; }
  public int Height { get; init; }
  public byte[] PixelData { get; init; }

  public static RawImage ToRawImage(Q0File file) {
    return new() {
      Width = file.Width,
      Height = file.Height,
      Format = PixelFormat.Rgb24,
      PixelData = file.PixelData[..],
    };
  }

  public static Q0File FromRawImage(RawImage image) {
    ArgumentNullException.ThrowIfNull(image);
    image = image.EnsureFormat(PixelFormat.Rgb24);
    return new() {
      Width = image.Width,
      Height = image.Height,
      PixelData = image.PixelData[..],
    };
  }
}
