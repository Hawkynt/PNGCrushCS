using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using FileFormat.Ccitt;
using FileFormat.Jpeg2000;

namespace FileFormat.Nitf;

/// <summary>Writes NITF 2.0, NITF 2.1 and NSIF 1.0.</summary>
public static class NitfWriter {

  /// <summary>What a file says that was not told when it was made, so that the same picture always gives the same file.</summary>
  private const string _DATE = "20200101000000";
  private const string _OLD_DATE = "01000000ZJAN20";

  /// <summary>The largest side a block has a field for, and the side of the blocks an image beyond it is cut into.</summary>
  private const int _LARGEST_BLOCK = 8192;
  private const int _USUAL_BLOCK = 1024;

  /// <summary>How long a block of extensions can be.</summary>
  private const int _MOST_EXTENSIONS = 99999 - 3;

  /// <summary>The bytes of a file. One that was read comes back as it was.</summary>
  public static byte[] ToBytes(NitfFile file) {
    ArgumentNullException.ThrowIfNull(file);
    return file.Content[..];
  }

  /// <summary>Fields of a fixed length, one after the other.</summary>
  private sealed class Fields {

    private readonly MemoryStream _target = new();

    public int Length => (int)this._target.Length;

    public Fields Text(string value, int length) {
      var bytes = new byte[length];
      bytes.AsSpan().Fill((byte)' ');
      for (var i = 0; i < Math.Min(length, value.Length); ++i)
        bytes[i] = value[i] is >= ' ' and <= '~' or >= '\u00A0' and <= '\u00FF' ? (byte)value[i] : (byte)'?';

      this._target.Write(bytes);
      return this;
    }

    public Fields Number(long value, int length) {
      var text = value.ToString(CultureInfo.InvariantCulture).PadLeft(length, '0');
      return text.Length == length ? this.Text(text, length) : throw new NotSupportedException($"{value} does not fit into the {length} digits that NITF has for it.");
    }

    public Fields Bytes(ReadOnlySpan<byte> value) {
      this._target.Write(value);
      return this;
    }

    /// <summary>The classification, and nothing about it: 166 characters in every version that is written.</summary>
    public Fields Security(char classification) => this.Text(classification.ToString(), 1).Text("", 166);

    public byte[] ToArray() => this._target.ToArray();
  }

  private static string _Date(NitfVersion version, string date) => date.Length > 0 ? date : NitfReader.IsNew(version) ? _DATE : _OLD_DATE;

  /// <summary>Puts segments together to a file.</summary>
  internal static byte[] Assemble(NitfVersion version, string title, char classification, string date, string station, IReadOnlyList<NitfExtension> extensions, IReadOnlyList<(byte[] Subheader, byte[] Data)> images, int level) {
    if (version == NitfVersion.Nitf11)
      throw new NotSupportedException("NITF 1.1 is only read. Its successor is NITF 2.0.");
    if (images.Count > 999)
      throw new NotSupportedException($"A NITF file has room for 999 images, not for {images.Count}.");

    var block = _Extensions(extensions);
    var length = 354 + 6 + 3 + images.Count * 16 + 5 * 3 + block.Length;
    var total = length + images.Sum(static i => (long)i.Subheader.Length + i.Data.Length);
    if (total > Array.MaxLength)
      throw new NotSupportedException($"A NITF file of {total} bytes is not written.");

    // MIL-STD-2500C, table A-10: files beyond these sizes need more of whoever reads them.
    level = Math.Max(level, total switch { < 52428800 => 3, < 1073741824 => 5, _ => 6 });
    var fields = new Fields()
      .Text(version switch { NitfVersion.Nitf20 => "NITF02.00", NitfVersion.Nsif10 => "NSIF01.00", _ => "NITF02.10" }, 9)
      .Number(level, 2).Text(NitfReader.IsNew(version) ? "BF01" : "", 4).Text(station, 10).Text(_Date(version, date), 14).Text(title, 80)
      .Security(classification)
      .Number(0, 5).Number(0, 5).Number(0, 1);
    if (NitfReader.IsNew(version))
      fields.Bytes([0, 0, 0]).Text("", 24);
    else
      fields.Text("", 27);

    fields.Text("", 18).Number(total, 12).Number(length, 6).Number(images.Count, 3);
    foreach (var (subheader, data) in images)
      fields.Number(subheader.Length, 6).Number(data.Length, 10);

    // Graphics, labels, texts, data and reserved segments.
    for (var i = 0; i < 5; ++i)
      fields.Number(0, 3);

    fields.Bytes(block);
    if (fields.Length != length)
      throw new InvalidOperationException($"The NITF header has {fields.Length} bytes instead of {length}.");

    var result = new byte[total];
    fields.ToArray().CopyTo(result, 0);
    var position = length;
    foreach (var (subheader, data) in images) {
      subheader.CopyTo(result, position);
      data.CopyTo(result, position + subheader.Length);
      position += subheader.Length + data.Length;
    }

    return result;
  }

