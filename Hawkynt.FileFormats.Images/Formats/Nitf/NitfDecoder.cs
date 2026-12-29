using System;
using System.Buffers.Binary;
using System.IO;
using FileFormat.Jpeg2000.Codec;
using FileFormat.Tiff;

namespace FileFormat.Nitf;

/// <summary>Unpacks the samples of an image, block by block.</summary>
/// <remarks>Converted from GDAL's <c>nitfimage.c</c> (MIT); where the order of blocks in a mask table differs, MIL-STD-2500C is followed.</remarks>
internal static class NitfDecoder {

  /// <summary>What a mask table has for a block that is not there.</summary>
  private const uint _ABSENT = uint.MaxValue;

  /// <summary>Where the blocks begin, and what stands for a pixel that is not there.</summary>
  /// <param name="Data">The blocks.</param>
  /// <param name="Offsets">The start of every block, -1 where there is none, or <c>null</c> where they follow each other.</param>
  /// <param name="Pad">The bits of a sample that is not there.</param>
  private readonly record struct Blocks(ReadOnlyMemory<byte> Data, long[]? Offsets, ulong? Pad);

  public static NitfRaster Decode(NitfImage image) {
    var size = NitfRaster.SizeOf(image.BitsPerSample);
    var count = (long)image.Width * image.Height;

    // A mask can leave out blocks, and some codings need next to nothing for an empty area, but no file of a few bytes is a picture of gigabytes.
    if (count * size > Math.Max(1L << 26, image.Data.Length * 1024L) || count * size > Array.MaxLength || count * size * image.Bands.Count > Math.Max(1L << 26, image.Data.Length * 1024L))
      throw new InvalidDataException($"A NITF image of {image.Width}x{image.Height} pixels in {image.Bands.Count} bands does not fit into {image.Data.Length} bytes.");

    var blocks = _BlocksOf(image);
    var planes = new byte[image.Bands.Count][];
    for (var b = 0; b < planes.Length; ++b)
      planes[b] = new byte[count * size];

    var raster = new NitfRaster(image.Width, image.Height, size, planes, blocks.Pad != null || blocks.Offsets != null ? new bool[count] : null);
    switch (image.Compression) {
      case NitfCompression.Jpeg2000: _Jpeg2000(image, blocks, raster); break;
      case NitfCompression.Jpeg or NitfCompression.LosslessJpeg: _Jpeg(image, blocks, raster); break;
      default: _Plain(image, blocks, raster); break;
    }

    return _Masked(raster, blocks);
  }

  /// <summary>Marks the pixels that hold nothing but the value for no pixel.</summary>
  private static NitfRaster _Masked(NitfRaster raster, Blocks blocks) {
    if (raster.Missing == null)
      return raster;

    if (blocks.Pad is { } pad)
      for (var i = 0; i < raster.Missing.Length; ++i) {
        var isPad = true;
        for (var b = 0; isPad && b < raster.Planes.Length; ++b)
          isPad = raster.Bits(b, i) == pad;

        raster.Missing[i] |= isPad;
      }

    return Array.IndexOf(raster.Missing, true) < 0 ? raster with { Missing = null } : raster;
  }

  // ------------------------------------------------------------------------------------------
  // Where the blocks are
  // ------------------------------------------------------------------------------------------

  private static bool _HasBlocksPerBand(NitfImage image) => image.Interleave == NitfInterleave.Sequential && image.Compression != NitfCompression.Jpeg2000;

  private static int _BlockCount(NitfImage image) {
    var result = (long)image.BlocksPerRow * image.BlocksPerColumn * (_HasBlocksPerBand(image) ? image.Bands.Count : 1);
    return result <= 1 << 26 ? (int)result : throw new InvalidDataException($"A NITF image of {result} blocks is not read.");
  }

  private static Blocks _BlocksOf(NitfImage image) {
    var isVector = image.Compression == NitfCompression.VectorQuantization;
    if (!image.HasMask)
      return isVector ? _VectorBlocks(image, null) : new(image.Data, null, null);

    var span = image.Data.Span;
    if (span.Length < 10)
      throw new InvalidDataException("The mask table of the NITF image is cut off.");

    var start = BinaryPrimitives.ReadUInt32BigEndian(span);
    var blockRecord = BinaryPrimitives.ReadUInt16BigEndian(span[4..]);
    var padRecord = BinaryPrimitives.ReadUInt16BigEndian(span[6..]);
    var padBits = BinaryPrimitives.ReadUInt16BigEndian(span[8..]);
    var position = 10 + (padBits + 7) / 8;
    if (start > span.Length || position > span.Length || blockRecord is not (0 or 4) || padRecord is not (0 or 4) || padBits > 64)
      throw new InvalidDataException("The mask table of the NITF image does not make sense.");

    ulong? pad = null;
    if (padBits > 0) {
      pad = 0;
      foreach (var part in span[10..position])
        pad = pad << 8 | part;
    }

    long[]? offsets = null;
    if (blockRecord == 4) {
      offsets = ReadOffsets(span, position, _BlockCount(image), isVector ? NitfMapFrame.BLOCK_LENGTH : 1);
      if (offsets == null)
        throw new InvalidDataException("The mask table of the NITF image is cut off.");
    }

    Blocks result = new(image.Data[(int)start..], offsets, pad);
    return isVector ? _VectorBlocks(image, result) : result;
  }

