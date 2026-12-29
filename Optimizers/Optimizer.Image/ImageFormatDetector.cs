using System;
using System.IO;
using FileFormat.Core;
using FileFormat.EsriRaster;
using FileFormat.Gould;
using FileFormat.ImagicStack;
using FileFormat.SrtmHgt;

namespace Optimizer.Image;

/// <summary>Detects image format from file magic bytes or extension.</summary>
public static class ImageFormatDetector {

  /// <summary>Detects image format using magic bytes first, extension fallback.</summary>
  public static ImageFormat Detect(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    if (!file.Exists)
      throw new FileNotFoundException("File not found.", file.FullName);

    if (_DetectByName(file) is var named and not ImageFormat.Unknown)
      return named;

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
    return result == ImageFormat.Tiff ? _RefineTiff(_Prefix(file, _CONTENT_WINDOW))
      : result is ImageFormat.NetCdf or ImageFormat.Hdf5 ? _RefineContainer(result, _Prefix(file, _CONTENT_WINDOW))
      : result != ImageFormat.Unknown ? result
      : _FromExtension(file, () => _Prefix(file, _SIGNATURE_WINDOW));
  }

  /// <summary>Detects image format from pre-read file bytes + extension fallback.</summary>
  public static ImageFormat Detect(byte[] fileBytes, FileInfo file) {
    if (_DetectByName(file) is var named and not ImageFormat.Unknown)
      return named;

    if (fileBytes.Length < 2)
      return ImageFormat.Unknown;

    if (FormatRegistry.SharedCandidates(_ExtensionOf(file)) is { } shared)
      return SharedExtensionDetection.Detect(fileBytes, shared, _HEADER_LENGTH, FormatRegistry.MagicMatch, ImageFormat.Unknown);

    var result = DetectFromSignature(fileBytes.AsSpan(0, Math.Min(fileBytes.Length, _HEADER_LENGTH)));
    return result == ImageFormat.Tiff ? _RefineTiff(fileBytes[..Math.Min(fileBytes.Length, _CONTENT_WINDOW)])
      : result is ImageFormat.NetCdf or ImageFormat.Hdf5 ? _RefineContainer(result, fileBytes[..Math.Min(fileBytes.Length, _CONTENT_WINDOW)])
      : result != ImageFormat.Unknown ? result
      : _FromExtension(file, () => fileBytes[..Math.Min(fileBytes.Length, _SIGNATURE_WINDOW)]);
  }

  private const int _HEADER_LENGTH = 132;

  /// <summary>How much of a TIFF is read to find the UIC tags that make it a MetaMorph stack, and of netCDF and HDF5 to find a MINC volume.</summary>
  private const int _CONTENT_WINDOW = 1 << 20;

  /// <summary>How much of a file is read to find the signature of a format its extension alone does not name.</summary>
  private const int _SIGNATURE_WINDOW = 1 << 14;

  /// <summary>The formats known by their name or the file beside them before any signature, as the library knows them.</summary>
  private static ImageFormat _DetectByName(FileInfo file)
    => SrtmHgtReader.IsBareTile(file) ? ImageFormat.SrtmHgt
      : EsriRasterReader.IsLabelled(file) ? ImageFormat.EsriRaster
      : ImagicStackReader.IsPair(file) ? ImageFormat.ImagicStack
      : GouldFile.IsNamed(file) ? ImageFormat.Gould
      : ImageFormat.Unknown;

  /// <summary>A MetaMorph stack is a TIFF of one directory; taken for a plain one, all planes but the first would be lost.</summary>
  private static ImageFormat _RefineTiff(byte[] prefix) => _HasSignature(ImageFormat.MetaMorphStk, prefix) ? ImageFormat.MetaMorphStk : ImageFormat.Tiff;

  /// <summary>A MINC volume is a netCDF or an HDF5 file; taken for a plain one, its slices would be shown without their scales.</summary>
  private static ImageFormat _RefineContainer(ImageFormat container, byte[] prefix) => _HasSignature(ImageFormat.Minc, prefix) ? ImageFormat.Minc : container;

  /// <summary>The format an extension names; one better known for files that are no pictures needs its signature as well.</summary>
  private static ImageFormat _FromExtension(FileInfo file, Func<byte[]> prefix)
    => DetectFromExtension(file) is var named && named is ImageFormat.DeltaVision or ImageFormat.NasaRasterMetafile or ImageFormat.MetaMorphStk or ImageFormat.Pds4 && !_HasSignature(named, prefix())
      ? ImageFormat.Unknown
      : named;

  private static bool _HasSignature(ImageFormat format, byte[] prefix) => FormatRegistry.GetEntry(format)?.MatchesSignature?.Invoke(prefix) == true;

  private static byte[] _Prefix(FileInfo file, int limit) {
    using var stream = file.OpenRead();
    return SharedExtensionDetection.ReadPrefix(stream, limit);
  }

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
