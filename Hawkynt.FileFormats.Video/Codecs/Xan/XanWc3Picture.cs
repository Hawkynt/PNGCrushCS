using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Codecs.Xan;

/// <summary>The pictures of Wing Commander III: runs that are new, unchanged, or moved from the picture before.</summary>
/// <remarks>Decoding is converted from FFmpeg's <c>libavcodec/xan.c</c> (LGPL-2.1-or-later); encoding is new. See <c>SPEC.md</c>.</remarks>
internal static class XanWc3Picture {

  private const int _HEADER = 8;
  private const byte _PACKED = 2;

  /// <summary>The longest run a code can name, and so the largest picture that is certain to be codable.</summary>
  private const int _LONGEST_RUN = 0xFFFFFF;

  /// <summary>What a run is; the codes of moved ones are counted from <see cref="_MOVED"/> on.</summary>
  private enum Run : byte { New, Unchanged, Moved }

  private const int _BYTE_SIZE = 9, _WORD_SIZE = 10, _LONG_SIZE = 11, _MOVED = 10;

  // What the parts of a run take in bits, as far as it can be told before the codes are counted.
  private const int _CODE_BITS = 4, _VECTOR_BITS = 8, _PIXEL_BITS = 7;

  /// <summary>The size of the stream's pictures.</summary>
  public static (int Width, int Height) SizeOf(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    return stream is { Width: > 0, Height: > 0 } && (long)stream.Width * stream.Height is > 1 and <= _LONGEST_RUN
      ? (stream.Width, stream.Height)
      : throw new NotSupportedException($"Pictures of Wing Commander III have 2 to {_LONGEST_RUN} pixels, not {stream.Width}x{stream.Height}.");
  }

  /// <summary>Decodes one picture over the one before, where there is one.</summary>
  public static byte[] Decode(ReadOnlySpan<byte> data, byte[]? previous, int width, int height) {
    if (data.Length <= _HEADER)
      throw new InvalidDataException("A Xan picture ends within its header.");

    var codes = new XanCodes(_Segment(data, 0));
    var sizes = _Segment(data, 2);
    var vectors = _Segment(data, 4);
    var total = width * height;
    var colors = _Segment(data, 6);
    colors = colors[0] == _PACKED ? XanPacking.Unpack(colors[1..], total) : colors[1..];

    var pixels = new byte[total];
    var isUnchanged = false;
    for (var at = 0; at < total;) {
      var code = codes.Next();
      if (code == XanCodes.End)
        throw new InvalidDataException($"A Xan picture ends after {at} of {total} pixels.");

      var isMoved = code > _LONG_SIZE;
      var length = (isMoved ? code - _MOVED : code) switch {
        _BYTE_SIZE => _Take(ref sizes, 1),
        _WORD_SIZE => _Take(ref sizes, 2),
        _LONG_SIZE => _Take(ref sizes, 3),
        var direct => direct,
      };
      isUnchanged = !isMoved && !isUnchanged;
      if (code == 0)
        continue;
      if (length > total - at)
        throw new InvalidDataException("A run of a Xan picture goes past its end.");

      if (isMoved || isUnchanged) {
        if (previous is null)
          throw new InvalidDataException("A Xan picture repeats the one before, and there is none.");

        var from = at;
        if (isMoved) {
          var vector = _Take(ref vectors, 1);
          var (x, y) = (at % width + ((sbyte)vector >> 4), at / width + ((sbyte)(vector << 4) >> 4));
          from = x >= 0 && x < width && y >= 0 && y * width + x <= total - length
            ? y * width + x
            : throw new InvalidDataException("A Xan picture moves pixels in from outside.");
        }

        previous.AsSpan(from, length).CopyTo(pixels.AsSpan(at));
      } else {
        if (colors.Length < length)
          throw new InvalidDataException("A Xan picture has fewer colors than new pixels.");
        colors[..length].CopyTo(pixels.AsSpan(at));
        colors = colors[length..];
      }

      at += length;
    }

    return pixels;
  }

