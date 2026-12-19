using System;
using System.IO;
using FileFormat.Core;

namespace FileFormat.JpegXt;

/// <summary>Reads JPEG XT files from bytes, streams, or file paths.</summary>
public static class JpegXtReader {

  public static JpegXtFile FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    if (!file.Exists)
      throw new FileNotFoundException("JPEG XT file not found.", file.FullName);

    return FromBytes(File.ReadAllBytes(file.FullName));
  }

  public static JpegXtFile FromStream(Stream stream) => FromBytes(StreamBytes.ReadAll(stream));

  public static JpegXtFile FromSpan(ReadOnlySpan<byte> data) => FromBytes(data.ToArray());

  public static JpegXtFile FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    if (!JpegXtBoxes.HasExtensionSegment(data))
      throw new InvalidDataException("Not a JPEG XT file: no APP11 'JP' box before the first scan.");

    var decoded = JpegXtDecoder.Decode(data);
    var image = decoded.Image;
    return new() {
      Width = image.Width,
      Height = image.Height,
      Channels = image.Channels,
      Bits = image.Bits,
      IsHalfFloat = image.IsHalfFloat,
      Samples = image.Samples,
      Alpha = decoded.Alpha?.Samples,
      AlphaBits = decoded.Alpha?.Bits ?? 8,
      Profile = decoded.Profile,
      AlphaMode = decoded.AlphaMode,
      ExtensionDiscarded = decoded.ChecksumMismatch,
    };
  }

  /// <summary>Reads size and layout from the frame header without decoding.</summary>
  public static ImageInfo? ReadImageInfo(ReadOnlySpan<byte> header) {
    if (!JpegXtBoxes.HasExtensionSegment(header))
      return null;

    var frame = JpegXtCodestream.PeekFrame(header);
    if (frame is not { } f || f.Width == 0 || f.Height == 0)
      return null;

    return new(f.Width, f.Height, f.Components * 8, f.Components == 1 ? "Grayscale" : "RGB", "JPEG XT");
  }
}
