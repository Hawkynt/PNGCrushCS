using System;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>
/// Turns the pictures of one stream into 256-entry palette indices whose slots stay put from one
/// picture to the next, for the inter-coded 8-bit game codecs whose prediction copies indices.
/// </summary>
/// <remarks>
/// A codec that copies indices from the previous picture only gains from it when an unchanged
/// colour keeps its index. A quantizer run per picture numbers its colours afresh, so this places
/// every colour the previous palette already holds back into its old slot and gives new colours
/// the slots no colour of the current picture uses. Indexed input keeps its own indices and palette
/// exactly; any other input goes through <see cref="ColorQuantizer"/>, which is exact when a
/// picture has at most 256 colours and a median cut beyond that. Alpha is not colour and is
/// dropped, since none of these codecs has a place for it.
/// </remarks>
internal sealed class StablePaletteIndexer(int width, int height, string codecName) {

  /// <summary>Bytes in a complete RGB palette.</summary>
  public const int PaletteBytes = 768;

  private byte[]? _palette;

  /// <summary>The palette of the previous picture as RGB triplets, or null before the first.</summary>
  public byte[]? Palette => this._palette;

  /// <summary>Indexes one picture; <c>Changed</c> says whether its palette differs from the previous one.</summary>
  public (byte[] Indices, byte[] Palette, bool Changed) Index(RawImage frame) {
    ArgumentNullException.ThrowIfNull(frame);
    if (frame.Width != width || frame.Height != height)
      throw new InvalidDataException(
        $"{codecName} geometry is fixed at {width}x{height} for the life of the stream; received {frame.Width}x{frame.Height}.");
    if (!frame.HasEnoughPixelData)
      throw new InvalidDataException("The source RawImage does not contain enough pixel data for its declared format and dimensions.");

    var pixels = width * height;
    var (indices, palette) = frame.Format == PixelFormat.Indexed8 ? _Indexed(frame, pixels) : this._Quantized(frame, pixels);
    var changed = this._palette == null || !palette.AsSpan().SequenceEqual(this._palette);
    this._palette = palette;
    return (indices, palette, changed);
  }

  private (byte[] Indices, byte[] Palette) _Indexed(RawImage frame, int pixels) {
    if (frame.PaletteCount is < 1 or > 256 || frame.Palette is null || frame.Palette.Length < frame.PaletteCount * 3)
      throw new InvalidDataException($"{codecName} indexed input requires a complete palette of 1-256 entries.");
    var indices = frame.PixelData.AsSpan(0, pixels).ToArray();
    foreach (var index in indices)
      if (index >= frame.PaletteCount)
        throw new InvalidDataException($"{codecName} input contains an index outside its palette.");
    var palette = new byte[PaletteBytes];
    frame.Palette.AsSpan(0, frame.PaletteCount * 3).CopyTo(palette);
    return (indices, palette);
  }

  private (byte[] Indices, byte[] Palette) _Quantized(RawImage frame, int pixels) {
    var bgra = frame.ToBgra32();
    var opaque = bgra.Length == pixels * 4 ? (byte[])bgra.Clone() : bgra.AsSpan(0, pixels * 4).ToArray();
    for (var i = 3; i < opaque.Length; i += 4)
      opaque[i] = 255;
    var quantized = ColorQuantizer.Quantize(opaque, pixels, 256);
    var count = quantized.Count;

    // Where each quantized colour goes: its old slot if the previous palette has it, else a slot
    // that no colour of this picture claims.
    var slots = new int[count];
    var palette = this._palette == null ? new byte[PaletteBytes] : (byte[])this._palette.Clone();
    if (this._palette == null) {
      for (var k = 0; k < count; ++k)
        slots[k] = k;
      quantized.Palette.AsSpan(0, count * 3).CopyTo(palette);
    } else {
      var previous = new Dictionary<int, Queue<int>>();
      for (var s = 0; s < 256; ++s) {
        var key = _Key(this._palette, s);
        if (!previous.TryGetValue(key, out var queue))
          previous.Add(key, queue = new());
        queue.Enqueue(s);
      }

      var taken = new bool[256];
      var pending = new List<int>();
      for (var k = 0; k < count; ++k)
        if (previous.TryGetValue(_Key(quantized.Palette, k), out var queue) && queue.Count > 0) {
          slots[k] = queue.Dequeue();
          taken[slots[k]] = true;
        } else
          pending.Add(k);

      var free = 0;
      foreach (var k in pending) {
        while (taken[free])
          ++free;
        slots[k] = free;
        taken[free] = true;
        quantized.Palette.AsSpan(k * 3, 3).CopyTo(palette.AsSpan(free * 3, 3));
      }
    }

    var indices = new byte[pixels];
    for (var i = 0; i < pixels; ++i)
      indices[i] = (byte)slots[quantized.Indices[i]];
    return (indices, palette);
  }

  private static int _Key(byte[] palette, int slot) => palette[slot * 3] << 16 | palette[slot * 3 + 1] << 8 | palette[slot * 3 + 2];
}