  /// <summary>Two blocks of extensions, of which the first, for those of users, stays empty.</summary>
  private static byte[] _Extensions(IReadOnlyList<NitfExtension> extensions) {
    var length = extensions.Sum(static e => 11L + e.Data.Length);
    if (length > _MOST_EXTENSIONS)
      throw new NotSupportedException($"Extensions of {length} bytes do not fit into a NITF header.");

    var fields = new Fields().Number(0, 5);
    if (length == 0)
      return fields.Number(0, 5).ToArray();

    fields.Number(length + 3, 5).Number(0, 3);
    foreach (var (name, data) in extensions)
      fields.Text(name, 6).Number(data.Length, 5).Bytes(data.Span);

    return fields.ToArray();
  }

  /// <summary>The level of complexity that the size of an image asks for.</summary>
  internal static int LevelOf(int width, int height) => Math.Max(width, height) switch { <= 2048 => 3, <= 8192 => 5, <= 65536 => 6, _ => 7 };

  /// <summary>Makes an image segment.</summary>
  /// <param name="definition">What there is to say about it. Its bands are not looked at.</param>
  /// <param name="raster">The samples.</param>
  /// <param name="version">The version of the file.</param>
  /// <param name="classification">How the image is classified.</param>
  internal static (byte[] Subheader, byte[] Data) Segment(NitfImageDefinition definition, NitfRaster raster, NitfVersion version, char classification) {
    var (width, height, bands, bits) = (raster.Width, raster.Height, raster.Planes.Length, definition.BitsPerSample);
    var significant = definition.SignificantBits > 0 ? definition.SignificantBits : bits;
    _Check(definition, raster, bits, significant);

    // A picture of JPEG 2000 is one, however the blocks are cut. One bit a pixel stays in one block, because most programs read no other.
    var isWhole = definition.Compression is NitfCompression.Bilevel or NitfCompression.Jpeg2000 || bits == 1;
    var isLarge = !isWhole && (width > _LARGEST_BLOCK || height > _LARGEST_BLOCK);
    var blockWidth = isWhole || definition.BlockWidth <= 0 ? isLarge ? _USUAL_BLOCK : width : definition.BlockWidth;
    var blockHeight = isWhole || definition.BlockHeight <= 0 ? isLarge ? _USUAL_BLOCK : height : definition.BlockHeight;
    if (!isWhole && (blockWidth > _LARGEST_BLOCK || blockHeight > _LARGEST_BLOCK))
      throw new ArgumentException($"A block of a NITF image has up to {_LARGEST_BLOCK} pixels on a side, not {blockWidth}x{blockHeight}.", nameof(definition));

    var (across, down) = ((width + blockWidth - 1) / blockWidth, (height + blockHeight - 1) / blockHeight);
    var interleave = definition.Compression == NitfCompression.Jpeg2000 ? NitfInterleave.Block
      : definition.Compression is NitfCompression.Jpeg or NitfCompression.LosslessJpeg ? bands == 1 ? NitfInterleave.Block : NitfInterleave.Pixel
      : definition.Interleave == NitfInterleave.Sequential && across * down == 1 ? NitfInterleave.Block : definition.Interleave;

    // Of blocks that hold several bands, programs disagree whether the mask table lists each once or once for every band. Pixel by pixel there is one way.
    if (raster.Missing != null && bands > 1 && interleave is (NitfInterleave.Block or NitfInterleave.Row))
      interleave = NitfInterleave.Pixel;

    var (code, rate) = ("", "");
    byte[] data;
    switch (definition.Compression) {
      case NitfCompression.None:
        (code, data) = _Plain(raster, bits, definition.SampleType, interleave, blockWidth, blockHeight, across, down);
        break;
      case NitfCompression.Bilevel:
        (code, rate) = ("C1", "1D");
        data = _Bilevel(raster);
        break;
      case NitfCompression.Jpeg or NitfCompression.LosslessJpeg:
        var isLossless = definition.Compression == NitfCompression.LosslessJpeg;

        // The tables are in the pictures, which is what this rate says.
        (code, rate) = (isLossless ? "C5" : "C3", "00.0");
        data = _Jpeg(raster, blockWidth, blockHeight, across, down, significant, definition.Quality, isLossless);
        break;
      default:
        data = _Jpeg2000(raster, significant);
        var tenths = Math.Clamp((long)Math.Round(data.Length * 80d / ((long)width * height * bands)), 1, 999);
        (code, rate) = ("C8", string.Create(CultureInfo.InvariantCulture, $"N{tenths:000}"));
        break;
    }

    var representation = definition.Representation ?? (definition.Palette != null ? "RGB/LUT" : bands switch { 1 => "MONO", 3 => "RGB", _ => "MULTI" });

    // What JPEG makes of red, green and blue is this.
    if (definition.Compression == NitfCompression.Jpeg && bands == 3)
      representation = "YCbCr601";

    var fields = new Fields()
      .Text("IM", 2).Text(definition.Id, 10).Text(_Date(version, definition.Date), 14).Text("", 17).Text(definition.Title, 80)
      .Security(classification)
      .Number(0, 1).Text(definition.Source, 42)
      .Number(height, 8).Number(width, 8)
      .Text(definition.SampleType switch { NitfSampleType.Signed => "SI", NitfSampleType.Real => "R", NitfSampleType.Complex => "C", _ => bits == 1 && NitfReader.IsNew(version) ? "B" : "INT" }, 3)
      .Text(representation, 8).Text(definition.Category, 8)
      .Number(significant, 2).Text("R", 1);

    var system = definition.CornerText.Length == 60 ? definition.CornerSystem : ' ';
    if (system != ' ' && !NitfReader.IsNew(version) && system is 'N' or 'S' or 'D')
      throw new NotSupportedException($"NITF 2.0 has no corners of the kind '{system}'.");

    fields.Text(system == ' ' && !NitfReader.IsNew(version) ? "N" : system.ToString(), 1);
    if (system != ' ')
      fields.Text(definition.CornerText, 60);

    fields.Number(definition.Comments.Count, 1);
    foreach (var comment in definition.Comments)
      fields.Text(comment, 80);

    fields.Text(code, 2);
    if (rate.Length > 0)
      fields.Text(rate, 4);

    if (bands <= 9)
      fields.Number(bands, 1);
    else
      fields.Number(0, 1).Number(bands, 5);

    for (var b = 0; b < bands; ++b) {
      fields.Text(representation switch {
        "MONO" => "M",
        "RGB" when b < 3 => "RGB"[b].ToString(),
        "RGB/LUT" => "LU",
        "YCbCr601" when b < 3 => b switch { 0 => "Y", 1 => "Cb", _ => "Cr" },
        _ => "",
      }, 2).Text("", 6).Text("N", 1).Text("", 3);
      if (definition.Palette is not { } palette) {
        fields.Number(0, 1);
        continue;
      }

      var colors = palette.Length / 3;
      fields.Number(3, 1).Number(colors, 5);
      for (var c = 0; c < 3; ++c)
        fields.Bytes([.. Enumerable.Range(0, colors).Select(i => palette[i * 3 + c])]);
    }

    fields.Number(0, 1)
      .Text(interleave switch { NitfInterleave.Pixel => "P", NitfInterleave.Row => "R", NitfInterleave.Sequential => "S", _ => "B" }, 1)
      .Number(across, 4).Number(down, 4)
      .Number(blockWidth > _LARGEST_BLOCK ? 0 : blockWidth, 4).Number(blockHeight > _LARGEST_BLOCK ? 0 : blockHeight, 4)
      .Number(bits, 2)
      .Number(1, 3).Number(0, 3).Number(0, 10).Text("1.0", 4)
      .Bytes(_Extensions(definition.Extensions));

    return (fields.ToArray(), data);
  }

