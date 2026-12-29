using System;
using System.Collections.Generic;

namespace FileFormat.YanagisawaPic;

/// <summary>Writes Yanagisawa's PIC (.pic).</summary>
/// <remarks>Written from the description by the format's author (1993-09-26).</remarks>
public static class YanagisawaPicWriter {

  /// <summary>Loaders of 16-colour pictures on the X68000 keep only so many rows of chains; none may cross this one.</summary>
  private const int _CHAIN_ROWS = 512;

  /// <summary>The first loader reads ahead and fails without some bytes behind the picture.</summary>
  private const int _READ_AHEAD = 2;

  public static byte[] ToBytes(YanagisawaPicFile file) {
    _Check(file);

    var bytes = new List<byte>(file.Comment.Length + file.Dummy.Length + 1024);
    bytes.AddRange(YanagisawaPicReader.Magic.ToArray());
    bytes.AddRange(file.Comment);
    bytes.Add(YanagisawaPicReader.CommentEnd);
    bytes.AddRange(file.Dummy);
    bytes.Add(YanagisawaPicReader.DummyEnd);

    var bits = new _Bits(bytes);
    bits.Write(0, 8);
    bits.Write(file.Mode << 4 | (int)file.Model, 8);
    bits.Write(file.Depth, 16);
    bits.Write(file.Width, 16);
    bits.Write(file.StoredHeight, 16);
    if (file.HasExtension) {
      bits.Write((ushort)file.X, 16);
      bits.Write((ushort)file.Y, 16);
      bits.Write(file.HorizontalAspect, 8);
      bits.Write(file.VerticalAspect, 8);
    }

    if (file.HasPalette) {
      if (file.Model == YanagisawaPicModel.Generic)
        bits.Write(file.PaletteBits, 8);

      foreach (var entry in file.Palette)
        bits.Write(entry, file.PaletteEntryBits);

      bits.FillByte();
    }

    _Compress(bits, file, file.IsPaired ? _Join(file.ColorCodes) : file.ColorCodes);
    bits.FillByte();
    bytes.AddRange(new byte[_READ_AHEAD]);
    return [.. bytes];
  }

  private static void _Check(YanagisawaPicFile file) {
    if (file.Validate() is { } error)
      throw new ArgumentException(error, nameof(file));

    if (file.Height != file.StoredHeight * (file.IsPaired ? 2 : 1))
      throw new ArgumentException("A PIC with pairs of pixels has an even number of lines.", nameof(file));

    if (file.Width > YanagisawaPicFile.MaximumExtent || file.StoredHeight > YanagisawaPicFile.MaximumExtent || (long)file.Width * file.Height > YanagisawaPicFile.MaximumPixels)
      throw new ArgumentException($"{file.Width}x{file.Height} is too large for a PIC, which has up to {YanagisawaPicFile.MaximumExtent} pixels a side and {YanagisawaPicFile.MaximumPixels} in all.", nameof(file));

    if (file.Comment.AsSpan().Contains(YanagisawaPicReader.CommentEnd))
      throw new ArgumentException("The comment of a PIC cannot contain the byte 0x1A, which ends it.", nameof(file));

    if (file.Dummy.AsSpan().Contains(YanagisawaPicReader.DummyEnd))
      throw new ArgumentException("What follows the comment of a PIC cannot contain the byte 0, which ends it.", nameof(file));

    if (file.ColorCodes.Length != file.Width * file.Height)
      throw new ArgumentException($"{file.Width}x{file.Height} pixels need as many colour codes, not {file.ColorCodes.Length}.", nameof(file));

    if (file.ColorCodes.AsSpan().ContainsAnyExceptInRange(0, (1 << file.PixelBits) - 1))
      throw new ArgumentException($"A colour code has more than {file.PixelBits} bits.", nameof(file));

    if (!file.HasPalette)
      return;

    if (file is { Model: YanagisawaPicModel.Generic, PaletteBits: < 1 or > 8 })
      throw new ArgumentException($"The palette of a PIC has 1 to 8 bits a component, not {file.PaletteBits}.", nameof(file));

    if (file.Palette.Length != 1 << file.Depth || file.Palette.AsSpan().ContainsAnyExceptInRange(0, (1 << file.PaletteEntryBits) - 1))
      throw new ArgumentException($"A PIC of {file.Depth} bits has a palette of {1 << file.Depth} colours with {file.PaletteEntryBits} bits.", nameof(file));
  }

