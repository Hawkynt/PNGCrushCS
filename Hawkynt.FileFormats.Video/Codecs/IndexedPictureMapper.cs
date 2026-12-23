using System;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>
/// Turns the pictures handed to a palette-based game-movie encoder into exact index planes and a
/// 256-entry palette that the format can store, keeping index assignments stable between frames.
/// </summary>
/// <remarks>
/// The DOS-era formats this serves code palette indices, and their delta modes only pay off when the
/// same colour keeps the same index from one picture to the next. An indexed picture is taken as it
/// is; a colour picture is matched against the palette already in use, a new colour takes a free slot,
/// and — where the format can update its palette mid-stream — a slot no pixel of the current picture
/// uses is recycled. Nothing is quantised: more than 256 colours, or a colour the format's channel depth
/// cannot hold exactly (six-bit VGA DAC components), is refused by name. An alpha channel is dropped,
/// since none of these formats has a place for one.
/// </remarks>
internal sealed class IndexedPictureMapper {

  internal const int PALETTE_BYTES = 256 * 3;

  private readonly int _width;
  private readonly int _height;
  private readonly string _codecName;
  private readonly bool _sixBit;
  private readonly bool _recycle;
  private readonly Dictionary<int, byte> _slots = [];
  private readonly byte[] _palette = new byte[PALETTE_BYTES];
  private readonly bool[] _occupied = new bool[256];

  // Recycling a slot no pixel of the current picture uses is only correct for formats that can
  // update the palette between pictures.
  internal IndexedPictureMapper(int width, int height, string codecName, bool sixBit, bool recycle) {
    this._width = width;
    this._height = height;
    this._codecName = codecName;
    this._sixBit = sixBit;
    this._recycle = recycle;
  }

  /// <summary>The current palette as eight-bit RGB triplets, 256 entries.</summary>
  internal ReadOnlySpan<byte> Palette => this._palette;

  /// <summary>The palette with every component reduced to the six bits a VGA DAC stores.</summary>
  internal byte[] SixBitPalette() {
    var result = new byte[PALETTE_BYTES];
    for (var i = 0; i < result.Length; ++i)
      result[i] = (byte)(this._palette[i] >> 2);
    return result;
  }

  /// <summary>Maps a picture to indices into <see cref="Palette"/>, updating the palette where needed.</summary>
  internal byte[] Map(RawImage frame) {
    ArgumentNullException.ThrowIfNull(frame);
    if (frame.Width != this._width || frame.Height != this._height)
      throw new InvalidDataException(
        $"{this._codecName} geometry is fixed at {this._width}x{this._height}; received {frame.Width}x{frame.Height}.");

    if (frame.Format != PixelFormat.Indexed8)
      return this._MapColours(frame);
    if (this._recycle)
      return this._AdoptIndexed(frame);
    return this._KeepCompatibleIndices(frame) ?? this._MapColours(frame);
  }

  // With one palette for the whole stream, an indexed picture keeps its indices where every entry
  // it uses is still free or already holds the same colour; the palette then matches the source's.
  // Two entries may hold one colour, as in many game palettes; the indices stay as they are.
  private byte[]? _KeepCompatibleIndices(RawImage frame) {
    var count = frame.PaletteCount;
    var length = this._width * this._height;
    if (count is < 1 or > 256 || frame.Palette is not { } palette || palette.Length < count * 3 || frame.PixelData.Length < length)
      return null;

    Span<bool> used = stackalloc bool[256];
    var indices = frame.PixelData.AsSpan(0, length);
    foreach (var index in indices) {
      if (index >= count)
        return null;
      used[index] = true;
    }

    for (var i = 0; i < 256; ++i) {
      if (!used[i])
        continue;
      var colour = _Key(palette, i);
      if (this._occupied[i] && _Key(this._palette, i) != colour)
        return null;
      this._RequireRepresentable(palette[i * 3], palette[i * 3 + 1], palette[i * 3 + 2]);
    }

    // Entries nobody uses yet take the source's values too, so a re-encoded movie keeps its palette.
    for (var i = 0; i < count; ++i)
      if (!this._occupied[i]) {
        var colour = _Key(palette, i);
        for (var c = 0; c < 3; ++c)
          this._palette[i * 3 + c] = this._sixBit ? ChannelScaling.Expand6(palette[i * 3 + c] >> 2) : palette[i * 3 + c];
        if (used[i]) {
          this._occupied[i] = true;
          this._slots.TryAdd(colour, (byte)i);
        }
      }
    return indices.ToArray();
  }

