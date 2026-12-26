using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Text;
using FileFormat.Tiff;

namespace FileFormat.AperioSvs;

/// <summary>Reads Aperio SVS slides: TIFF or BigTIFF whose first directory is tiled and described as "Aperio".</summary>
/// <remarks>
/// The directory roles follow Aperio's "Digital Slides and Third-party Data Interchange" (the SVS
/// section: baseline, thumbnail, further pyramid levels, then label and macro) and OpenSlide's
/// description of the format: every tiled directory is a pyramid level, the first stripped one after
/// the baseline is the thumbnail, and the label and macro are told apart by NewSubfileType (1 and 9)
/// or, in files that leave that tag out, by the second line of their ImageDescription.
/// </remarks>
public static class AperioSvsReader {

  /// <summary>The prefix every Aperio ImageDescription starts with; OpenSlide detects the format on it.</summary>
  internal const string DescriptionPrefix = "Aperio";

  internal const ushort TagImageDescription = 270;

  private const int _MAX_DIRECTORIES = 4096;

  public static AperioSvsFile FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    if (!file.Exists)
      throw new FileNotFoundException("Aperio SVS file not found.", file.FullName);

    return FromBytes(File.ReadAllBytes(file.FullName));
  }

  public static AperioSvsFile FromStream(Stream stream) => FromBytes(StreamBytes.ReadAll(stream));

  public static AperioSvsFile FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return FromSpan(data);
  }

  /// <summary>Reads the directory chain and assigns each directory its role; no pixels are decoded.</summary>
  /// <exception cref="InvalidDataException">The data is not a TIFF, or its first directory is not a tiled Aperio baseline.</exception>
  public static AperioSvsFile FromSpan(ReadOnlySpan<byte> data) {
    if (data.Length < 16)
      throw new InvalidDataException("Data too small for an Aperio SVS file.");

    var bytes = data.ToArray();
    var (bigEndian, bigTiff, first) = TiffDirectory.ReadHeader(bytes);

    var directories = new List<TiffDirectory>();
    var seen = new HashSet<long>();
    for (var offset = first; offset > 0 && directories.Count < _MAX_DIRECTORIES && seen.Add(offset);) {
      TiffDirectory directory;
      try {
        directory = TiffDirectory.Read(bytes, offset, bigEndian, bigTiff);
      } catch (InvalidDataException) when (directories.Count > 0) {
        // A broken link after the baseline ends the chain, as it does for libtiff.
        break;
      }

      directories.Add(directory);
      offset = directory.NextOffset;
    }

    if (directories.Count == 0)
      throw new InvalidDataException("The TIFF header points at no directory.");

    var baseline = directories[0];
    var description = _Description(baseline);
    if (!description.StartsWith(DescriptionPrefix, StringComparison.Ordinal))
      throw new InvalidDataException("The first directory's ImageDescription does not start with \"Aperio\".");
    if (!_IsTiled(baseline))
      throw new InvalidDataException("The first directory of an Aperio slide must be tiled.");

    var images = new List<AperioSvsImage>(directories.Count);
    var usable = new List<TiffDirectory>(directories.Count);
    for (var i = 0; i < directories.Count; ++i) {
      var directory = directories[i];
      var width = directory.Get(TiffConstants.TagImageWidth, 0);
      var height = directory.Get(TiffConstants.TagImageLength, 0);
      var tiled = _IsTiled(directory);
      var tileWidth = tiled ? directory.Get(TiffConstants.TagTileWidth, 0) : 0;
      var tileHeight = tiled ? directory.Get(TiffConstants.TagTileLength, 0) : 0;
      if (width is <= 0 or > int.MaxValue || height is <= 0 or > int.MaxValue || tileWidth is < 0 or > 65536 || tileHeight is < 0 or > 65536) {
        if (i == 0)
          throw new InvalidDataException($"The baseline states {width} x {height} pixels in {tileWidth} x {tileHeight} tiles.");
        continue;
      }

      var text = i == 0 ? description : _Description(directory);
      var role = _Role(i, tiled, directory.Get(TiffImageDecoder.TagNewSubfileType, 0), text);
      images.Add(new(images.Count, role, (int)width, (int)height,
        (int)directory.Get(TiffConstants.TagCompression, TiffConstants.CompressionNone), (int)tileWidth, (int)tileHeight, text));
      usable.Add(directory);
    }

    return new(bytes, images, usable, description);
  }

  /// <summary>Whether the bytes start an Aperio slide; <c>null</c> when the first directory or its description lies beyond them.</summary>
  internal static bool? Claims(ReadOnlySpan<byte> data) {
    if (data.Length < 8)
      return null;

    bool be;
    if (data[0] == 0x49 && data[1] == 0x49)
      be = false;
    else if (data[0] == 0x4D && data[1] == 0x4D)
      be = true;
    else
      return false;

    var version = _U16(data, 2, be);
    bool big;
    long first;
    if (version == TiffConstants.MagicNumber) {
      big = false;
      first = _U32(data, 4, be);
    } else if (version == TiffConstants.BigTiffMagicNumber) {
      if (data.Length < 16)
        return null;
      big = true;
      first = (long)Math.Min(_U64(data, 8, be), long.MaxValue);
    } else
      return false;

    var countSize = big ? 8 : 2;
    var entrySize = big ? 20 : 12;
    if (first < 8 || first > data.Length - countSize)
      return null;

    var count = big ? (long)Math.Min(_U64(data, (int)first, be), long.MaxValue) : _U16(data, (int)first, be);
    if (count > (data.Length - first - countSize) / entrySize)
      return null;

    var tiled = false;
    bool? aperio = false;
    for (var i = 0; i < count; ++i) {
      var at = (int)(first + countSize + i * entrySize);
      var tag = _U16(data, at, be);
      if (tag == TiffConstants.TagTileWidth)
        tiled = true;
      if (tag != TagImageDescription || _U16(data, at + 2, be) != TiffConstants.TypeAscii)
        continue;

      var length = big ? (long)Math.Min(_U64(data, at + 4, be), long.MaxValue) : _U32(data, at + 4, be);
      var field = at + (big ? 12 : 8);
      var inline = length <= (big ? 8 : 4);
      var valueAt = inline ? field : big ? (long)Math.Min(_U64(data, field, be), long.MaxValue) : _U32(data, field, be);
      var prefix = DescriptionPrefix.Length;
      if (length < prefix)
        continue;
      if (valueAt < 0 || valueAt > data.Length - prefix) {
        aperio = null;
        continue;
      }

      aperio = data.Slice((int)valueAt, prefix).SequenceEqual("Aperio"u8);
    }

    return aperio switch {
      null => tiled ? null : false,
      true => tiled,
      false => false,
    };
  }

  private static bool _IsTiled(TiffDirectory directory)
    => directory.Has(TiffConstants.TagTileWidth) && directory.Has(TiffConstants.TagTileLength);

  private static AperioSvsRole _Role(int index, bool tiled, long subfileType, string description) {
    if (index == 0 || tiled)
      return AperioSvsRole.Level;
    if (subfileType == 1)
      return AperioSvsRole.Label;
    if (subfileType == 9)
      return AperioSvsRole.Macro;

    var newline = description.IndexOf('\n');
    var second = newline >= 0 ? description[(newline + 1)..] : string.Empty;
    if (second.StartsWith("label", StringComparison.OrdinalIgnoreCase))
      return AperioSvsRole.Label;
    if (second.StartsWith("macro", StringComparison.OrdinalIgnoreCase))
      return AperioSvsRole.Macro;

    return index == 1 ? AperioSvsRole.Thumbnail : AperioSvsRole.Other;
  }

  private static string _Description(TiffDirectory directory) {
    var bytes = directory.GetBytes(TagImageDescription);
    if (bytes == null)
      return string.Empty;

    var end = Array.IndexOf(bytes, (byte)0);
    return Encoding.Latin1.GetString(bytes, 0, end < 0 ? bytes.Length : end);
  }

  private static ushort _U16(ReadOnlySpan<byte> data, int at, bool be)
    => be ? BinaryPrimitives.ReadUInt16BigEndian(data[at..]) : BinaryPrimitives.ReadUInt16LittleEndian(data[at..]);

  private static uint _U32(ReadOnlySpan<byte> data, int at, bool be)
    => be ? BinaryPrimitives.ReadUInt32BigEndian(data[at..]) : BinaryPrimitives.ReadUInt32LittleEndian(data[at..]);

  private static ulong _U64(ReadOnlySpan<byte> data, int at, bool be)
    => be ? BinaryPrimitives.ReadUInt64BigEndian(data[at..]) : BinaryPrimitives.ReadUInt64LittleEndian(data[at..]);
}