  /// <summary>Reads where the blocks begin: -1 for one that is not there, and <c>null</c> if the data ends before the table does.</summary>
  /// <param name="unit">What all of them are multiples of. Some CADRG images have the table a byte later than it should be, which shows by that.</param>
  internal static long[]? ReadOffsets(ReadOnlySpan<byte> data, int position, int count, int unit) {
    long[]? first = null;
    for (var shift = 0; shift < (unit > 1 ? 2 : 1) && position + shift + count * 4L <= data.Length; ++shift) {
      var result = new long[count];
      var isWhole = true;
      for (var i = 0; i < count; ++i) {
        var offset = BinaryPrimitives.ReadUInt32BigEndian(data[(position + shift + i * 4)..]);
        result[i] = offset == _ABSENT ? -1 : offset;
        isWhole &= offset == _ABSENT || offset % unit == 0;
      }

      if (isWhole)
        return result;

      first ??= result;
    }

    return first;
  }

  /// <summary>Finds the blocks of a CADRG or CIB image, which has a mask table of its own inside.</summary>
  private static Blocks _VectorBlocks(NitfImage image, Blocks? masked) {
    var tables = NitfMapFrame.Of(image);
    var pad = tables.Transparent ?? masked?.Pad;

    // Colours end with a black one that stands for no pixel, also where nothing says so.
    if (pad == null && image.Bands is [{ LookupTables: [{ Length: 217 } red, var green, var blue, ..] }] && (red[216] | green[216] | blue[216]) == 0)
      pad = 216;

    return tables.BlockOffsets == null && masked is { Offsets: not null } mask ? mask with { Pad = pad } : new(tables.Blocks, tables.BlockOffsets, pad);
  }

  /// <summary>Copies the part of an unpacked block that lies within the image.</summary>
  private static void _Place(NitfImage image, NitfRaster raster, int band, int across, int down, ReadOnlySpan<byte> block, int blockWidth) {
    var (left, top, size) = (across * image.BlockWidth, down * image.BlockHeight, raster.SampleSize);
    var columns = Math.Min(image.BlockWidth, image.Width - left);
    var rows = Math.Min(image.BlockHeight, image.Height - top);
    for (var y = 0; y < rows; ++y)
      block.Slice(y * blockWidth * size, columns * size).CopyTo(raster.Planes[band].AsSpan(((top + y) * image.Width + left) * size));
  }

  private static void _Omit(NitfImage image, NitfRaster raster, int across, int down) {
    var (left, top) = (across * image.BlockWidth, down * image.BlockHeight);
    var columns = Math.Min(image.BlockWidth, image.Width - left);
    for (var y = top; y < Math.Min(top + image.BlockHeight, image.Height); ++y)
      raster.Missing!.AsSpan(y * image.Width + left, columns).Fill(true);
  }

  // ------------------------------------------------------------------------------------------
  // Blocks that are unpacked by themselves
  // ------------------------------------------------------------------------------------------