  /// <summary>Encodes one picture, without reference to another one where <paramref name="previous"/> is missing.</summary>
  public static byte[] Encode(ReadOnlySpan<byte> pixels, byte[]? previous, int width) {
    if (previous != null && new Plan(pixels, previous, width).Write() is { } related)
      return related;

    var sheet = new Sheet();
    sheet.Add(Run.New, pixels.Length, 0, pixels);
    return sheet.Write()!;
  }

  private static ReadOnlySpan<byte> _Segment(ReadOnlySpan<byte> data, int field) {
    var offset = BinaryPrimitives.ReadUInt16LittleEndian(data[field..]);
    return offset < data.Length ? data[offset..] : throw new InvalidDataException("A part of a Xan picture begins behind its end.");
  }

  private static int _Take(ref ReadOnlySpan<byte> source, int bytes) {
    if (source.Length < bytes)
      throw new InvalidDataException("A Xan picture ends within its run lengths or vectors.");

    var value = 0;
    foreach (var part in source[..bytes])
      value = value << 8 | part;

    source = source[bytes..];
    return value;
  }

  /// <summary>The four parts of a picture while it is put together.</summary>
  private sealed class Sheet {

    private readonly List<byte> _codes = [], _sizes = [], _vectors = [];
    private readonly MemoryStream _colors = new();
    private bool _isUnchanged;

    public void Add(Run run, int length, byte vector, ReadOnlySpan<byte> pixels) {
      var isMoved = run == Run.Moved;
      if (!isMoved && run == Run.Unchanged == this._isUnchanged)
        this._codes.Add(0);

      var sizeBytes = _SizeBytes(length, isMoved);
      this._codes.Add((byte)((isMoved ? _MOVED : 0) + (sizeBytes == 0 ? length : _BYTE_SIZE - 1 + sizeBytes)));
      for (var shift = 8 * (sizeBytes - 1); shift >= 0; shift -= 8)
        this._sizes.Add((byte)(length >> shift));
      if (isMoved)
        this._vectors.Add(vector);
      if (run == Run.New)
        this._colors.Write(pixels);

      this._isUnchanged = run == Run.Unchanged;
    }

    /// <summary>The whole picture, or null where its parts begin farther back than a header can say.</summary>
    public byte[]? Write() {
      var codes = XanCodes.Write([.. this._codes]);
      byte[] colors = [];
      if (this._colors.Length > 0) {
        var plain = this._colors.ToArray();
        var packed = XanPacking.Pack(plain);
        colors = packed.Length < plain.Length ? [_PACKED, .. packed] : [0, .. plain];
      }

      var (vectors, colorsAt) = (_HEADER + codes.Length + this._sizes.Count, _HEADER + codes.Length + this._sizes.Count + this._vectors.Count);
      if (colorsAt > ushort.MaxValue)
        return null;

      // Every part has to begin before the end, also one that no run asks for.
      var result = new byte[colorsAt + Math.Max(colors.Length, 1)];
      _U16(result, 0, _HEADER);
      _U16(result, 2, _HEADER + codes.Length);
      _U16(result, 4, this._vectors.Count > 0 ? vectors : 0);
      _U16(result, 6, colors.Length > 0 ? colorsAt : 0);
      codes.CopyTo(result, _HEADER);
      this._sizes.CopyTo(result, _HEADER + codes.Length);
      this._vectors.CopyTo(result, vectors);
      colors.CopyTo(result, colorsAt);
      return result;
    }

    private static void _U16(byte[] target, int at, int value) => BinaryPrimitives.WriteUInt16LittleEndian(target.AsSpan(at), (ushort)value);
  }

  private static int _SizeBytes(int length, bool isMoved)
    => length <= 8 && length >= (isMoved ? 2 : 1) ? 0 : length <= byte.MaxValue ? 1 : length <= ushort.MaxValue ? 2 : 3;