  private static void _Check(NitfImageDefinition definition, NitfRaster raster, int bits, int significant) {
    void Require(bool condition, string message) {
      if (!condition)
        throw new ArgumentException(message, nameof(definition));
    }

    var bands = raster.Planes.Length;
    var type = definition.SampleType;
    Require(raster is { Width: >= 1 and <= 99999999, Height: >= 1 and <= 99999999 } && bands is >= 1 and <= 99999, "A NITF image needs at least one pixel and one band.");
    Require(type switch { NitfSampleType.Real => bits is 32 or 64, NitfSampleType.Complex => bits == 64, _ => bits is >= 1 and <= 16 or 32 or 64 }, $"Samples of {bits} bits are not written for this type.");
    Require(significant >= 1 && significant <= bits, $"Of {bits} bits, {significant} cannot be used.");
    Require(definition.Comments.Count <= 9, "A NITF image has room for nine comments.");
    Require(definition.Palette == null || bands == 1 && bits <= 8 && definition.Palette.Length is >= 3 and <= 768 && definition.Palette.Length % 3 == 0, "A palette needs one band of up to 8 bits and up to 256 colours.");
    Require(definition.CornerText.Length is 0 or 60, "The corners of a NITF image are 60 characters.");
    Require(raster.Missing == null || definition.Compression == NitfCompression.None, "Only a NITF image without compression can lack pixels.");
    switch (definition.Compression) {
      case NitfCompression.None:
        break;
      case NitfCompression.Bilevel:
        Require(bits == 1 && bands == 1, "Bi-level coding takes one band of one bit.");
        break;
      case NitfCompression.Jpeg:
        Require(bits == 8 && bands is 1 or 3 && type == NitfSampleType.Unsigned && definition.Palette == null, "JPEG is written for one or three bands of 8 bits.");
        break;
      case NitfCompression.LosslessJpeg:
        Require(significant >= 2 && bits <= 16 && bands is 1 or 3 && type == NitfSampleType.Unsigned, "Lossless JPEG is written for one or three bands of 2 to 16 bits.");
        break;
      case NitfCompression.Jpeg2000:
        Require(type == NitfSampleType.Unsigned && (bands == 1 && bits <= 16 || bands == 3 && bits == 8), "JPEG 2000 is written for one band of up to 16 bits or three of 8.");
        break;
      default:
        throw new NotSupportedException($"{definition.Compression} is only read.");
    }
  }

