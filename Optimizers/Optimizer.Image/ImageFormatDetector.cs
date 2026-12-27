using System;
using System.IO;
using FileFormat.Core;
using FileFormat.EsriRaster;
using FileFormat.SrtmHgt;

namespace Optimizer.Image;

/// <summary>Detects image format from file magic bytes or extension.</summary>
public static class ImageFormatDetector {

  /// <summary>Detects image format using magic bytes first, extension fallback.</summary>
  public static ImageFormat Detect(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    if (!file.Exists)
      throw new FileNotFoundException("File not found.", file.FullName);

    if (SrtmHgtReader.IsBareTile(file))
      return ImageFormat.SrtmHgt;
    if (EsriRasterReader.IsLabelled(file))
      return ImageFormat.EsriRaster;

    if (FormatRegistry.SharedCandidates(_ExtensionOf(file)) is { } shared) {
      using var stream = file.OpenRead();
      return SharedExtensionDetection.Detect(stream, shared, _HEADER_LENGTH, FormatRegistry.MagicMatch, ImageFormat.Unknown);
    }

    var header = new byte[_HEADER_LENGTH];
    using (var stream = file.OpenRead()) {
      var bytesRead = stream.Read(header, 0, header.Length);
      if (bytesRead < 2)
        return ImageFormat.Unknown;
    }

    var result = DetectFromSignature(header);
    return result != ImageFormat.Unknown ? result : DetectFromExtension(file);
  }

  /// <summary>Detects image format from pre-read file bytes + extension fallback.</summary>
  public static ImageFormat Detect(byte[] fileBytes, FileInfo file) {
    if (fileBytes.Length < 2)
      return ImageFormat.Unknown;

    if (SrtmHgtReader.IsBareTile(file))
      return ImageFormat.SrtmHgt;
    if (EsriRasterReader.IsLabelled(file))
      return ImageFormat.EsriRaster;

    if (FormatRegistry.SharedCandidates(_ExtensionOf(file)) is { } shared)
      return SharedExtensionDetection.Detect(fileBytes, shared, _HEADER_LENGTH, FormatRegistry.MagicMatch, ImageFormat.Unknown);

    var result = DetectFromSignature(fileBytes.AsSpan(0, Math.Min(fileBytes.Length, _HEADER_LENGTH)));
    return result != ImageFormat.Unknown ? result : DetectFromExtension(file);
  }

  private const int _HEADER_LENGTH = 132;

  /// <summary>The registered extension a file name ends in, a compound one such as <c>.nii.gz</c> included.</summary>
  private static string _ExtensionOf(FileInfo file) {
    var name = file.Name;
    var last = name.LastIndexOf('.');
    if (last > 0) {
      var previous = name.LastIndexOf('.', last - 1);
      if (previous > 0 && FormatRegistry.DetectCandidatesFromExtension(name[previous..]).Count > 0)
        return name[previous..];
    }

    return file.Extension;
  }

  /// <summary>Detects image format from magic bytes via the format registry.</summary>
  public static ImageFormat DetectFromSignature(ReadOnlySpan<byte> header)
    => FormatRegistry.DetectFormatFromSignature(header);

  /// <summary>Detects image format from file extension via the format registry, with overrides for TIFF-based raw formats.</summary>
  public static ImageFormat DetectFromExtension(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    var ext = _ExtensionOf(file).ToLowerInvariant();

    // DNG and CameraRaw share TIFF magic bytes — must be resolved by extension
    return ext switch {
      ".dng" => ImageFormat.Dng,
      ".cr2" or ".nef" or ".arw" or ".orf" or ".rw2" or ".pef" or ".raf" or ".srw" or ".dcs" => ImageFormat.CameraRaw,
      _ => FormatRegistry.DetectFromExtension(ext),
    };
  }
}
