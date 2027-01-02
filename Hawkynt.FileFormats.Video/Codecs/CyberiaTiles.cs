using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace FileFormat.Codecs;

/// <summary>The 8x8 tile codings that the C93 films of Cyberia and the M95 films of Cyberia 2 share, for their encoders.</summary>
internal static class CyberiaTiles {

  public const int Width = 320;
  public const int Height = 192;

  public static bool Same(byte[] a, int at, byte[] b, int from, int size) {
    for (var row = 0; row < size; ++row)
      if (!a.AsSpan(at + row * Width, size).SequenceEqual(b.AsSpan(from + row * Width, size)))
        return false;
    return true;
  }

  public static List<byte> Colours(byte[] target, int x, int y, int size) {
    var colours = new List<byte>(8);
    for (var row = 0; row < size; ++row)
      for (var col = 0; col < size; ++col) {
        var value = target[(y + row) * Width + x + col];
        if (!colours.Contains(value)) {
          colours.Add(value);
          if (colours.Count > 8)
            return colours;
        }
      }
    return colours;
  }

  // A 4x4 copy from this picture is safe only from pixels both decoders have already written:
  // whole tile rows above, or tiles to the left in this tile row.
  public static bool Decoded(int source, int destination, int tileX, int tileY) {
    var sy = source / Width;
    var sx = source % Width;
    return sy + 4 <= tileY || (sy >= tileY && sy + 4 <= tileY + 8 && sx + 4 <= tileX);
  }

  public static byte[]? Quads(byte[] target, int x, int y, BlockIndex index, Func<int, int, bool> allowed) {
    var payload = new byte[8];
    for (var q = 0; q < 4; ++q) {
      var at = (y + (q >> 1) * 4) * Width + x + (q & 1) * 4;
      if (index.Find(target, at, allowed) is not { } source)
        return null;
      BinaryPrimitives.WriteUInt16LittleEndian(payload.AsSpan(q * 2), (ushort)source);
    }
    return payload;
  }

  public static byte[] TwoColour(byte[] target, int x, int y, List<byte> colours) {
    var payload = new byte[10];
    payload[0] = colours[0];
    payload[1] = colours.Count > 1 ? colours[1] : colours[0];
    for (var row = 0; row < 8; ++row) {
      var mask = 0;
      for (var col = 0; col < 8; ++col)
        if (target[(y + row) * Width + x + col] != payload[0])
          mask |= 1 << col;
      payload[2 + row] = (byte)mask;
    }
    return payload;
  }

  // Modes A and D: every 4x4 sub-block with at most two (one-bit mask) or four (two-bit) colours.
  public static byte[]? PerQuad(byte[] target, int x, int y, int colours) {
    var bits = colours == 2 ? 1 : 2;
    var size = colours + 2 * bits;
    var payload = new byte[4 * size];
    for (var q = 0; q < 4; ++q) {
      var qx = x + (q & 1) * 4;
      var qy = y + (q >> 1) * 4;
      var palette = Colours(target, qx, qy, 4);
      if (palette.Count > colours)
        return null;
      var block = payload.AsSpan(q * size, size);
      for (var i = 0; i < colours; ++i)
        block[i] = palette[Math.Min(i, palette.Count - 1)];
      var mask = 0u;
      for (var row = 0; row < 4; ++row)
        for (var col = 0; col < 4; ++col)
          mask |= (uint)palette.IndexOf(target[(qy + row) * Width + qx + col]) << ((row * 4 + col) * bits);
      if (bits == 1)
        BinaryPrimitives.WriteUInt16LittleEndian(block[colours..], (ushort)mask);
      else
        BinaryPrimitives.WriteUInt32LittleEndian(block[colours..], mask);
    }
    return payload;
  }

  // Mode B: per 4x4 sub-block, colours 0/3 for the upper/lower half where a mask bit is clear and
  // colours 1/2 for the left/right half where it is set.
  public static byte[]? Split(byte[] target, int x, int y) {
    var payload = new byte[24];
    Span<byte> pixels = stackalloc byte[16];
    for (var q = 0; q < 4; ++q) {
      var qx = x + (q & 1) * 4;
      var qy = y + (q >> 1) * 4;
      for (var row = 0; row < 4; ++row)
        target.AsSpan((qy + row) * Width + qx, 4).CopyTo(pixels[(row * 4)..]);
      if (!_SplitQuad(pixels, payload.AsSpan(q * 6, 6)))
        return null;
    }
    return payload;
  }

