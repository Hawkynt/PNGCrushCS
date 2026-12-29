using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Numerics;
using FileFormat.Core;
using FileFormat.Pict;

namespace FileFormat.MacResource;

/// <summary>Makes resources of pictures.</summary>
internal static class MacResourceEncoder {

  /// <summary>The lowest number a program may give; those below are for the System.</summary>
  public const short FirstId = 128;

  private const int _LONGEST_ROW = 0x3FFE, _OPAQUE = 128, _COLORS = 256;
  private const uint _SCREEN_RESOLUTION = 0x00480000;

  // ------------------------------------------------------------------------------------------
  // Whole files
  // ------------------------------------------------------------------------------------------

  public static MacResourceFile Encode(IReadOnlyList<RawImage> images) {
    ArgumentNullException.ThrowIfNull(images);
    if (images.Count == 0)
      throw new ArgumentException("A resource file of pictures has at least one.", nameof(images));

    // Icons in black and white come first: they may be the masks of others in the list.
    var made = new MacResource[images.Count];
    var masks = new List<MacResource>();
    var used = new Dictionary<(string Type, short Id), MacResource>();
    foreach (var i in Enumerable.Range(0, images.Count).OrderBy(i => MacIconKind.All.TryGetValue(_Text(images[i], MacResourceDecoder.TypeKey) ?? string.Empty, out var kind) && kind.Bits == 1 ? 0 : 1)) {
      var image = images[i];
      var resources = _EncodeAsItWas(image) ?? Encode(image, _TypeFor(image), FirstId);
      var id = short.TryParse(_Text(image, MacResourceDecoder.IdKey), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var stated) ? stated : FirstId;
      while (resources.Any(r => used.TryGetValue((r.Type, id), out var other) && !(r != resources[0] && _HasSameMask(r, other))))
        id = id == short.MaxValue ? short.MinValue : (short)(id + 1);

      var name = _Text(image, MacResourceDecoder.NameKey);
      for (var j = 0; j < resources.Count; ++j) {
        var resource = resources[j] with { Id = id, Name = name is { Length: <= byte.MaxValue } ? name : null };
        if (j == 0)
          made[i] = resource;
        else if (!used.ContainsKey((resource.Type, id)))
          masks.Add(resource);

        used.TryAdd((resource.Type, id), resource);
      }
    }

    return new([.. made, .. masks]);
  }

  private static bool _HasSameMask(MacResource first, MacResource second) {
    var kind = MacIconKind.All[first.Type];
    return second.Data.Length == 2 * kind.MaskSize && first.Data.Span[kind.MaskSize..].SequenceEqual(second.Data.Span[kind.MaskSize..]);
  }

  /// <summary>A picture that came from a resource becomes one of the same type again, unless that would change it.</summary>
  private static List<MacResource>? _EncodeAsItWas(RawImage image) {
    var type = _Text(image, MacResourceDecoder.TypeKey) switch {
      "PAT#" => "PAT ", // one of a list is on its own now
      "ppt#" => "ppat",
      var other => other,
    };
    if (type == null || !IsWritable(type) || !_FitsInto(image, type))
      return null;

    var result = Encode(image, type, FirstId);
    var drawn = MacResourceFile.ToRawImage(new(result), 0).ToRgba32();
    var original = image.ToRgba32();
    for (var i = 0; i < original.Length; i += 4)
      if (original[i + 3] != drawn[i + 3] || original[i + 3] != 0 && !original.AsSpan(i, 3).SequenceEqual(drawn.AsSpan(i, 3)))
        return null;

    return result;
  }

  private static string _TypeFor(RawImage image) {
    var pixels = image.ToRgba32();
    var colors = new HashSet<int>();
    var isOpaque = true;
    for (var i = 0; i < pixels.Length; i += 4) {
      isOpaque &= pixels[i + 3] == byte.MaxValue;
      if (pixels[i + 3] >= _OPAQUE && colors.Count <= _COLORS)
        colors.Add(pixels[i] << 16 | pixels[i + 1] << 8 | pixels[i + 2]);
    }

    return isOpaque && colors.Count > _COLORS ? "PICT" : "cicn";
  }

  private static string? _Text(RawImage image, string keyword) {
    foreach (var entry in image.Metadata?.TextEntries ?? [])
      if (entry.Keyword == keyword && entry.Text.Length > 0)
        return entry.Text;

    return null;
  }

