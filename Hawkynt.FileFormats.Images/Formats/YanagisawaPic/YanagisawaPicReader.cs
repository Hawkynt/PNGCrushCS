using System;
using System.Buffers.Binary;
using System.IO;
using FileFormat.Core;

namespace FileFormat.YanagisawaPic;

/// <summary>Reads Yanagisawa's PIC (.pic) from bytes, streams, or file paths.</summary>
/// <remarks>
/// Converted from <c>src/lib/pic.c</c> of wuimg and <c>DecodeX68KPic</c> of RECOIL, see the notices beside this file, and
/// checked against the description by the format's author (1993-09-26).
/// </remarks>
public static class YanagisawaPicReader {

  internal const byte CommentEnd = 0x1A;
  internal const byte DummyEnd = 0;
  internal const int FieldsSize = 10;

  /// <summary>Position and shape of the pixels.</summary>
  internal const int ExtensionSize = 6;

  /// <summary>The bits in front of the longest length that is taken; it is far beyond the largest picture.</summary>
  private const int _MOST_LENGTH_BITS = 30;

  private const int _LIKELY_PIXELS_A_BYTE = 64;

  private const string _INCOMPLETE = "The header of the PIC file is not complete.";

  internal static ReadOnlySpan<byte> Magic => "PIC"u8;

  public static YanagisawaPicFile FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    if (!file.Exists)
      throw new FileNotFoundException("PIC file not found.", file.FullName);