  private byte[] _AdoptIndexed(RawImage frame) {
    var count = frame.PaletteCount;
    var length = this._width * this._height;
    if (count is < 1 or > 256 || frame.Palette is not { } palette || palette.Length < count * 3)
      throw new InvalidDataException($"{this._codecName} picture has an invalid palette.");
    if (frame.PixelData.Length < length)
      throw new InvalidDataException($"{this._codecName} picture has an incomplete index plane.");

    Span<bool> used = stackalloc bool[256];
    var indices = frame.PixelData.AsSpan(0, length);
    foreach (var index in indices) {
      if (index >= count)
        throw new InvalidDataException($"{this._codecName} pixel references a missing palette entry.");
      used[index] = true;
    }

    for (var i = 0; i < count; ++i)
      if (used[i])
        this._RequireRepresentable(palette[i * 3], palette[i * 3 + 1], palette[i * 3 + 2]);

    // Unused entries are carried as well, reduced where the format is coarser: no pixel shows them.
    this._palette.AsSpan().Clear();
    palette.AsSpan(0, count * 3).CopyTo(this._palette);
    if (this._sixBit)
      for (var i = 0; i < count * 3; ++i)
        this._palette[i] = ChannelScaling.Expand6(this._palette[i] >> 2);

    this._slots.Clear();
    Array.Clear(this._occupied);
    for (var i = 0; i < count; ++i)
      if (used[i]) {
        this._slots.TryAdd(_Key(this._palette, i), (byte)i);
        this._occupied[i] = true;
      }

    return indices.ToArray();
  }

  private byte[] _MapColours(RawImage frame) {
    var picture = LosslessEncoderInput.Prepare(frame, PixelFormat.Bgra32, this._width, this._height, this._codecName);
    var pixels = picture.PixelData;
    var length = this._width * this._height;
    var colours = new int[length];
    var present = new HashSet<int>();
    for (var i = 0; i < length; ++i) {
      var at = i * 4;
      var colour = (pixels[at + 2] << 16) | (pixels[at + 1] << 8) | pixels[at];
      colours[i] = colour;
      present.Add(colour);
    }

    if (present.Count > 256)
      throw new NotSupportedException(
        $"{this._codecName} holds at most 256 distinct colours in a picture; quantise the picture explicitly.");

    foreach (var colour in present)
      this._RequireRepresentable((byte)(colour >> 16), (byte)(colour >> 8), (byte)colour);

    // Slots still showing a colour of this picture are kept; with recycling, every other slot is free.
    if (this._recycle)
      for (var slot = 0; slot < 256; ++slot)
        if (this._occupied[slot] && !present.Contains(_Key(this._palette, slot))) {
          this._slots.Remove(_Key(this._palette, slot));
          this._occupied[slot] = false;
        }

    var free = 0;
    foreach (var colour in present) {
      if (this._slots.ContainsKey(colour))
        continue;
      while (free < 256 && this._occupied[free])
        ++free;
      if (free == 256)
        throw new NotSupportedException(
          $"{this._codecName} stores one palette of 256 colours for the whole stream; the pictures use more.");
      this._occupied[free] = true;
      this._palette[free * 3] = (byte)(colour >> 16);
      this._palette[free * 3 + 1] = (byte)(colour >> 8);
      this._palette[free * 3 + 2] = (byte)colour;
      this._slots.Add(colour, (byte)free);
    }

    var indices = new byte[length];
    for (var i = 0; i < length; ++i)
      indices[i] = this._slots[colours[i]];
    return indices;
  }

  private void _RequireRepresentable(byte red, byte green, byte blue) {
    if (this._sixBit && (ChannelScaling.Expand6(red >> 2) != red || ChannelScaling.Expand6(green >> 2) != green
                         || ChannelScaling.Expand6(blue >> 2) != blue))
      throw new NotSupportedException(
        $"{this._codecName} stores six-bit VGA palette components; colour #{red:X2}{green:X2}{blue:X2} is not exactly representable.");
  }

  private static int _Key(ReadOnlySpan<byte> palette, int slot)
    => (palette[slot * 3] << 16) | (palette[slot * 3 + 1] << 8) | palette[slot * 3 + 2];
}
