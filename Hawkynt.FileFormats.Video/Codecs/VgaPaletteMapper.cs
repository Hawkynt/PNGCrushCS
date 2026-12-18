using System;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>Turns source pictures into palette indices plus a six-bit VGA palette for 8-bit game codecs.</summary>
/// <remarks>
/// Indexed input keeps its indices exactly; its colours are rounded to the nearest six-bit value, which
/// is lossless for palettes that came from a VGA file. Other input first tries the palette of the
/// previous picture (so a static palette is not resent), and otherwise goes through the shared
/// quantizer, which is exact while a picture holds no more colours than the codec may address.
/// </remarks>
internal sealed class VgaPaletteMapper {

  private readonly int _maxColours;
  private readonly bool _replicate;
  private byte[]? _palette;
  private Dictionary<int, byte>? _lookup;

  /// <param name="maxColours">How many leading palette entries the codec may address (1-256).</param>
  /// <param name="replicate">Whether the codec widens six-bit components by bit replication
  /// (<c>v &lt;&lt; 2 | v &gt;&gt; 4</c>) rather than by a plain shift (<c>v &lt;&lt; 2</c>).</param>
  internal VgaPaletteMapper(int maxColours, bool replicate) {
    ArgumentOutOfRangeException.ThrowIfLessThan(maxColours, 1);
    ArgumentOutOfRangeException.ThrowIfGreaterThan(maxColours, 256);
    this._maxColours = maxColours;
    this._replicate = replicate;
  }

  /// <summary>The six-bit palette of the last mapped picture, or <c>null</c> before the first.</summary>
  internal byte[]? Palette => this._palette;

  /// <summary>Widens a six-bit component the way the codec does.</summary>
  internal byte Expand(int value) => this._replicate ? ChannelScaling.Expand6(value) : (byte)(value << 2);

  /// <summary>Maps one picture of <paramref name="width"/> by <paramref name="height"/> pixels.</summary>
  /// <returns>Row-major indices below the codec's limit and a 768-byte six-bit palette.</returns>
  internal (byte[] Indices, byte[] Palette) Map(RawImage frame, int width, int height) {
    ArgumentNullException.ThrowIfNull(frame);
    if (frame.Width != width || frame.Height != height)
      throw new InvalidDataException($"Picture is {frame.Width}x{frame.Height}, the stream is {width}x{height}.");
    if (!frame.HasEnoughPixelData)
      throw new InvalidDataException("Source picture pixel data is truncated.");

    var count = checked(width * height);
    if (frame.Format == PixelFormat.Indexed8 && this._TryIndexed(frame, count, out var indexed))
      return indexed;

    var bgra = frame.ToBgra32();
    for (var i = 3; i < count * 4; i += 4)
      if (bgra[i] != 255)
        throw new NotSupportedException("VGA palette video has no transparency; the picture holds non-opaque pixels.");

    if (this._lookup is { } lookup) {
      var indices = new byte[count];
      var exact = true;
      for (var i = 0; i < count && exact; ++i)
        exact = lookup.TryGetValue(_Key(bgra[i * 4 + 2], bgra[i * 4 + 1], bgra[i * 4]), out indices[i]);
      if (exact)
        return (indices, this._palette!);
    }

    var quantized = ColorQuantizer.Quantize(bgra, count, this._maxColours);
    var palette = this._palette is { } previous ? (byte[])previous.Clone() : new byte[768];
    for (var i = 0; i < quantized.Count * 3; ++i)
      palette[i] = this._Reduce(quantized.Palette[i]);
    var packed = new byte[count];
    for (var i = 0; i < count; ++i)
      packed[i] = (byte)quantized.Indices[i];
    this._Remember(palette);
    return (packed, palette);
  }

  private bool _TryIndexed(RawImage frame, int count, out (byte[] Indices, byte[] Palette) result) {
    result = default;
    if (frame.Palette is not { } source || frame.PaletteCount is < 1 or > 256 || source.Length < frame.PaletteCount * 3)
      throw new InvalidDataException("Indexed source picture needs a palette of 1-256 entries.");

    var indices = frame.PixelData.AsSpan(0, count);
    foreach (var index in indices) {
      if (index >= frame.PaletteCount)
        throw new InvalidDataException("Indexed source picture holds an index outside its palette.");
      if (index >= this._maxColours)
        return false;
    }

    var palette = this._palette is { } previous ? (byte[])previous.Clone() : new byte[768];
    var entries = Math.Min(frame.PaletteCount, this._maxColours);
    for (var i = 0; i < entries * 3; ++i)
      palette[i] = this._Reduce(source[i]);
    this._Remember(palette);
    result = (indices.ToArray(), palette);
    return true;
  }

  private void _Remember(byte[] palette) {
    if (this._palette != null && palette.AsSpan().SequenceEqual(this._palette))
      return;

    this._palette = palette;
    var lookup = new Dictionary<int, byte>(this._maxColours);
    for (var i = 0; i < this._maxColours; ++i)
      lookup.TryAdd(_Key(this.Expand(palette[i * 3]), this.Expand(palette[i * 3 + 1]), this.Expand(palette[i * 3 + 2])), (byte)i);
    this._lookup = lookup;
  }

  // The six-bit value whose widened form is nearest to the eight-bit component.
  private byte _Reduce(byte value) {
    var low = value >> 2;
    if (low == 63)
      return 63;
    return Math.Abs(this.Expand(low + 1) - value) < Math.Abs(this.Expand(low) - value) ? (byte)(low + 1) : (byte)low;
  }

  private static int _Key(int r, int g, int b) => (r << 16) | (g << 8) | b;
}