  private static void _Plain(NitfImage image, Blocks blocks, NitfRaster raster) {
    var (isPerBand, bands) = (_HasBlocksPerBand(image), image.Bands.Count);
    var perBlock = isPerBand ? 1 : bands;
    var pixels = (long)image.BlockWidth * image.BlockHeight;
    var length = image.Compression == NitfCompression.VectorQuantization ? NitfMapFrame.BLOCK_LENGTH : (pixels * perBlock * image.BitsPerSample + 7) / 8;
    var layer = image.BlocksPerRow * image.BlocksPerColumn;
    if (image.Compression != NitfCompression.None && perBlock != 1)
      throw new NotSupportedException($"A NITF image packed with {image.CompressionCode} is only read with one band.");

    var tables = image.Compression == NitfCompression.VectorQuantization ? NitfMapFrame.Of(image) : null;
    for (var index = 0; index < _BlockCount(image); ++index) {
      var (across, down) = (index % layer % image.BlocksPerRow, index % layer / image.BlocksPerRow);
      if (across * (long)image.BlockWidth >= image.Width || down * (long)image.BlockHeight >= image.Height)
        continue;

      var offset = blocks.Offsets?[index] ?? index * length;
      if (offset < 0) {
        _Omit(image, raster, across, down);
        continue;
      }

      if (offset > blocks.Data.Length || image.Compression is NitfCompression.None or NitfCompression.VectorQuantization && blocks.Data.Length - offset < length)
        throw new InvalidDataException($"The NITF image ends within block {index + 1}.");

      var data = blocks.Data.Span[(int)offset..];
      switch (image.Compression) {
        case NitfCompression.None:
          for (var b = 0; b < perBlock; ++b)
            _Unpack(image, raster, isPerBand ? index / layer : b, isPerBand ? 0 : b, perBlock, across, down, data);
          break;
        case NitfCompression.Bilevel:
          _Bilevel(image, raster, isPerBand ? index / layer : 0, across, down, data);
          break;
        case NitfCompression.Aridpcm:
          _Place(image, raster, isPerBand ? index / layer : 0, across, down, NitfAridpcm.Decode(data, image.BlockWidth, image.BlockHeight), image.BlockWidth);
          break;
        default:
          _Place(image, raster, isPerBand ? index / layer : 0, across, down, tables!.Unpack(data), image.BlockWidth);
          break;
      }
    }
  }

  /// <summary>Takes the samples of one band out of a block, which is one long row of bits.</summary>
  private static void _Unpack(NitfImage image, NitfRaster raster, int band, int slot, int slots, int across, int down, ReadOnlySpan<byte> data) {
    var (left, top) = (across * image.BlockWidth, down * image.BlockHeight);
    var columns = Math.Min(image.BlockWidth, image.Width - left);
    var rows = Math.Min(image.BlockHeight, image.Height - top);
    var (width, bits, size) = ((long)image.BlockWidth, image.BitsPerSample, raster.SampleSize);
    var (first, perRow, step) = image.Interleave switch {
      NitfInterleave.Pixel => (slot, width * slots, slots),
      NitfInterleave.Row => (slot * width, width * slots, 1),
      _ => (slot * width * image.BlockHeight, width, 1),
    };

    var plane = raster.Planes[band];
    var isWhole = bits == size * 8;
    for (var y = 0; y < rows; ++y) {
      var from = first + y * perRow;
      var to = (top + y) * image.Width + left;
      if (isWhole && step == 1)
        data.Slice((int)(from * size), columns * size).CopyTo(plane.AsSpan(to * size));
      else if (isWhole)
        for (var x = 0; x < columns; ++x)
          data.Slice((int)((from + (long)x * step) * size), size).CopyTo(plane.AsSpan((to + x) * size));
      else
        for (var x = 0; x < columns; ++x) {
          var at = (from + (long)x * step) * bits;
          ulong value = 0;
          for (int have = 0, take; have < bits; have += take, at += take) {
            var free = 8 - (int)(at & 7);
            take = Math.Min(free, bits - have);
            value = value << take | (uint)(data[(int)(at >> 3)] >> free - take & (1 << take) - 1);
          }

          raster.SetBits(band, to + x, value);
        }
    }
  }

  private static void _Bilevel(NitfImage image, NitfRaster raster, int band, int across, int down, ReadOnlySpan<byte> data) {
    // Whoever writes one row in one dimension and the next in two says so with a 2 in front, such as 2DS or 2DH.
    var rows = TiffFaxDecoder.Decode(data, image.BlockWidth, image.BlockHeight, TiffFaxDecoder.Coding.T4, image.CompressionRate.StartsWith('2'));
    var stride = (image.BlockWidth + 7) / 8;
    var (left, top) = (across * image.BlockWidth, down * image.BlockHeight);
    for (var y = top; y < Math.Min(top + image.BlockHeight, image.Height); ++y)
      for (var x = left; x < Math.Min(left + image.BlockWidth, image.Width); ++x)
        raster.Planes[band][y * image.Width + x] = (byte)(rows[(y - top) * stride + (x - left >> 3)] >> 7 - (x - left & 7) & 1);
  }

  // ------------------------------------------------------------------------------------------
  // JPEG and JPEG 2000
  // ------------------------------------------------------------------------------------------