  // ------------------------------------------------------------------------------------------
  // Single resources
  // ------------------------------------------------------------------------------------------

  internal static bool IsWritable(string type) => MacIconKind.All.ContainsKey(type) || type is "SICN" or "CURS" or "PAT " or "crsr" or "cicn" or "ppat" or "PICT";

  private static bool _FitsInto(RawImage image, string type) => (type, image.Width, image.Height) switch {
    ("SICN" or "CURS" or "crsr", var width, var height) => (width, height) == (MacResourceDecoder.SmallIconExtent, MacResourceDecoder.SmallIconExtent),
    ("PAT ", var width, var height) => (width, height) == (MacResourceDecoder.PatternSize, MacResourceDecoder.PatternSize),
    // QuickDraw repeats a pattern by masking coordinates.
    ("ppat", var width, var height) => width >= 8 && height >= 8 && BitOperations.IsPow2(width) && BitOperations.IsPow2(height) && Math.Max(width, height) <= 1 << 13,
    ("cicn" or "PICT", var width, var height) => width is > 0 and <= _LONGEST_ROW && height is > 0 and <= short.MaxValue,
    _ when MacIconKind.All.TryGetValue(type, out var kind) => (kind.Width, kind.Height) == (image.Width, image.Height),
    _ => false,
  };

  /// <summary>Makes a resource, followed by the one that has its mask where that is another.</summary>
  public static List<MacResource> Encode(RawImage image, string type, short id) {
    if (!IsWritable(type))
      throw new ArgumentException($"Pictures are not written as resources of type '{type}'.", nameof(type));
    if (!_FitsInto(image, type))
      throw new ArgumentException($"A resource of type '{type}' has no {image.Width}x{image.Height} pixels.", nameof(image));

    if (MacIconKind.All.TryGetValue(type, out var kind) && kind.MaskType is { } maskType && maskType != type) {
      var pixels = new _Pixels(image, true);
      return [
        new(type, id, pixels.Pack(kind.Colors, kind.Bits)),
        new(maskType, id, (byte[])[.. pixels.Pack(MacSystemPalette.One, 1), .. pixels.Mask]),
      ];
    }

    return [new(type, id, type switch {
      "PICT" => _Picture(image),
      "cicn" => _ColorIcon(new(image, true)),
      "crsr" => _ColorCursor(new(image, true), _HotSpot(image)),
      "ppat" => _ColorPattern(new(image, false)),
      "CURS" => _Cursor(new(image, true), _HotSpot(image)),
      MacIconKind.LargeMask or MacIconKind.SmallMask or MacIconKind.MiniMask => _WithMask(new(image, true)),
      "PAT " => _Pattern(new(image, false)),
      _ => new _Pixels(image, false).Pack(MacSystemPalette.One, 1),
    })];
  }

  private static byte[] _WithMask(_Pixels pixels) => [.. pixels.Pack(MacSystemPalette.One, 1), .. pixels.Mask];

  private static byte[] _Cursor(_Pixels pixels, byte[] hotSpot) => [.. _WithMask(pixels), .. hotSpot];

  /// <summary>The upper left corner in black and white, with rows of one byte.</summary>
  private static byte[] _Pattern(_Pixels pixels) {
    var plain = pixels.Pack(MacSystemPalette.One, 1);
    return [.. Enumerable.Range(0, MacResourceDecoder.PatternSize).Select(y => plain[y * _Pixels.Stride(pixels.Width, 1)])];
  }

  private static byte[] _HotSpot(RawImage image) {
    var (x, y) = (0, 0);
    if (_Text(image, MacResourceDecoder.HotSpotKey)?.Split(',') is [var across, var down]
        && short.TryParse(across, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var column)
        && short.TryParse(down, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var row))
      (x, y) = (column, row);

    return [(byte)(y >> 8), (byte)y, (byte)(x >> 8), (byte)x];
  }

  private static byte[] _Picture(RawImage image) {
    const int FILE_HEADER = 512;
    var pixels = new _Pixels(image, false);
    return PictWriter.ToBytes(PictFile.FromRawImage(new() { Width = image.Width, Height = image.Height, Format = PixelFormat.Rgb24, PixelData = pixels.Colors }))[FILE_HEADER..];
  }

