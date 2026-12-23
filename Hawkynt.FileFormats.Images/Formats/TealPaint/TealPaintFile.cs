using System;
using System.Collections.Generic;
using FileFormat.Core;

namespace FileFormat.TealPaint;

/// <summary>A TealPaint picture database (type Data, creator TlPt): Palm records holding tiled, layered pictures.</summary>
/// <remarks>
/// Layout derived from TealPoint's paintlib and checked against it as an oracle; see SPEC.md. The database keeps every
/// byte it was read with, so an unchanged file writes back identically; <see cref="Images"/> is what the records show.
/// </remarks>
[FormatMagicBytes([0x44, 0x61, 0x74, 0x61, 0x54, 0x6C, 0x50, 0x74], offset: 60)]
public sealed record TealPaintFile : IImageFormatReader<TealPaintFile>, IImageToRawImage<TealPaintFile>, IImageFromRawImage<TealPaintFile>, IImageFormatWriter<TealPaintFile>, IMultiImageFileFormat<TealPaintFile>, IImageInfoReader<TealPaintFile> {

  /// <summary>The Palm database header, up to the record count.</summary>
  public const int HeaderSize = 78;

  static string IImageFormatMetadata<TealPaintFile>.PrimaryExtension => ".pdb";
  static string[] IImageFormatMetadata<TealPaintFile>.FileExtensions => [".pdb"];
  static FormatCapability IImageFormatMetadata<TealPaintFile>.Capabilities => FormatCapability.MultiImage;
  static TealPaintFile IImageFormatReader<TealPaintFile>.FromSpan(ReadOnlySpan<byte> data) => TealPaintReader.FromSpan(data);
  static byte[] IImageFormatWriter<TealPaintFile>.ToBytes(TealPaintFile file) => TealPaintWriter.ToBytes(file);

  /// <summary>The first 76 header bytes as read: name, attributes, dates, type, creator and seed. The count is rebuilt.</summary>
  public required byte[] Header { get; init; }

  /// <summary>Bytes between the record table and the first record.</summary>
  public required byte[] Gap { get; init; }

  public required IReadOnlyList<TealPaintRecord> Records { get; init; }

  public required IReadOnlyList<TealPaintImage> Images { get; init; }

  public static int ImageCount(TealPaintFile file) {
    ArgumentNullException.ThrowIfNull(file);
    return file.Images.Count;
  }

  public static RawImage ToRawImage(TealPaintFile file) => ToRawImage(file, 0);

  public static RawImage ToRawImage(TealPaintFile file, int index) {
    ArgumentNullException.ThrowIfNull(file);
    if (index < 0 || index >= file.Images.Count)
      throw new ArgumentOutOfRangeException(nameof(index));

    var image = file.Images[index];
    return new() { Width = image.Width, Height = image.Height, Format = PixelFormat.Rgb24, PixelData = TealPaintCodec.Compose(file.Records, image) };
  }

  public static TealPaintFile FromRawImage(RawImage image) => TealPaintWriter.FromRawImage(image, "Picture");

  public static ImageInfo? ReadImageInfo(ReadOnlySpan<byte> header) {
    try {
      var file = TealPaintReader.FromSpan(header);
      var first = file.Images[0];
      var compressed = file.Records[first.FirstRecord].Compression != 0;
      return new(first.Width, first.Height, first.Depth, first.Depth == 16 ? "RGB565" : "Indexed", compressed ? "RLE" : "None", file.Images.Count);
    } catch (System.IO.InvalidDataException) {
      return null;
    }
  }
}
