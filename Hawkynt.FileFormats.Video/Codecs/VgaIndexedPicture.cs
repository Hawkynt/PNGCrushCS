using System;
using System.Collections.Generic;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>
/// Turns a picture into eight-bit indices over a 256-entry six-bit VGA DAC palette without loss, or
/// refuses it by name.
/// </summary>
/// <remarks>
/// Shared by the DOS-era palettised encoders whose palette is a VGA DAC state (Cryo HNM0/HNM1, HNM4,
/// HNM5 and Eidos Escape 122). Those formats store six-bit components; their readers widen them
/// either by shifting left two (<see cref="VgaExpansion.Shift"/>) or by bit replication
/// (<see cref="VgaExpansion.Replicate"/>). A component is accepted only when it is exactly what the
/// reader will hand back, so a picture that survives this mapping comes back from the decoder
/// unchanged. True-colour pictures are accepted when every pixel lies on that grid and the picture
/// holds at most 256 colours; anything that would have to be quantised is refused, because a
/// palettised format with a lossless form must not reduce silently.
/// <para/>
/// Palette slots are reused across pictures: colours already present in the running palette keep
/// their index, and new colours take slots the current picture does not use. That keeps palette
/// updates small and indices stable, which is what the inter-picture coders of these formats need.
/// </remarks>
internal static class VgaIndexedPicture {

  internal const int Entries = 256;
  internal const int PaletteBytes = Entries * 3;

  /// <summary>The eight-bit level a reader produces from a six-bit component.</summary>
  internal static byte Expand(int component, VgaExpansion expansion)
    => expansion == VgaExpansion.Shift ? (byte)(component << 2) : ChannelScaling.Expand6(component);

  /// <summary>Expands a six-bit palette to the eight-bit RGB triplets the reader hands out.</summary>
  internal static byte[] ExpandPalette(ReadOnlySpan<byte> vga, VgaExpansion expansion) {
    var result = new byte[vga.Length];
    for (var i = 0; i < vga.Length; ++i)
      result[i] = Expand(vga[i], expansion);
    return result;
  }

  /// <summary>
  /// Maps <paramref name="frame"/> to indices and the six-bit palette they address.
  /// </summary>
  /// <param name="frame">The picture.</param>
  /// <param name="width">The coded width the picture must have.</param>
  /// <param name="height">The coded height the picture must have.</param>
  /// <param name="current">The running six-bit palette (768 bytes) before this picture.</param>
  /// <param name="expansion">How the format's reader widens a component.</param>
  /// <param name="fixedPalette">True when the format cannot change its palette: every colour must
  /// already be in <paramref name="current"/>.</param>
  /// <param name="codec">The codec name for refusal messages.</param>
  internal static (byte[] Indices, byte[] Palette) Index(
    RawImage frame, int width, int height, ReadOnlySpan<byte> current, VgaExpansion expansion, bool fixedPalette, string codec) {
    ArgumentNullException.ThrowIfNull(frame);
    if (frame.Width != width || frame.Height != height)
      throw new NotSupportedException($"{codec} codes {width}x{height} pictures; {frame.Width}x{frame.Height} was supplied.");
    if (!frame.HasEnoughPixelData)
      throw new ArgumentException("The picture does not carry all of its pixels.", nameof(frame));
    if (current.Length != PaletteBytes)
      throw new ArgumentException("The running VGA palette must have 768 entries.", nameof(current));

    var pixels = checked(width * height);
    return frame.Format == PixelFormat.Indexed8 && !fixedPalette
      ? _FromIndexed(frame, pixels, current, expansion, codec)
      : _FromColours(frame, pixels, current, expansion, fixedPalette, codec);
  }

  private static (byte[] Indices, byte[] Palette) _FromIndexed(
    RawImage frame, int pixels, ReadOnlySpan<byte> current, VgaExpansion expansion, string codec) {
    var count = frame.PaletteCount;
    if (frame.Palette is null || count is < 1 or > Entries || frame.Palette.Length < count * 3)
      throw new NotSupportedException($"{codec} needs an indexed picture with a complete palette of 1 to 256 entries.");
    if (frame.HasAlpha)
      throw new NotSupportedException($"{codec} has no transparency; the picture's palette carries alpha.");

    var palette = current.ToArray();
    for (var i = 0; i < count * 3; ++i)
      palette[i] = _Component(frame.Palette[i], expansion, codec, i / 3);

    var indices = frame.PixelData.AsSpan(0, pixels).ToArray();
    foreach (var index in indices)
      if (index >= count)
        throw new NotSupportedException($"The picture uses index {index}, outside its {count}-entry palette.");
    return (indices, palette);
  }

