using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;

namespace FileFormat.Nitf;

/// <summary>The tables of a CADRG or CIB image: where its blocks and its code book are, and where it lies.</summary>
/// <remarks>
/// Converted from GDAL's <c>nitfimage.c</c> (MIT), which follows MIL-STD-2411. The extension <c>RPFIMG</c> has a table
/// of contents with offsets into the whole file. Every twelve bits of a block name an entry of the code book, which is
/// four by four pixels: 6144 bytes make 256 by 256 pixels.
/// </remarks>
internal sealed class NitfMapFrame {

  /// <summary>How long a block is.</summary>
  public const int BLOCK_LENGTH = 6144;

  private const int _ROWS = 4;
  private const int _ENTRIES = 4096;
  private const int _LOCATION_LENGTH = 10;
  private const int _TABLE_LENGTH = 14;

  private const int _HEADER = 128;
  private const int _COVERAGE = 130;
  private const int _LOOKUP = 132;
  private const int _MASK = 138;
  private const int _SPATIAL_DATA = 140;

  private ReadOnlyMemory<byte>[] _book = [];

  /// <summary>The blocks.</summary>
  public ReadOnlyMemory<byte> Blocks { get; private set; }

  /// <summary>Where the blocks begin, -1 for one that is not there, or <c>null</c> where all are and follow each other.</summary>
  public long[]? BlockOffsets { get; private set; }

  /// <summary>Which colour stands for no pixel.</summary>
  public ulong? Transparent { get; private set; }

  /// <summary>The table of contents of an image, with offsets into the file.</summary>
  private static ILookup<int, uint>? _Locations(NitfImage image) {
    var data = (image.Extensions.FirstOrDefault(static e => e.Name == "RPFIMG")?.Data ?? default).Span;
    if (data.Length < 14)
      return null;

    var first = BinaryPrimitives.ReadUInt32BigEndian(data[2..]);
    var count = BinaryPrimitives.ReadUInt16BigEndian(data[6..]);
    if (BinaryPrimitives.ReadUInt16BigEndian(data[8..]) != _LOCATION_LENGTH || first + (long)count * _LOCATION_LENGTH > data.Length)
      return null;

    var entries = new (int Id, uint Offset)[count];
    for (var i = 0; i < count; ++i) {
      var entry = data[((int)first + i * _LOCATION_LENGTH)..];
      entries[i] = (BinaryPrimitives.ReadUInt16BigEndian(entry), BinaryPrimitives.ReadUInt32BigEndian(entry[6..]));
    }

    return entries.ToLookup(static e => e.Id, static e => e.Offset);
  }

  private static ReadOnlyMemory<byte>? _At(NitfImage image, ILookup<int, uint>? locations, int id, int length)
    => locations?[id].Select(static o => (uint?)o).LastOrDefault() is { } offset && offset > 0 && offset + (long)length <= image.File.Length ? image.File[(int)offset..] : (ReadOnlyMemory<byte>?)null;

  /// <summary>The corners of the image to more digits than its subheader has room for: latitude and longitude of the upper left, lower left, upper right and lower right.</summary>
  public static double[]? CornersOf(NitfImage image) {
    var locations = _Locations(image);

    if (_At(image, locations, _COVERAGE, 64) is not { } section)
      return null;

    var result = new double[8];
    for (var i = 0; i < result.Length; ++i)
      if (!double.IsFinite(result[i] = BinaryPrimitives.ReadDoubleBigEndian(section.Span[(i * 8)..])))
        return null;

    return result;
  }

  /// <summary>Whether the table of contents belongs to another file: what it gives as the header of the map then is none.</summary>
  public static bool IsMisplaced(NitfImage image)
    => _Locations(image)?[_HEADER].Select(static o => (uint?)o).FirstOrDefault() is > 11 and var header
       && (header > image.File.Length || !image.File.Span[((int)header - 11)..].StartsWith("RPFHDR"u8));

  /// <summary>Reads the tables of an image.</summary>
  public static NitfMapFrame Of(NitfImage image) {
    var locations = _Locations(image);
    if (_At(image, locations, _LOOKUP, 6 + _ROWS * _TABLE_LENGTH) is not { } lookup)
      throw new InvalidDataException("The NITF image is packed with vector quantization and does not say where its code book is.");

    // Six bytes that every table of the kind starts with. In some files the table begins a little later than stated.
    var shift = lookup.Span[..Math.Min(1000, lookup.Length)].IndexOf((ReadOnlySpan<byte>)[0, 0, 0, 6, 0, _TABLE_LENGTH]);
    if (shift < 0)
      throw new InvalidDataException("The NITF image has no code book where it says.");

    lookup = lookup[shift..];
    var book = new ReadOnlyMemory<byte>[_ROWS];
    for (var i = 0; i < _ROWS; ++i) {
      var at = 6 + i * _TABLE_LENGTH + 10;
      var offset = at + 4 <= lookup.Length ? BinaryPrimitives.ReadUInt32BigEndian(lookup.Span[at..]) : uint.MaxValue;
      if (offset + 4L * _ENTRIES > lookup.Length)
        throw new InvalidDataException("The code book of the NITF image is cut off.");

      book[i] = lookup.Slice((int)offset, 4 * _ENTRIES);
    }

    var result = new NitfMapFrame { _book = book, Blocks = _At(image, locations, _SPATIAL_DATA, 0) ?? image.Data };
    if (_At(image, locations, _MASK, 6) is { } mask)
      result._ReadMask(mask.Span, image.BlocksPerRow * image.BlocksPerColumn);

    return result;
  }

  private void _ReadMask(ReadOnlySpan<byte> mask, int blocks) {
    var record = BinaryPrimitives.ReadUInt16BigEndian(mask);
    var bits = BinaryPrimitives.ReadUInt16BigEndian(mask[4..]);
    var position = 6 + (bits + 7) / 8;
    if (position > mask.Length)
      return;

    if (bits == 8)
      this.Transparent = mask[6];
    if (record == 4)
      this.BlockOffsets = NitfDecoder.ReadOffsets(mask, position, blocks, BLOCK_LENGTH);
  }

  /// <summary>Unpacks a block.</summary>
  public byte[] Unpack(ReadOnlySpan<byte> data) {
    var result = new byte[256 * 256];
    for (var i = 0; i < BLOCK_LENGTH / 3; ++i) {
      var (a, b, c) = (data[i * 3], data[i * 3 + 1], data[i * 3 + 2]);
      var target = i / 32 * 4 * 256 + i % 32 * 8;
      var (left, right) = ((a << 4 | b >> 4) * 4, ((b & 0xF) << 8 | c) * 4);
      for (var row = 0; row < _ROWS; ++row) {
        this._book[row].Span.Slice(left, 4).CopyTo(result.AsSpan(target + row * 256));
        this._book[row].Span.Slice(right, 4).CopyTo(result.AsSpan(target + row * 256 + 4));
      }
    }

    return result;
  }
}