  // ------------------------------------------------------------------------------------------
  // Samples
  // ------------------------------------------------------------------------------------------

  /// <summary>Lays out the blocks, with a table in front where pixels are missing.</summary>
  private static (string Code, byte[] Data) _Plain(NitfRaster raster, int bits, NitfSampleType type, NitfInterleave interleave, int blockWidth, int blockHeight, int across, int down) {
    var bands = raster.Planes.Length;
    var pad = raster.Missing == null ? 0 : _FindPad(raster, bits, type);
    var isPerBand = interleave == NitfInterleave.Sequential;
    var (layer, perBlock) = (across * down, isPerBand ? 1 : bands);
    var count = checked(isPerBand ? layer * bands : layer);
    var length = ((long)blockWidth * blockHeight * perBlock * bits + 7) / 8;

    var isPresent = new bool[layer];
    for (var i = 0; i < layer; ++i)
      isPresent[i] = raster.Missing == null || _HasPixels(raster, i % across * blockWidth, i / across * blockHeight, blockWidth, blockHeight);

    // The table: its own length, that of its entries, how many bits the value for no pixel has, that value, and where the blocks begin.
    var hasGaps = Array.IndexOf(isPresent, false) >= 0;
    var padBytes = (bits + 7) / 8;
    var header = raster.Missing == null ? 0 : 10 + padBytes + (hasGaps ? 4L * count : 0) + 4L * count;
    var total = header + length * isPresent.Count(static p => p) * (isPerBand ? bands : 1);
    if (total > Array.MaxLength || total > 9999999999)
      throw new NotSupportedException($"A NITF image of {total} bytes is not written.");

    var result = new byte[total];
    if (header > 0) {
      BinaryPrimitives.WriteUInt32BigEndian(result, (uint)header);
      result[5] = hasGaps ? (byte)4 : (byte)0;
      result[7] = 4;
      result[9] = (byte)bits;
      for (var i = 0; i < padBytes; ++i)
        result[10 + i] = (byte)(pad >> (padBytes - 1 - i) * 8);
    }

    long position = 0;
    for (var index = 0; index < count; ++index) {
      var place = index % layer;
      var (left, top) = (place % across * blockWidth, place / across * blockHeight);
      if (header > 0) {
        var start = (uint)(isPresent[place] ? position : uint.MaxValue);
        var table = 10 + padBytes + index * 4;
        if (hasGaps) {
          BinaryPrimitives.WriteUInt32BigEndian(result.AsSpan(table), start);
          table += 4 * count;
        }

        BinaryPrimitives.WriteUInt32BigEndian(result.AsSpan(table), isPresent[place] && _LacksPixels(raster, left, top, blockWidth, blockHeight) ? start : uint.MaxValue);
      }

      if (!isPresent[place])
        continue;

      var block = result.AsSpan((int)(header + position), (int)length);
      for (var slot = 0; slot < perBlock; ++slot)
        _Pack(raster, isPerBand ? index / layer : slot, slot, perBlock, interleave, left, top, blockWidth, blockHeight, bits, pad, block);

      position += length;
    }

    return (header > 0 ? "NM" : "NC", result);
  }

