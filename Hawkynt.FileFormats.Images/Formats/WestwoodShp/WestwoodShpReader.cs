using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;

namespace FileFormat.WestwoodShp;

/// <summary>Reads Westwood SHP sprites in both the Tiberian Dawn and the Tiberian Sun layout.</summary>
public static class WestwoodShpReader {

  internal const int TdHeaderSize = 14;
  internal const int TdEntrySize = 8;
  internal const int TsHeaderSize = 8;
  internal const int TsEntrySize = 24;

  internal const byte FormatLcw = 0x80;
  internal const byte FormatXorBase = 0x40;
  internal const byte FormatXorChain = 0x20;

  /// <summary>Tiberian Dawn header flag naming a palette after the offset table.</summary>
  internal const int TdPaletteFlag = 1;

  /// <summary>Tiberian Sun frame flag: the frame has transparent pixels.</summary>
  internal const uint TsTransparentFlag = 1;

  /// <summary>Tiberian Sun frame flag: the rows are RLE-zero, each led by its length; only set together with <see cref="TsTransparentFlag"/>.</summary>
  internal const uint TsRleFlag = 2;

  /// <summary>Pixels the frames of one file may add up to; more is damage, not a sprite.</summary>
  private const long _MAX_TOTAL_PIXELS = 1L << 28;

  /// <summary>Most a byte of LCW can expand to: a four-byte fill of 65535.</summary>
  private const int _LCW_MAX_RATIO = 16384;

  /// <summary>Most a byte of RLE-zero can expand to: a two-byte run of 255.</summary>
  private const int _RLE_MAX_RATIO = 128;

  /// <summary>Reads the sprite and, beside it, the palette the reader can find.</summary>
  /// <remarks>
  /// A <c>.pal</c> of the sprite's own name first, then <c>unittem.pal</c> or <c>temperat.pal</c>
  /// in the same folder, the unit and temperate-theatre palettes the games draw most sprites with.
  /// </remarks>
  public static WestwoodShpFile FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    if (!file.Exists)
      throw new FileNotFoundException("SHP file not found.", file.FullName);

    var sprite = FromSpan(File.ReadAllBytes(file.FullName));
    if (sprite.Palette != null)
      return sprite;

    var candidates = new List<string> { Path.ChangeExtension(file.FullName, WestwoodShpFile.CompanionExtension) };
    if (file.DirectoryName is { } directory)
      foreach (var name in (string[])["unittem.pal", "UNITTEM.PAL", "temperat.pal", "TEMPERAT.PAL"])
        candidates.Add(Path.Combine(directory, name));

    foreach (var path in candidates)
      if (WestwoodShpPalette.TryRead(new FileInfo(path)) is { } palette)
        return sprite with { Palette = palette };