  private static void _Jpeg(NitfImage image, Blocks blocks, NitfRaster raster) {
    var (isPerBand, layer) = (_HasBlocksPerBand(image), image.BlocksPerRow * image.BlocksPerColumn);
    var streams = blocks.Offsets == null ? NitfJpeg.Split(blocks.Data.Span, _BlockCount(image)) : null;
    if (streams?.Count < _BlockCount(image))
      throw new InvalidDataException($"The NITF image has {streams.Count} JPEG pictures for {_BlockCount(image)} blocks.");

    for (var index = 0; index < _BlockCount(image); ++index) {
      var (across, down) = (index % layer % image.BlocksPerRow, index % layer / image.BlocksPerRow);
      if (across * (long)image.BlockWidth >= image.Width || down * (long)image.BlockHeight >= image.Height)
        continue;

      var offset = blocks.Offsets?[index] ?? streams![index];
      if (offset < 0) {
        _Omit(image, raster, across, down);
        continue;
      }

      if (offset >= blocks.Data.Length)
        throw new InvalidDataException($"The NITF image ends before block {index + 1}.");

      var (width, height, planes) = _Guarded(() => NitfJpeg.Decode(blocks.Data.Span[(int)offset..], image));

      // The only block may be larger than the image, and may even be padded to more than the subheader says.
      var isEnough = layer == 1 ? width >= image.Width && height >= image.Height : width == image.BlockWidth && height == image.BlockHeight;
      if (!isEnough || planes.Length < (isPerBand ? 1 : raster.Planes.Length))
        throw new InvalidDataException($"A JPEG picture of {width}x{height} pixels in {planes.Length} bands does not fill a block of the NITF image.");

      for (var b = 0; b < (isPerBand ? 1 : raster.Planes.Length); ++b)
        _Place(image, raster, isPerBand ? index / layer : b, across, down, _Narrow(planes[b], raster.SampleSize, image.BitsPerSample), width);
    }
  }

  /// <summary>Unpacks a picture with a decoder that trusts its data, and says so if the data was not worth it.</summary>
  private static T _Guarded<T>(Func<T> decode) {
    try {
      return decode();
    } catch (Exception failure) when (failure is IndexOutOfRangeException or ArgumentException or NullReferenceException or OverflowException) {
      throw new InvalidDataException("A picture within the NITF image is damaged.", failure);
    }
  }

  private static byte[] _Narrow(ushort[] samples, int size, int bits) {
    var result = new byte[samples.Length * size];
    for (var i = 0; i < samples.Length; ++i) {
      if (samples[i] >= 1L << bits)
        throw new InvalidDataException("The JPEG picture has more bits than the NITF image says.");

      NitfRaster.Put(result, size, i, samples[i]);
    }

    return result;
  }

  private static void _Jpeg2000(NitfImage image, Blocks blocks, NitfRaster raster) {
    var data = blocks.Data.Span;

    // The bare codestream is what belongs here, but some writers wrap it into a file. SOC is followed by SIZ in both.
    var start = data.IndexOf((ReadOnlySpan<byte>)[0xFF, 0x4F, 0xFF, 0x51]);
    if (start < 0 || data.Length < start + 24)
      throw new InvalidDataException("The NITF image has no JPEG 2000 picture.");

    long Number(int at) => BinaryPrimitives.ReadUInt32BigEndian(blocks.Data.Span[(start + at)..]);
    var (width, height) = (Number(8) - Number(16), Number(12) - Number(20));
    if (width != image.Width || height != image.Height)
      throw new InvalidDataException($"The JPEG 2000 picture has {width}x{height} pixels and the NITF image {image.Width}x{image.Height}.");

    var length = data.Length - start;
    var decoded = _Guarded(() => Jp2CodestreamDecoder.Decode(blocks.Data.ToArray(), start, length));
    if (decoded.Components.Length < raster.Planes.Length)
      throw new InvalidDataException($"The JPEG 2000 picture has {decoded.Components.Length} bands and the NITF image {raster.Planes.Length}.");

    for (var b = 0; b < raster.Planes.Length; ++b) {
      var (component, plane, columns, rows) = (decoded.Components[b], decoded.Planes[b], decoded.PlaneWidths[b], decoded.PlaneHeights[b]);
      if (component.Precision > image.BitsPerSample || columns < 1 || rows < 1)
        throw new InvalidDataException($"The JPEG 2000 picture has {component.Precision} bits and the NITF image {image.BitsPerSample}.");

      // Samples that cannot be negative are stored around zero.
      var shift = component.Signed ? 0 : 1L << component.Precision - 1;
      var (least, most) = component.Signed ? (-(1L << component.Precision - 1), (1L << component.Precision - 1) - 1) : (0, (1L << component.Precision) - 1);
      var mask = ulong.MaxValue >> 64 - image.BitsPerSample;
      for (var y = 0; y < image.Height; ++y) {
        var row = Math.Min(y / component.Dy, rows - 1) * columns;
        for (var x = 0; x < image.Width; ++x)
          raster.SetBits(b, y * image.Width + x, (ulong)Math.Clamp(plane[row + Math.Min(x / component.Dx, columns - 1)] + shift, least, most) & mask);
      }
    }
  }
}