  private static bool _HasPixels(NitfRaster raster, int left, int top, int width, int height) => _Any(raster, left, top, width, height, false);

  private static bool _LacksPixels(NitfRaster raster, int left, int top, int width, int height)
    => raster.Missing != null && (left + width > raster.Width || top + height > raster.Height || _Any(raster, left, top, width, height, true));

  private static bool _Any(NitfRaster raster, int left, int top, int width, int height, bool isMissing) {
    for (var y = top; y < Math.Min(raster.Height, top + height); ++y)
      if (raster.Missing!.AsSpan(y * raster.Width + left, Math.Min(width, raster.Width - left)).Contains(isMissing))
        return true;

    return false;
  }

  /// <summary>Finds a value that no pixel has in all bands, preferably one that none has in any.</summary>
  private static ulong _FindPad(NitfRaster raster, int bits, NitfSampleType type)
    => FindPad(raster, bits, type) ?? throw new NotSupportedException($"Every value of {bits} bits is in use, and none is left for the pixels that are missing.");

  /// <inheritdoc cref="_FindPad"/>
  internal static ulong? FindPad(NitfRaster raster, int bits, NitfSampleType type) {
    if (type is NitfSampleType.Real or NitfSampleType.Complex)
      return bits == 32 ? 0x7FC00000UL : type == NitfSampleType.Complex ? 0x7FC000007FC00000 : 0x7FF8000000000000UL;

    // Among one more value than there are samples, one is always free.
    var isUsed = new bool[bits <= 16 ? 1 << bits : (int)Math.Min(1L << Math.Min(bits, 32), Math.Min(Array.MaxLength, (long)raster.Count * raster.Planes.Length + 1))];
    var isUsedByAll = new bool[isUsed.Length];
    for (var i = 0; i < raster.Count; ++i) {
      if (raster.Missing?[i] == true)
        continue;

      var first = raster.Bits(0, i);
      var isSame = true;
      for (var b = 0; b < raster.Planes.Length; ++b) {
        var value = raster.Bits(b, i);
        isSame &= value == first;
        if (value < (ulong)isUsed.Length)
          isUsed[value] = true;
      }

      if (isSame && first < (ulong)isUsed.Length)
        isUsedByAll[first] = true;
    }

    var free = Array.IndexOf(isUsed, false);
    if (free < 0)
      free = Array.IndexOf(isUsedByAll, false);

    return free < 0 ? null : (ulong)free;
  }