    return FromSpan(File.ReadAllBytes(file.FullName));
  }

  public static YanagisawaPicFile FromStream(Stream stream) => FromSpan(StreamBytes.ReadAll(stream));

  public static YanagisawaPicFile FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return FromSpan(data);
  }

  public static YanagisawaPicFile FromSpan(ReadOnlySpan<byte> data) {
    var error = _TryReadHeader(data, out var file, out var position);
    if (error != null)
      throw new InvalidDataException(error);

    if ((long)file.Width * file.Height > YanagisawaPicFile.MaximumPixels)
      throw new InvalidDataException($"A PIC of {file.Width}x{file.Height} is larger than any that is read here ({YanagisawaPicFile.MaximumPixels} pixels).");

    var bits = new _Bits(data[position..]);
    var palette = Array.Empty<int>();
    if (file.HasPalette) {
      palette = new int[1 << file.Depth];
      foreach (ref var entry in palette.AsSpan())
        entry = bits.Read(file.PaletteEntryBits);

      bits.SkipToByte();
    }

    // A few bytes can state a huge picture. They are followed once without one then, which shows whether they fill it.
    var count = file.Width * file.StoredHeight;
    if (count > (long)_LIKELY_PIXELS_A_BYTE * data.Length)
      _Expand(bits, file, count, []);

    var codes = new int[count];
    codes.AsSpan().Fill(-1);
    _Expand(bits, file, count, codes);
    return file with { Palette = palette, ColorCodes = file.IsPaired ? _Split(codes) : codes };
  }

  /// <summary>Whether a header with a known model, mode and depth opens the data, or as much of one as there is room for.</summary>
  /// <remarks>The comment comes first and may be long. The loaders of the time agreed on "/MM/" to open those that say more than words.</remarks>
  internal static bool IsPic(ReadOnlySpan<byte> data) => _TryReadHeader(data, out _, out _) switch {
    null => true,
    _INCOMPLETE => data.StartsWith("PIC/MM/"u8),
    _ => false,
  };

  internal static ImageInfo? ReadInfo(ReadOnlySpan<byte> data) => _TryReadHeader(data, out var file, out _) == null
    ? new(file.Width, file.Height, file.PixelBits, file.HasPalette ? "Indexed" : "RGB", "PIC")
    : null;

  /// <summary>Reads up to the palette or the compressed data; gives what is wrong with it, or null.</summary>
  private static string? _TryReadHeader(ReadOnlySpan<byte> data, out YanagisawaPicFile file, out int position) {
    file = default;
    position = 0;
    var opening = Math.Min(data.Length, Magic.Length);
    if (!data[..opening].SequenceEqual(Magic[..opening]))
      return "A PIC file opens with the letters PIC.";

    if (opening < Magic.Length)
      return _INCOMPLETE;

    var comment = data[Magic.Length..];
    var length = comment.IndexOf(CommentEnd);
    if (length < 0)
      return _INCOMPLETE;

    var dummy = comment[(length + 1)..];
    var dummyLength = dummy.IndexOf(DummyEnd);
    if (dummyLength < 0)
      return _INCOMPLETE;

    var fields = dummy[(dummyLength + 1)..];
    if (fields.Length > 0 && fields[0] != 0)
      return $"The reserved byte of a PIC header is 0, not {fields[0]}.";

    if (fields.Length < FieldsSize)
      return _INCOMPLETE;

    var result = new YanagisawaPicFile {
      Comment = comment[..length].ToArray(),
      Dummy = dummy[..dummyLength].ToArray(),
      Model = (YanagisawaPicModel)(fields[1] & 15),
      Mode = fields[1] >> 4,
      Depth = BinaryPrimitives.ReadUInt16BigEndian(fields[2..]),
      Width = BinaryPrimitives.ReadUInt16BigEndian(fields[4..]),
      Height = BinaryPrimitives.ReadUInt16BigEndian(fields[6..]),
    };
    fields = fields[8..];
    var error = result.Validate();
    if (error != null)
      return error;

    if (result.IsPaired)
      result = result with { Height = result.Height * 2 };

    if (result.HasExtension) {
      if (fields.Length < ExtensionSize)
        return _INCOMPLETE;

      result = result with {
        X = BinaryPrimitives.ReadInt16BigEndian(fields),
        Y = BinaryPrimitives.ReadInt16BigEndian(fields[2..]),
        HorizontalAspect = fields[4],
        VerticalAspect = fields[5],
      };
      fields = fields[ExtensionSize..];
      if (result is { Mode: 15, HorizontalAspect: 0 } or { Mode: 15, VerticalAspect: 0 })
        return "A PIC of mode 15 states the shape of its pixels, but this one does not.";
    }

    if (result is { Model: YanagisawaPicModel.Generic, HasPalette: true }) {
      if (fields.Length < 1)
        return _INCOMPLETE;

      result = result with { PaletteBits = fields[0] };
      fields = fields[1..];
      if (result.PaletteBits is < 1 or > 8)
        return $"The palette of a PIC has 1 to 8 bits a component, not {result.PaletteBits}.";
    }

    file = result;
    position = data.Length - fields.Length;
    return null;
  }

  /// <summary>Follows the compressed data and puts it into <paramref name="codes"/>, or only checks it where that is empty.</summary>
  /// <remarks>
  /// The picture is one long line. A length leads to the next pixel that differs from the one before it; its colour
  /// follows, and then the chain: where pixels of the same colour do so in the lines below, each up to two aside.
  /// </remarks>
  private static void _Expand(_Bits bits, YanagisawaPicFile file, int count, Span<int> codes) {
    var cache = file.HasCache ? new YanagisawaPicCache(canFind: false) : null;
    var at = -1L;
    var color = 0;
    for (;;) {
      var next = at + bits.ReadLength();
      if (codes.Length > 0)
        for (var i = (int)at + 1; i < Math.Min(next, count); ++i)
          if (codes[i] < 0)
            codes[i] = color;
          else
            color = codes[i];

      if (next >= count)
        return;

      at = next;
      color = _ReadColor(ref bits, file.Depth, cache);
      if (codes.Length > 0)
        codes[(int)at] = color;

      // The last pixel has nothing below it, and some writers end right here.
      if (at == count - 1)
        return;

      if (bits.Read(1) != 0)
        _ReadChain(ref bits, file.Width, (int)at, color, count, codes);
    }
  }

  private static int _ReadColor(ref _Bits bits, int depth, YanagisawaPicCache? cache) {
    if (cache == null)
      return bits.Read(depth);

    if (bits.Read(1) != 0)
      return cache.Use(bits.Read(7));

    var color = bits.Read(depth);
    cache.Add(color);
    return color;
  }

  private static void _ReadChain(ref _Bits bits, int width, int start, int color, int count, Span<int> codes) {
    for (long at = start;;) {
      int step;
      switch (bits.Read(2)) {
        case 0:
          if (bits.Read(1) == 0)
            return;

          step = bits.Read(1) == 0 ? -2 : 2;
          break;
        case 1:
          step = -1;
          break;
        case 2:
          step = 0;
          break;
        default:
          step = 1;
          break;
      }

      // xv writes chains that leave a line at one side and go on at the other, so only the picture is the limit.
      at += width + step;
      if (at <= start || at >= count)
        throw new InvalidDataException("A chain of the PIC file leaves the picture; the file is damaged.");

      if (codes.Length > 0)
        codes[(int)at] = color;
    }
  }

  /// <summary>Takes apart pixels that are two of 8 bits, the lower one first. Every line becomes two.</summary>
  private static int[] _Split(int[] pairs) {
    var result = new int[pairs.Length * 2];
    for (var i = 0; i < pairs.Length; ++i)
      (result[2 * i], result[2 * i + 1]) = (pairs[i] & 255, pairs[i] >> 8);

    return result;
  }

  private ref struct _Bits(ReadOnlySpan<byte> data) {

    private readonly ReadOnlySpan<byte> _data = data;
    private long _position;

    /// <summary>Reads up to 24 bits, the highest first.</summary>
    public int Read(int count) {
      if (this._position + count > this._data.Length * 8L)
        throw new InvalidDataException("The PIC file ends before its picture does.");

      var from = (int)(this._position >> 3);
      if (!BinaryPrimitives.TryReadUInt32BigEndian(this._data[from..], out var result))
        for (var i = 0; i < 4; ++i)
          result = result << 8 | (from + i < this._data.Length ? this._data[from + i] : 0u);

      result = result << (int)(this._position & 7) >> (32 - count);
      this._position += count;
      return (int)result;
    }

    /// <summary>Reads a length: ones and a zero say how many bits it has.</summary>
    public long ReadLength() {
      var count = 1;
      while (this.Read(1) != 0)
        if (++count > _MOST_LENGTH_BITS)
          throw new InvalidDataException("A length in the PIC file is larger than any picture; the file is damaged.");

      var high = count > 16 ? (long)this.Read(count - 16) << 16 : 0;
      return high + this.Read(Math.Min(count, 16)) + (1L << count) - 1;
    }

    public void SkipToByte() => this._position = (this._position + 7) & ~7L;
  }
}