  private static bool _SplitQuad(ReadOnlySpan<byte> pixels, Span<byte> block) {
    // Each 2x2 quadrant draws from its row colour (0 above, 3 below) and its column colour
    // (1 left, 2 right). Try the quadrants' own colours for the four roles.
    Span<byte> candidates = stackalloc byte[16];
    var count = 0;
    foreach (var value in pixels)
      if (candidates[..count].IndexOf(value) < 0)
        candidates[count++] = value;
    if (count > 4)
      return false;
    for (var c0 = 0; c0 < count; ++c0)
      for (var c1 = 0; c1 < count; ++c1)
        for (var c2 = 0; c2 < count; ++c2)
          for (var c3 = 0; c3 < count; ++c3) {
            var mask = 0;
            var fits = true;
            for (var i = 0; i < 16 && fits; ++i) {
              var row = i >> 2;
              var col = i & 3;
              var clear = row < 2 ? candidates[c0] : candidates[c3];
              var set = col < 2 ? candidates[c1] : candidates[c2];
              if (pixels[i] == clear)
                continue;
              if (pixels[i] == set)
                mask |= 1 << i;
              else
                fits = false;
            }
            if (!fits)
              continue;
            (block[0], block[1], block[2], block[3]) = (candidates[c0], candidates[c1], candidates[c2], candidates[c3]);
            BinaryPrimitives.WriteUInt16LittleEndian(block[4..], (ushort)mask);
            return true;
          }
    return false;
  }

  /// <summary>Every in-bounds block position of a picture, found by content.</summary>
  /// <remarks>Only positions whose block does not wrap past the row end are indexed, which is where
  /// the decoders agree on what an absolute offset copies.</remarks>
  public sealed class BlockIndex {

    private const int _BUCKET_BITS = 16;
    private const int _MAX_CANDIDATES = 64;

    private readonly byte[] _picture;
    private readonly int _size;
    private readonly ulong[] _keys;
    private readonly int[] _next;
    private readonly int[] _first = new int[1 << _BUCKET_BITS];

    public BlockIndex(byte[] picture, int size) {
      this._picture = picture;
      this._size = size;
      this._keys = new ulong[picture.Length];
      this._next = new int[picture.Length];
      this._first.AsSpan().Fill(-1);

      // Backwards, so that every chain runs from the first position to the last.
      for (var y = Height - size; y >= 0; --y)
        for (var x = Width - size; x >= 0; --x) {
          var at = y * Width + x;
          var key = this._Key(picture, at);
          ref var first = ref this._first[_Bucket(key)];
          this._keys[at] = key;
          this._next[at] = first;
          first = at;
        }
    }

    public int? Find(byte[] target, int at, Func<int, int, bool> allowed) {
      var key = this._Key(target, at);
      var seen = 0;
      for (var candidate = this._first[_Bucket(key)]; candidate >= 0 && seen < _MAX_CANDIDATES; candidate = this._next[candidate]) {
        if (this._keys[candidate] != key)
          continue;
        ++seen;
        if (allowed(candidate, at) && Same(target, at, this._picture, candidate, this._size))
          return candidate;
      }
      return null;
    }

    private static int _Bucket(ulong key) => (int)(key >> (64 - _BUCKET_BITS));

    private ulong _Key(byte[] picture, int at) {
      var key = 0ul;
      for (var row = 0; row < this._size; ++row) {
        var pixels = picture.AsSpan(at + row * Width, this._size);
        var value = this._size == 8 ? MemoryMarshal.Read<ulong>(pixels) : MemoryMarshal.Read<uint>(pixels);
        key = (key ^ value) * 0x9E3779B97F4A7C15ul;
        key ^= key >> 29;
      }
      return key * 0x9E3779B97F4A7C15ul;
    }
  }
}