  private static (byte[] Indices, byte[] Palette) _FromColours(
    RawImage frame, int pixels, ReadOnlySpan<byte> current, VgaExpansion expansion, bool fixedPalette, string codec) {
    var bgra = frame.ToBgra32();
    var known = new Dictionary<int, int>(Entries);
    for (var i = Entries - 1; i >= 0; --i)
      known[_Key(current[i * 3], current[i * 3 + 1], current[i * 3 + 2])] = i;

    var colours = new int[pixels];
    var used = new bool[Entries];
    var fresh = new List<int>();
    var freshSeen = new HashSet<int>();
    for (var p = 0; p < pixels; ++p) {
      var at = p * 4;
      if (bgra[at + 3] != 255)
        throw new NotSupportedException($"{codec} has no transparency; pixel {p % frame.Width},{p / frame.Width} is not opaque.");
      var key = _Key(
        _Component(bgra[at + 2], expansion, codec, -1),
        _Component(bgra[at + 1], expansion, codec, -1),
        _Component(bgra[at], expansion, codec, -1));
      colours[p] = key;
      if (known.TryGetValue(key, out var slot))
        used[slot] = true;
      else if (freshSeen.Add(key))
        fresh.Add(key);
    }

    if (fixedPalette && fresh.Count != 0)
      throw new NotSupportedException(
        $"{codec} cannot change its palette after the first picture, and this picture uses {fresh.Count} colour(s) the palette does not hold.");

    var palette = current.ToArray();
    var next = 0;
    foreach (var key in fresh) {
      while (next < Entries && used[next])
        ++next;
      if (next == Entries)
        throw new NotSupportedException($"{codec} holds 256 colours; the picture needs more and would have to be quantised.");
      used[next] = true;
      palette[next * 3] = (byte)(key >> 12);
      palette[next * 3 + 1] = (byte)((key >> 6) & 63);
      palette[next * 3 + 2] = (byte)(key & 63);
      known[key] = next;
    }

    var indices = new byte[pixels];
    for (var p = 0; p < pixels; ++p)
      indices[p] = (byte)known[colours[p]];
    return (indices, palette);
  }

  private static int _Key(int r, int g, int b) => (r << 12) | (g << 6) | b;

  private static byte _Component(byte level, VgaExpansion expansion, string codec, int entry) {
    var component = level >> 2;
    if (Expand(component, expansion) == level)
      return (byte)component;
    throw new NotSupportedException(entry >= 0
      ? $"Palette entry {entry} has the level {level}, which is not a six-bit VGA DAC level {codec} can store exactly."
      : $"The picture holds the level {level}, which is not a six-bit VGA DAC level {codec} can store exactly; quantise it first.");
  }

  /// <summary>Runs of palette entries that differ between two six-bit palettes, each at most <paramref name="longest"/> long.</summary>
  internal static List<(int Start, int Count)> ChangedRuns(ReadOnlySpan<byte> before, ReadOnlySpan<byte> after, int longest) {
    var result = new List<(int Start, int Count)>();
    for (var i = 0; i < Entries;) {
      if (before.Slice(i * 3, 3).SequenceEqual(after.Slice(i * 3, 3))) {
        ++i;
        continue;
      }
      var start = i;
      while (i < Entries && i - start < longest && !before.Slice(i * 3, 3).SequenceEqual(after.Slice(i * 3, 3)))
        ++i;
      result.Add((start, i - start));
    }
    return result;
  }
}

/// <summary>How a format's reader widens a six-bit VGA DAC component to eight bits.</summary>
internal enum VgaExpansion {

  /// <summary>Shifted left two bits; 63 becomes 252.</summary>
  Shift,

  /// <summary>Bit replication; 63 becomes 255.</summary>
  Replicate,
}