  private static void _Pack(NitfRaster raster, int band, int slot, int slots, NitfInterleave interleave, int left, int top, int width, int height, int bits, ulong pad, Span<byte> block) {
    var (first, perRow, step) = interleave switch {
      NitfInterleave.Pixel => (slot, (long)width * slots, slots),
      NitfInterleave.Row => ((long)slot * width, (long)width * slots, 1),
      _ => ((long)slot * width * height, width, 1),
    };

    var size = raster.SampleSize;
    var isWhole = bits == size * 8;
    for (var y = 0; y < height; ++y)
      for (var x = 0; x < width; ++x) {
        var isInside = left + x < raster.Width && top + y < raster.Height;
        var index = isInside ? (top + y) * raster.Width + left + x : 0;
        var value = isInside && raster.Missing?[index] != true ? raster.Bits(band, index) : pad;
        var at = first + y * perRow + (long)x * step;
        if (isWhole) {
          var target = block.Slice((int)(at * size), size);
          for (var i = size - 1; i >= 0; --i, value >>= 8)
            target[i] = (byte)value;
          continue;
        }

        at *= bits;
        for (int open = bits, take; open > 0; open -= take, at += take) {
          var free = 8 - (int)(at & 7);
          take = Math.Min(free, open);
          block[(int)(at >> 3)] |= (byte)(((int)(value >> open - take) & (1 << take) - 1) << free - take);
        }
      }
  }

  private static byte[] _Bilevel(NitfRaster raster) {
    var stride = (raster.Width + 7) / 8;
    var rows = new byte[stride * raster.Height];
    for (var i = 0; i < raster.Count; ++i)
      if (raster.Planes[0][i] != 0)
        rows[i / raster.Width * stride + (i % raster.Width >> 3)] |= (byte)(0x80 >> (i % raster.Width & 7));

    return CcittG3Encoder.Encode(rows, raster.Width, raster.Height, leadingEndOfLine: true, returnToControl: true);
  }

  private static byte[] _Jpeg(NitfRaster raster, int width, int height, int across, int down, int bits, int quality, bool isLossless) {
    using var result = new MemoryStream();
    var size = raster.SampleSize;
    for (var index = 0; index < across * down; ++index) {
      var (left, top) = (index % across * width, index / across * height);

      // The last pixel of a row is repeated up to the end of the block, which keeps JPEG from seeing an edge there.
      var planes = Array.ConvertAll(raster.Planes, plane => {
        var block = new byte[width * height * size];
        for (var y = 0; y < height; ++y) {
          var row = Math.Min(top + y, raster.Height - 1) * raster.Width;
          var columns = Math.Min(width, raster.Width - left);
          plane.AsSpan((row + left) * size, columns * size).CopyTo(block.AsSpan(y * width * size));
          for (var x = columns; x < width; ++x)
            block.AsSpan((y * width + columns - 1) * size, size).CopyTo(block.AsSpan((y * width + x) * size));
        }

        return block;
      });
      result.Write(NitfJpeg.Encode(planes, size, width, height, across, down, bits, quality, isLossless));
    }

    return result.ToArray();
  }

  private static byte[] _Jpeg2000(NitfRaster raster, int bits) {
    if (raster.Planes.Length == 1) {
      var samples = new int[raster.Count];
      for (var i = 0; i < samples.Length; ++i)
        samples[i] = (int)raster.Bits(0, i);

      return Jpeg2000Writer.ToCodestreamBytes(raster.Width, raster.Height, bits, samples);
    }

    var pixels = new byte[raster.Count * 3];
    for (var c = 0; c < 3; ++c)
      for (var i = 0; i < raster.Count; ++i)
        pixels[i * 3 + c] = raster.Planes[c][i];

    return Jpeg2000Writer.ToCodestreamBytes(new() { Width = raster.Width, Height = raster.Height, ComponentCount = 3, BitsPerComponent = 8, DecompositionLevels = 5, PixelData = pixels });
  }
}
