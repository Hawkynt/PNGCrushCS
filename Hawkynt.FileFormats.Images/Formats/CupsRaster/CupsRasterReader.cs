using System;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;
using FileFormat.ScientificVolume;

namespace FileFormat.CupsRaster;

/// <summary>Reads the pages of CUPS raster and PWG raster.</summary>
/// <remarks>Converted from <c>raster-stream.c</c> of libcups (Apache-2.0).</remarks>
public static class CupsRasterReader {

  /// <summary>The word a file opens with.</summary>
  internal const int SyncSize = 4;

  /// <summary>How many bytes tell PWG raster from CUPS raster: the word and the first text of the header.</summary>
  private const int _SIGNATURE_SIZE = SyncSize + 10;

  /// <summary>Reads a file of either kind.</summary>
  /// <exception cref="InvalidDataException">The bytes are no raster, or one that is damaged.</exception>
  public static CupsRasterFile FromSpan(ReadOnlySpan<byte> data) {
    var isGzip = VolumeGzip.IsGzip(data);
    var bytes = isGzip ? VolumeGzip.Unpack(data) : data.ToArray();
    if (_Sync(bytes) is not { } sync)
      throw new InvalidDataException("A CUPS raster opens with RaSt, RaS2 or RaS3, or one of them backwards.");

    var pages = new List<CupsRasterPage>();
    for (var at = SyncSize; at < bytes.Length;) {
      var header = _Header(bytes.AsSpan(at), sync, pages.Count, out var headerSize);
      at += headerSize;

      var size = _BodySize(bytes.AsSpan(at), header, sync.Version, pages.Count);
      pages.Add(new(header, bytes.AsMemory(at, size), sync.Version == CupsRasterVersion.V2, sync.IsLittleEndian));
      at += size;
    }

    if (pages.Count == 0)
      throw new InvalidDataException("The raster has no pages.");

    return new() { Version = sync.Version, IsLittleEndian = sync.IsLittleEndian, IsCompressed = isGzip, Pages = pages };
  }

  /// <summary>Reads a file of either kind.</summary>
  public static CupsRasterFile FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return FromSpan(data);
  }

  /// <summary>Whether these bytes open a raster, and whether it is one of PWG.</summary>
  /// <returns><c>null</c> where they do not, or are too few to say.</returns>
  internal static bool? IsPwg(ReadOnlySpan<byte> data) {
    var start = VolumeGzip.Peek(data, _SIGNATURE_SIZE);
    if (_Sync(start) is not { } sync)
      return null;
    if (sync.Version != CupsRasterVersion.V2)
      return false;

    return start.Length < _SIGNATURE_SIZE ? null : start[SyncSize.._SIGNATURE_SIZE].SequenceEqual("PwgRaster\0"u8);
  }

  /// <summary>Describes a file by its first page, without unpacking any.</summary>
  /// <param name="data">The file or the start of it; pages that are not all there are not counted.</param>
  internal static ImageInfo? ReadInfo(ReadOnlySpan<byte> data) {
    try {
      var bytes = VolumeGzip.IsGzip(data) ? _UnpackStart(data) : data;
      if (_Sync(bytes) is not { } sync)
        return null;

      var first = _Header(bytes[SyncSize..], sync, 0, out _);
      return new ImageInfo(
        first.Width, first.Height, first.BitsPerColor * first.Colors, first.ColorSpace.ToString(),
        sync.Version == CupsRasterVersion.V2 ? "PackBits" : "None", Math.Max(1, _CountPages(bytes, sync)));
    } catch (InvalidDataException) {
      return null;
    }
  }

  /// <summary>Unpacks a file of which only the start may be there.</summary>
  private static ReadOnlySpan<byte> _UnpackStart(ReadOnlySpan<byte> data) {
    try {
      return VolumeGzip.Unpack(data);
    } catch (InvalidDataException) {
      return VolumeGzip.Peek(data, SyncSize + CupsRasterHeader.Size);
    }
  }

  private static int _CountPages(ReadOnlySpan<byte> data, (CupsRasterVersion Version, bool IsLittleEndian) sync) {
    var count = 0;
    try {
      for (var at = SyncSize; at < data.Length; ++count) {
        var header = _Header(data[at..], sync, count, out var headerSize);
        at += headerSize;
        at += _BodySize(data[at..], header, sync.Version, count);
      }
    } catch (InvalidDataException) {
      // Only the start of the file was given.
    }

    return count;
  }

  private static (CupsRasterVersion Version, bool IsLittleEndian)? _Sync(ReadOnlySpan<byte> data) => data switch {
    [(byte)'R', (byte)'a', (byte)'S', (byte)'t', ..] => (CupsRasterVersion.V1, false),
    [(byte)'t', (byte)'S', (byte)'a', (byte)'R', ..] => (CupsRasterVersion.V1, true),
    [(byte)'R', (byte)'a', (byte)'S', (byte)'2', ..] => (CupsRasterVersion.V2, false),
    [(byte)'2', (byte)'S', (byte)'a', (byte)'R', ..] => (CupsRasterVersion.V2, true),
    [(byte)'R', (byte)'a', (byte)'S', (byte)'3', ..] => (CupsRasterVersion.V3, false),
    [(byte)'3', (byte)'S', (byte)'a', (byte)'R', ..] => (CupsRasterVersion.V3, true),
    _ => null,
  };

  private static CupsRasterHeader _Header(ReadOnlySpan<byte> data, (CupsRasterVersion Version, bool IsLittleEndian) sync, int page, out int size) {
    size = sync.Version == CupsRasterVersion.V1 ? CupsRasterHeader.SizeOfVersion1 : CupsRasterHeader.Size;
    if (data.Length < size)
      throw new InvalidDataException($"The header of page {page + 1} has {data.Length} bytes instead of {size}.");

    var header = new CupsRasterHeader(data[..size], sync.IsLittleEndian);
    return header.Problem() is { } problem ? throw new InvalidDataException($"Page {page + 1}: {problem}") : header;
  }

  private static int _BodySize(ReadOnlySpan<byte> data, CupsRasterHeader header, CupsRasterVersion version, int page) {
    if (version == CupsRasterVersion.V2)
      try {
        return CupsRasterCodec.Unpack(data, header, default);
      } catch (InvalidDataException failure) {
        throw new InvalidDataException($"Page {page + 1}: {failure.Message}", failure);
      }

    var size = CupsRasterPage.LengthOf(header);
    return size <= data.Length ? (int)size : throw new InvalidDataException($"Page {page + 1} has {data.Length} bytes of lines instead of {size}.");
  }
}
