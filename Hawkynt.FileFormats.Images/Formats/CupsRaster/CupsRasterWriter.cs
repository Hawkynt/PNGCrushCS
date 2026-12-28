using System;
using System.Collections.Generic;
using System.IO;
using FileFormat.ScientificVolume;

namespace FileFormat.CupsRaster;

/// <summary>Writes the pages of CUPS raster and PWG raster.</summary>
/// <remarks>Converted from <c>raster-stream.c</c> of libcups (Apache-2.0).</remarks>
public static class CupsRasterWriter {

  /// <summary>Writes a file; pages that came from one of the same kind are the same bytes again.</summary>
  public static byte[] ToBytes(CupsRasterFile file) {
    ArgumentNullException.ThrowIfNull(file);
    var data = Write(file.Pages, file.Version, file.IsLittleEndian);
    return file.IsCompressed ? VolumeGzip.Pack(data) : data;
  }

  internal static byte[] Write(IReadOnlyList<CupsRasterPage> pages, CupsRasterVersion version, bool isLittleEndian) {
    ReadOnlySpan<byte> sync = version switch {
      CupsRasterVersion.V1 => "RaSt"u8,
      CupsRasterVersion.V2 => "RaS2"u8,
      CupsRasterVersion.V3 => "RaS3"u8,
      _ => throw new ArgumentOutOfRangeException(nameof(version), version, "There are versions 1 to 3 of CUPS raster."),
    };
    if (pages.Count == 0)
      throw new ArgumentException("A raster needs at least one page.", nameof(pages));

    using var result = new MemoryStream();
    result.Write(sync);
    if (isLittleEndian)
      result.GetBuffer().AsSpan(0, sync.Length).Reverse();

    Span<byte> header = stackalloc byte[version == CupsRasterVersion.V1 ? CupsRasterHeader.SizeOfVersion1 : CupsRasterHeader.Size];
    foreach (var page in pages) {
      page.Header.CopyTo(header, isLittleEndian);
      result.Write(header);
      page.WriteBody(result, version == CupsRasterVersion.V2, isLittleEndian);
    }

    return result.ToArray();
  }
}