  /// <summary>Divides a picture into runs, from its end to its start, by what they and all behind them are likely to take.</summary>
  private readonly ref struct Plan {

    private readonly ReadOnlySpan<byte> _pixels;

    /// <summary>For each pixel how many from there on are unchanged, and how many are moved by the best vector.</summary>
    private readonly int[] _unchanged, _moved;
    private readonly byte[] _vectors;

    /// <summary>For each pixel the cheapest way on as the last run was unchanged (1) or not (0), and as it is new itself.</summary>
    private readonly (Run Run, int Length)[][] _best;
    private readonly bool[] _newGoesOn;

    public Plan(ReadOnlySpan<byte> pixels, byte[] previous, int width) {
      var total = pixels.Length;
      this._pixels = pixels;
      (this._unchanged, this._moved, this._vectors) = (new int[total], new int[total], new byte[total]);
      this._best = [new (Run, int)[total], new (Run, int)[total]];
      this._newGoesOn = new bool[total];
      for (var dy = -8; dy < 8; ++dy)
        for (var dx = -8; dx < 8; ++dx)
          this._Compare(previous, width, dx, dy);

      this._Choose();
    }

    public byte[]? Write() {
      var sheet = new Sheet();
      var state = 0;
      for (var at = 0; at < this._pixels.Length;) {
        var (run, length) = this._best[state][at];
        if (run == Run.New)
          while (this._newGoesOn[at + length - 1])
            ++length;

        sheet.Add(run, length, this._vectors[at], this._pixels.Slice(at, length));
        state = run == Run.Unchanged ? 1 : 0;
        at += length;
      }

      return sheet.Write();
    }

    private void _Compare(byte[] previous, int width, int dx, int dy) {
      var total = this._pixels.Length;
      var shift = dy * width + dx;
      var isUnchanged = shift == 0 && dx == 0;
      if (Math.Abs(dx) >= width)
        return;

      var (first, run) = (Math.Max(0, -shift), 0);
      var x = (Math.Min(total, total - shift) - 1) % width;
      for (var at = Math.Min(total, total - shift) - 1; at >= first; --at) {
        run = this._pixels[at] == previous[at + shift] ? run + 1 : 0;
        if (isUnchanged)
          this._unchanged[at] = run;
        else if (run > this._moved[at] && (uint)(x + dx) < (uint)width)
          (this._moved[at], this._vectors[at]) = (run, (byte)(dx << 4 | dy & 15));

        if (--x < 0)
          x = width - 1;
      }
    }

    private void _Choose() {
      var total = this._pixels.Length;
      var costs = new[] { new int[total + 1], new int[total + 1] };
      var nextNew = 0;
      for (var at = total - 1; at >= 0; --at) {
        // A new pixel either goes on into another one or ends its run.
        this._newGoesOn[at] = at + 1 < total && nextNew < costs[0][at + 1];
        var isNew = _PIXEL_BITS + (this._newGoesOn[at] ? nextNew : costs[0][at + 1]);
        nextNew = isNew;
        for (var state = 0; state < 2; ++state) {
          // New runs are mostly short; longer ones have a byte or two for their length, which their pixels outweigh.
          var (cost, best) = ((state == 0 ? 2 : 1) * _CODE_BITS + 2 + isNew, (Run.New, 1));
          // A run of one pixel saves nothing, and without it there are never more codes than pixels, where FFmpeg stops.
          if (this._unchanged[at] > 1)
            _Try(Run.Unchanged, this._unchanged[at], state * _CODE_BITS, costs[1], at, ref cost, ref best);
          if (this._moved[at] > 1)
            _Try(Run.Moved, this._moved[at], _VECTOR_BITS, costs[0], at, ref cost, ref best);
          (costs[state][at], this._best[state][at]) = (cost, best);
        }
      }
    }

    /// <summary>Tries a run at its full length and at the lengths up to which its size takes less.</summary>
    private static void _Try(Run run, int longest, int extra, int[] costs, int at, ref int cost, ref (Run, int) best) {
      for (var length = longest; length > 0; length = length > byte.MaxValue ? byte.MaxValue : length > 8 ? 8 : 0) {
        var wanted = _CODE_BITS + extra + 8 * _SizeBytes(length, run == Run.Moved) + costs[at + length];
        if (wanted < cost)
          (cost, best) = (wanted, (run, length));
      }
    }
  }
}