  private static byte[] _ColorIcon(_Pixels pixels) {
    var (packed, table, bits) = pixels.PackWithTable();
    var plain = pixels.Pack(MacSystemPalette.One, 1);
    using var result = new MemoryStream();
    _WriteMap(result, pixels, bits, 0);
    foreach (var _ in new[] { "mask", "black and white" }) {
      _Write32(result, 0);
      _Write16(result, _Pixels.Stride(pixels.Width, 1));
      _WriteBounds(result, pixels);
    }

    _Write32(result, 0);
    result.Write(pixels.Mask);
    result.Write(plain);
    result.Write(table);
    result.Write(packed);
    return result.ToArray();
  }

  private static byte[] _ColorCursor(_Pixels pixels, byte[] hotSpot) {
    var (packed, table, bits) = pixels.PackWithTable();
    const int PIXELS = MacResourceDecoder.ColorCursorSize + MacResourceDecoder.PixMapSize;
    using var result = new MemoryStream();
    _Write16(result, 0x8001);
    _Write32(result, MacResourceDecoder.ColorCursorSize);
    _Write32(result, PIXELS);
    result.Write(new byte[4 + 2 + 4]);
    result.Write(_Cursor(pixels, hotSpot));
    result.Write(new byte[4 + 4]);
    _WriteMap(result, pixels, bits, PIXELS + packed.Length);
    result.Write(packed);
    result.Write(table);
    return result.ToArray();
  }

  private static byte[] _ColorPattern(_Pixels pixels) {
    var (packed, table, bits) = pixels.PackWithTable();
    const int PIXELS = MacResourceDecoder.ColorPatternSize + MacResourceDecoder.PixMapSize;
    using var result = new MemoryStream();
    _Write16(result, 1);
    _Write32(result, MacResourceDecoder.ColorPatternSize);
    _Write32(result, PIXELS);
    result.Write(new byte[4]);
    _Write16(result, 0xFFFF);
    result.Write(new byte[4]);

    result.Write(_Pattern(pixels));
    _WriteMap(result, pixels, bits, PIXELS + packed.Length);
    result.Write(packed);
    result.Write(table);
    return result.ToArray();
  }

  private static void _WriteMap(Stream stream, _Pixels pixels, int bits, int tableOffset) {
    _Write32(stream, 0);
    _Write16(stream, _Pixels.Stride(pixels.Width, bits) | 0x8000);
    _WriteBounds(stream, pixels);
    stream.Write(new byte[2 + 2 + 4]); // version, not packed, no packed size
    _Write32(stream, _SCREEN_RESOLUTION);
    _Write32(stream, _SCREEN_RESOLUTION);
    _Write16(stream, 0); // the pixels are numbers
    _Write16(stream, bits);
    _Write16(stream, 1);
    _Write16(stream, bits);
    _Write32(stream, 0);
    _Write32(stream, (uint)tableOffset);
    _Write32(stream, 0);
  }

  private static void _WriteBounds(Stream stream, _Pixels pixels) {
    _Write32(stream, 0);
    _Write16(stream, pixels.Height);
    _Write16(stream, pixels.Width);
  }

  private static void _Write16(Stream stream, int value) {
    stream.WriteByte((byte)(value >> 8));
    stream.WriteByte((byte)value);
  }

  private static void _Write32(Stream stream, uint value) {
    _Write16(stream, (int)(value >> 16));
    _Write16(stream, (int)(value & 0xFFFF));
  }

  /// <summary>The colours of a picture, and which of them can be seen.</summary>
  private sealed class _Pixels {
    private readonly bool[] _isVisible;

    public int Width { get; }
    public int Height { get; }

    /// <summary>A triplet for each pixel.</summary>
    public byte[] Colors { get; }

    /// <summary>The mask, with rows of whole words.</summary>
    public byte[] Mask { get; }

