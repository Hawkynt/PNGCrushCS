using System;
using System.Buffers.Binary;
using System.IO;

namespace FileFormat.Interspective;

/// <summary>The documented index and palette coding, independent of block framing.</summary>
internal static class InterspectivePicture {
  internal const int Width = 320;
  internal const int Height = 200;
  internal const int PixelCount = Width * Height;
  internal const int PaletteSize = 768;
  internal const int MinimumIntraSize = 4 + 1 + PaletteSize;

  internal static bool HasDimensions(ReadOnlySpan<byte> payload)
    => payload.Length >= 4
       && BinaryPrimitives.ReadUInt16LittleEndian(payload) == Width
       && BinaryPrimitives.ReadUInt16LittleEndian(payload[2..]) == Height;

  // An empty destination validates the coding without allocating an image.
  internal static ReadOnlySpan<byte> ReadIntra(ReadOnlySpan<byte> payload, Span<byte> pixels) {
    if (payload.Length < MinimumIntraSize || !HasDimensions(payload))
      throw new InvalidDataException("Interspective intra picture must declare 320x200 and contain a palette.");

    var markerAt = payload.Length - PaletteSize - 1;
    if (payload[markerAt] != 0xc0)
      throw new InvalidDataException("Interspective intra picture has no palette terminator.");

    var at = 4;
    var pixel = 0;
    while (at < markerAt) {
      var value = payload[at++];
      var count = 1;
      if (value >= 0xc0) {
        count = value & 0x3f;
        if (count == 0 || at == markerAt)
          throw new InvalidDataException("Interspective intra picture has an invalid PCX run.");
        value = payload[at++];
      }
      if (count > PixelCount - pixel)
        throw new InvalidDataException("Interspective intra run extends beyond the picture.");
      if (!pixels.IsEmpty)
        pixels.Slice(pixel, count).Fill(value);
      pixel += count;
    }

    if (pixel != PixelCount)
      throw new InvalidDataException("Interspective intra picture does not fill the canvas.");
    return payload[(markerAt + 1)..];
  }

  internal static void ReadDelta(ReadOnlySpan<byte> payload, Span<byte> pixels) {
    if (payload.Length < 2 || payload[0] == payload[1])
      throw new InvalidDataException("Interspective predicted picture needs two distinct skip markers.");

    var at = 2;
    var pixel = 0;
    while (at < payload.Length) {
      var value = payload[at++];
      var skip = 0;
      if (value == payload[0]) {
        if (at == payload.Length)
          throw new InvalidDataException("Truncated Interspective short skip.");
        skip = payload[at++];
      } else if (value == payload[1]) {
        if (payload.Length - at < 2)
          throw new InvalidDataException("Truncated Interspective long skip.");
        skip = BinaryPrimitives.ReadUInt16LittleEndian(payload[at..]);
        at += 2;
      }

      if (skip > 0) {
        if (skip > PixelCount - pixel)
          throw new InvalidDataException("Interspective skip extends beyond the canvas.");
        pixel += skip;
        continue;
      }

      if (pixel == PixelCount)
        throw new InvalidDataException("Interspective literal extends beyond the canvas.");
      if (!pixels.IsEmpty)
        pixels[pixel] = value;
      ++pixel;
    }
  }
}