  private static void _Compress(_Bits bits, YanagisawaPicFile file, int[] codes) {
    // The first pixel is always written: what a picture opens with that does not say is a different colour in every reader.
    var changes = new bool[codes.Length];
    changes[0] = true;
    for (var i = 1; i < codes.Length; ++i)
      changes[i] = codes[i] != codes[i - 1];

    var cache = file.HasCache ? new YanagisawaPicCache(canFind: true) : null;
    var rows = file is { Model: YanagisawaPicModel.X68000, Depth: 4 } ? _CHAIN_ROWS : int.MaxValue;
    var at = -1;
    for (;;) {
      var distance = changes.AsSpan(at + 1).IndexOf(true);
      if (distance < 0) {
        bits.WriteLength(codes.Length - at);
        return;
      }

      bits.WriteLength(distance + 1);
      at += distance + 1;
      _WriteColor(bits, codes[at], file.Depth, cache);
      _WriteChain(bits, file.Width, at, rows, codes, changes);
    }
  }

  private static void _WriteColor(_Bits bits, int color, int depth, YanagisawaPicCache? cache) {
    if (cache == null) {
      bits.Write(color, depth);
      return;
    }

    if (cache.TryFind(color, out var place)) {
      cache.Use(place);
      bits.Write(1 << 7 | place, 8);
      return;
    }

    bits.Write(0, 1);
    bits.Write(color, depth);
    cache.Add(color);
  }

  /// <summary>Follows the changes to the same colour downwards and takes them out, for the chain says where they are.</summary>
  private static void _WriteChain(_Bits bits, int width, int start, int rows, int[] codes, bool[] changes) {
    var color = codes[start];
    var (y, x) = Math.DivRem(start, width);
    var isOpen = false;
    while (++y < codes.Length / width && y % rows != 0) {
      var below = y * width;
      var (step, code, size) =
        Continues(0) ? (0, 0b10, 2)
        : Continues(-1) ? (-1, 0b01, 2)
        : Continues(1) ? (1, 0b11, 2)
        : Continues(-2) ? (-2, 0b0010, 4)
        : Continues(2) ? (2, 0b0011, 4)
        : default;
      if (size == 0)
        break;

      if (!isOpen)
        bits.Write(1, 1);

      isOpen = true;
      bits.Write(code, size);
      x += step;
      changes[below + x] = false;

      bool Continues(int aside) => x + aside >= 0 && x + aside < width && changes[below + x + aside] && codes[below + x + aside] == color;
    }

    bits.Write(0, isOpen ? 3 : 1);
  }

  private static int[] _Join(int[] codes) {
    var result = new int[codes.Length / 2];
    for (var i = 0; i < result.Length; ++i)
      result[i] = codes[2 * i + 1] << 8 | codes[2 * i];

    return result;
  }

  private sealed class _Bits(List<byte> bytes) {

    private int _current;
    private int _count;

    /// <summary>Writes up to 24 bits, the highest first.</summary>
    public void Write(int value, int count) {
      this._current = this._current << count | value;
      this._count += count;
      while (this._count >= 8) {
        this._count -= 8;
        bytes.Add((byte)(this._current >> this._count));
      }

      this._current &= (1 << this._count) - 1;
    }

    /// <summary>Writes a length of 1 or more: 1 and 2 in one bit, 3 to 6 in two, and so on, after the ones and the zero that say how many.</summary>
    public void WriteLength(int length) {
      var count = 31 - int.LeadingZeroCount(length + 1);
      for (var i = 1; i < count; ++i)
        this.Write(1, 1);

      this.Write(0, 1);
      var rest = length + 1 - (1 << count);
      if (count > 16)
        this.Write(rest >> 16, count - 16);

      this.Write(rest & 0xFFFF, Math.Min(count, 16));
    }

    public void FillByte() {
      if (this._count > 0)
        this.Write(0, 8 - this._count);
    }
  }
}