    /// <param name="image">The picture.</param>
    /// <param name="hasMask">Whether pixels can be left out; where not, the picture is laid on white.</param>
    public _Pixels(RawImage image, bool hasMask) {
      (this.Width, this.Height) = (image.Width, image.Height);
      var rgba = image.ToRgba32();
      var count = this.Width * this.Height;
      this.Colors = new byte[3 * count];
      this._isVisible = new bool[count];

      // A cursor inverts the screen where a pixel is black and masked. That is kept, but never made of what is
      // transparent in other pictures, which is black more often than not.
      var keepsHidden = _Text(image, MacResourceDecoder.TypeKey) != null;
      for (var i = 0; i < count; ++i) {
        var alpha = rgba[4 * i + 3];
        var color = this.Colors.AsSpan(3 * i, 3);
        this._isVisible[i] = !hasMask || alpha >= _OPAQUE;
        if (hasMask && (this._isVisible[i] || keepsHidden))
          rgba.AsSpan(4 * i, 3).CopyTo(color);
        else if (hasMask)
          color.Fill(byte.MaxValue);
        else
          for (var c = 0; c < 3; ++c)
            color[c] = (byte)((rgba[4 * i + c] * alpha + byte.MaxValue * (byte.MaxValue - alpha) + 127) / byte.MaxValue);
      }

      this.Mask = this._Pack(i => this._isVisible[i] ? 1 : 0, 1);
    }

    /// <summary>The bytes of a row, which are whole words.</summary>
    public static int Stride(int width, int bits) => (width * bits + 15) / 16 * 2;

    /// <summary>Packs the pixels as numbers of the closest colours of a palette.</summary>
    public byte[] Pack(byte[] palette, int bits) {
      var known = new Dictionary<int, int>();
      return this._Pack(i => {
        var color = this._Color(i);
        if (!known.TryGetValue(color, out var number))
          known[color] = number = _Closest(palette, color);

        return number;
      }, bits);
    }

    /// <summary>Packs the pixels as numbers of their own colours, with the table of these, in as few bits as they need.</summary>
    public (byte[] Pixels, byte[] Table, int Bits) PackWithTable() {
      var numbers = new Dictionary<int, int>();
      for (var i = 0; i < this._isVisible.Length && numbers.Count <= _COLORS; ++i)
        numbers.TryAdd(this._Color(i), numbers.Count);

      byte[] palette;
      Func<int, int> number;
      if (numbers.Count <= _COLORS) {
        palette = [.. numbers.Keys.SelectMany(static c => new[] { (byte)(c >> 16), (byte)(c >> 8), (byte)c })];
        number = i => numbers[this._Color(i)];
      } else {
        var indexed = new RawImage { Width = this.Width, Height = this.Height, Format = PixelFormat.Rgb24, PixelData = this.Colors }.EnsureIndexedAtMost(_COLORS);
        palette = indexed.Palette![..(3 * indexed.PaletteCount)];
        number = i => indexed.PixelData[i];
      }

      var count = palette.Length / 3;
      var bits = count switch { <= 2 => 1, <= 4 => 2, <= 16 => 4, _ => 8 };
      if (Stride(this.Width, bits) > _LONGEST_ROW)
        throw new ArgumentException($"A row of QuickDraw has up to {_LONGEST_ROW} bytes, so {this.Width} pixels of {bits} bits cannot be written.");

      using var table = new MemoryStream();
      _Write32(table, 0);
      _Write16(table, 0);
      _Write16(table, count - 1);
      for (var i = 0; i < count; ++i) {
        _Write16(table, i);
        for (var c = 0; c < 3; ++c)
          _Write16(table, palette[3 * i + c] * 0x101);
      }

      return (this._Pack(number, bits), table.ToArray(), bits);
    }

    private int _Color(int index) => this.Colors[3 * index] << 16 | this.Colors[3 * index + 1] << 8 | this.Colors[3 * index + 2];

    private byte[] _Pack(Func<int, int> number, int bits) {
      var stride = Stride(this.Width, bits);
      var result = new byte[stride * this.Height];
      for (int y = 0, i = 0; y < this.Height; ++y)
        for (var x = 0; x < this.Width; ++x, ++i)
          result[y * stride + x * bits / 8] |= (byte)(number(i) << (8 - bits - x * bits % 8));

      return result;
    }

    private static int _Closest(byte[] palette, int color) {
      var (result, least) = (0, int.MaxValue);
      for (var i = 0; i < palette.Length / 3 && least > 0; ++i) {
        var (red, green, blue) = (palette[3 * i] - (color >> 16), palette[3 * i + 1] - (color >> 8 & 0xFF), palette[3 * i + 2] - (color & 0xFF));
        var distance = red * red + green * green + blue * blue;
        if (distance < least)
          (result, least) = (i, distance);
      }

      return result;
    }
  }
}