    return sprite;
  }

  public static WestwoodShpFile FromStream(Stream stream) => FromSpan(StreamBytes.ReadAll(stream));

  public static WestwoodShpFile FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return FromSpan(data);
  }

  public static WestwoodShpFile FromSpan(ReadOnlySpan<byte> data) => _Parse(data, false, out var error) ?? throw new InvalidDataException(error);

  /// <summary>Whether the bytes are a complete, consistent SHP of either layout, decided without decoding a frame.</summary>
  public static bool IsValid(ReadOnlySpan<byte> data) => _Parse(data, true, out _) != null;

  internal static ushort ReadUInt16(ReadOnlySpan<byte> data, int at) => BinaryPrimitives.ReadUInt16LittleEndian(data[at..]);
  internal static uint ReadUInt32(ReadOnlySpan<byte> data, int at) => BinaryPrimitives.ReadUInt32LittleEndian(data[at..]);

  private static WestwoodShpFile? _Parse(ReadOnlySpan<byte> data, bool validateOnly, out string error) {
    if (data.Length < TsHeaderSize) {
      error = "Data too small for an SHP header.";
      return null;
    }

    try {
      return ReadUInt16(data, 0) == 0 ? _ParseTs(data, validateOnly, out error) : _ParseTd(data, validateOnly, out error);
    } catch (InvalidDataException e) {
      error = e.Message;
      return null;
    }
  }

  private static WestwoodShpFile? _ParseTd(ReadOnlySpan<byte> data, bool validateOnly, out string error) {
    error = string.Empty;
    int count = ReadUInt16(data, 0);
    if (data.Length < TdHeaderSize) {
      error = "Data too small for a Tiberian Dawn SHP header.";
      return null;
    }

    int width = ReadUInt16(data, 6);
    int height = ReadUInt16(data, 8);
    var flags = ReadUInt16(data, 12);
    if (width == 0 || height == 0) {
      error = $"SHP frames of {width}x{height} have no area.";
      return null;
    }

    var tableEnd = TdHeaderSize + (long)TdEntrySize * (count + 2);
    var dataStart = tableEnd + ((flags & TdPaletteFlag) != 0 ? WestwoodShpPalette.Size : 0);
    if (dataStart > data.Length) {
      error = $"SHP offset table for {count} frames runs past the end of the file.";
      return null;
    }

    var offsets = new int[count + 2];
    var formats = new byte[count];
    var references = new int[count];
    for (var i = 0; i < count + 2; ++i) {
      var entry = ReadUInt32(data, TdHeaderSize + TdEntrySize * i);
      offsets[i] = (int)(entry & 0xFFFFFF);
      if (i >= count)
        continue;

      formats[i] = (byte)(entry >> 24);
      references[i] = (int)(ReadUInt32(data, TdHeaderSize + TdEntrySize * i + 4) & 0xFFFFFF);
    }

    // The entry after the frames holds the file length; a file with a WSA-style loop frame has it one later.
    if (offsets[count] != data.Length && offsets[count + 1] != data.Length) {
      error = "SHP end-of-file entry does not match the file length.";
      return null;
    }

    var pixels = (long)width * height;
    if (pixels * count > _MAX_TOTAL_PIXELS || pixels > (data.Length - dataStart) * (long)_LCW_MAX_RATIO) {
      error = $"SHP of {count} frames at {width}x{height} is larger than its data can describe.";
      return null;
    }

    var baseFrame = new int[count];
    for (var i = 0; i < count; ++i) {
      if (offsets[i] < dataStart || offsets[i] >= data.Length) {
        error = $"SHP frame {i} data offset {offsets[i]} lies outside the frame data.";
        return null;
      }

      switch (formats[i]) {
        case FormatLcw:
          baseFrame[i] = -1;
          break;
        case FormatXorBase: {
          var found = Array.IndexOf(offsets, references[i], 0, count);
          if (found < 0 || formats[found] != FormatLcw) {
            error = $"SHP frame {i} refers to offset {references[i]}, which is no LCW frame.";
            return null;
          }

          baseFrame[i] = found;
          break;
        }
        case FormatXorChain:
          if (i == 0) {
            error = "SHP frame 0 cannot be an XOR chain of a previous frame.";
            return null;
          }

          baseFrame[i] = i - 1;
          break;
        default:
          error = $"SHP frame {i} has unknown format 0x{formats[i]:X2}.";
          return null;
      }
    }

    byte[]? palette = null;
    if ((flags & TdPaletteFlag) != 0)
      palette = WestwoodShpPalette.Read(data.Slice((int)tableEnd, WestwoodShpPalette.Size));

    if (validateOnly)
      return new WestwoodShpFile { Variant = WestwoodShpVariant.TiberianDawn, Width = width, Height = height, Frames = [] };

    // LCW frames stand alone; XOR frames apply to a decoded LCW frame or to the frame before them.
    var decoded = new byte[count][];
    for (var i = 0; i < count; ++i)
      if (formats[i] == FormatLcw)
        decoded[i] = WestwoodLcw.Decompress(data[offsets[i]..], (int)pixels);

    for (var i = 0; i < count; ++i) {
      if (formats[i] == FormatLcw)
        continue;

      var target = decoded[baseFrame[i]].AsSpan().ToArray();
      ApplyXorDelta(data[offsets[i]..], target);
      decoded[i] = target;
    }

    var frames = new WestwoodShpFrame[count];
    for (var i = 0; i < count; ++i)
      frames[i] = new(0, 0, width, height, decoded[i]);

    return new WestwoodShpFile {
      Variant = WestwoodShpVariant.TiberianDawn,
      Width = width,
      Height = height,
      XPos = ReadUInt16(data, 2),
      YPos = ReadUInt16(data, 4),
      Frames = frames,
      Palette = palette,
    };
  }

  private static WestwoodShpFile? _ParseTs(ReadOnlySpan<byte> data, bool validateOnly, out string error) {
    error = string.Empty;
    int width = ReadUInt16(data, 2);
    int height = ReadUInt16(data, 4);
    int count = ReadUInt16(data, 6);
    if (width == 0 || height == 0 || count == 0) {
      error = $"Tiberian Sun SHP of {count} frames at {width}x{height} is empty.";
      return null;
    }

    if ((long)width * height > _MAX_TOTAL_PIXELS) {
      error = $"Tiberian Sun SHP canvas {width}x{height} is too large.";
      return null;
    }

    var tableEnd = TsHeaderSize + (long)TsEntrySize * count;
    if (tableEnd > data.Length) {
      error = $"SHP frame table for {count} frames runs past the end of the file.";
      return null;
    }

    long total = 0;
    var frames = new WestwoodShpFrame[validateOnly ? 0 : count];
    for (var i = 0; i < count; ++i) {
      var at = TsHeaderSize + TsEntrySize * i;
      int x = ReadUInt16(data, at);
      int y = ReadUInt16(data, at + 2);
      int w = ReadUInt16(data, at + 4);
      int h = ReadUInt16(data, at + 6);
      var flags = ReadUInt32(data, at + 8);
      var color = ReadUInt32(data, at + 12);
      var offset = ReadUInt32(data, at + 20);
      var rle = (flags & 0xFF) == (TsTransparentFlag | TsRleFlag);
      if ((flags & 0xFF) == TsRleFlag) {
        error = $"SHP frame {i} has flags 2 (RLE without transparency), which the sources describe differently.";
        return null;
      }

      if (offset != 0 && w > 0 && h > 0) {
        if (offset < tableEnd || offset >= data.Length) {
          error = $"SHP frame {i} data offset {offset} lies outside the file.";
          return null;
        }

        var available = data.Length - (long)offset;
        var limit = rle ? available * _RLE_MAX_RATIO : available;
        if ((long)w * h > limit || (rle && h * 2L > available)) {
          error = $"SHP frame {i} of {w}x{h} does not fit the data after it.";
          return null;
        }
      }

      if (x + w > width || y + h > height) {
        error = $"SHP frame {i} at {x},{y} of {w}x{h} lies outside the {width}x{height} canvas.";
        return null;
      }

      total += (long)w * h;
      if (total > _MAX_TOTAL_PIXELS) {
        error = "SHP frames add up to more pixels than a sprite can have.";
        return null;
      }

      if (validateOnly)
        continue;

      var pixels = new byte[w * h];
      if (offset != 0 && w > 0 && h > 0) {
        if (rle)
          _DecodeRleZero(data, (int)offset, w, h, pixels);
        else
          data.Slice((int)offset, w * h).CopyTo(pixels);
      }

      frames[i] = new(x, y, w, h, pixels, color);
    }

    return new WestwoodShpFile { Variant = WestwoodShpVariant.TiberianSun, Width = width, Height = height, Frames = frames };
  }

  /// <summary>Rows each led by their length (counting its own two bytes); 0 then n is n transparent pixels.</summary>
  private static void _DecodeRleZero(ReadOnlySpan<byte> data, int at, int width, int height, byte[] pixels) {
    for (var y = 0; y < height; ++y) {
      if (data.Length - at < 2)
        throw new InvalidDataException($"SHP RLE row {y} runs past the end of the file.");

      var length = ReadUInt16(data, at);
      if (length < 2 || length > data.Length - at)
        throw new InvalidDataException($"SHP RLE row {y} states {length} bytes, which the file does not have.");

      var row = data.Slice(at + 2, length - 2);
      at += length;
      var x = 0;
      for (var i = 0; i < row.Length && x < width; ++i) {
        if (row[i] != 0) {
          pixels[y * width + x++] = row[i];
          continue;
        }

        if (++i >= row.Length)
          break;

        x += row[i];
      }
    }
  }

  /// <summary>Applies Westwood's XOR delta ("format40") to a picture in place.</summary>
  internal static void ApplyXorDelta(ReadOnlySpan<byte> source, Span<byte> target) {
    var sp = 0;
    var dp = 0;
    while (true) {
      var command = _Byte(source, sp++);
      if ((command & 0x80) != 0) {
        if (command != 0x80) {
          dp += command & 0x7F;
          continue;
        }

        var word = _Byte(source, sp) | _Byte(source, sp + 1) << 8;
        sp += 2;
        if (word == 0)
          return;

        var count = word & 0x3FFF;
        if ((word & 0x8000) == 0) {
          dp += word;
        } else if ((word & 0x4000) == 0) {
          _Check(dp, count, target.Length);
          for (var i = 0; i < count; ++i)
            target[dp++] ^= _Byte(source, sp++);
        } else {
          var value = _Byte(source, sp++);
          _Check(dp, count, target.Length);
          for (var i = 0; i < count; ++i)
            target[dp++] ^= value;
        }
      } else if (command == 0) {
        int count = _Byte(source, sp++);
        var value = _Byte(source, sp++);
        _Check(dp, count, target.Length);
        for (var i = 0; i < count; ++i)
          target[dp++] ^= value;
      } else {
        _Check(dp, command, target.Length);
        for (var i = 0; i < command; ++i)
          target[dp++] ^= _Byte(source, sp++);
      }
    }
  }

  private static byte _Byte(ReadOnlySpan<byte> source, int at)
    => at < source.Length ? source[at] : throw new InvalidDataException("SHP XOR delta runs past the end of the file.");

  private static void _Check(int at, int count, int length) {
    if (at + count > length)
      throw new InvalidDataException("SHP XOR delta writes past the end of the frame.");
  }
}
