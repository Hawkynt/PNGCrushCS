using System;
using System.Buffers.Binary;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>Cyberia 2 M95 indexed video: C93-derived tiles, dictionary tiles and relative motion.</summary>
/// <remarks>Independent implementation of the documented M95 and C93 behavior. No real-file
/// or NihAV pixel comparisons have yet verified the M95-specific interpretation.</remarks>
public sealed class M95VideoDecoder : IVideoCodecDecoder<M95VideoDecoder> {

  private const int _WIDTH = 320;
  private const int _HEIGHT = 192;
  private const int _PIXELS = _WIDTH * _HEIGHT;
  private static readonly CodecTag _Tag = CodecTag.FromCharacters("M95 ");

  private byte[] _previous = new byte[_PIXELS];
  private byte[] _older = new byte[_PIXELS];
  private byte[] _palette = new byte[768];

  public static string CodecName => "Interplay M95 Video";

  public static bool Accepts(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    return stream.Kind == MediaStreamKind.Video && stream.Codec.EqualsIgnoringCase(_Tag);
  }

  public static M95VideoDecoder Create(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    if (!Accepts(stream) || stream.Width != _WIDTH || stream.Height != _HEIGHT)
      throw new NotSupportedException("M95 decodes 320x192 indexed pictures.");

    return new();
  }

  private M95VideoDecoder() { }

  public bool TryDecode(CodedPacket packet, out RawImage frame) {
    // Packet layout: flags byte, coded picture, then a 768-byte BGR palette when flag bit 0 is set.
    var data = packet.Data.Span;
    if (data.IsEmpty || (data[0] & ~1) != 0)
      throw new InvalidDataException("M95 picture packet has invalid flags.");
    var paletteLength = (data[0] & 1) != 0 ? 768 : 0;
    if (data.Length < 1 + paletteLength)
      throw new InvalidDataException("M95 picture packet is shorter than its palette.");
    var picture = data[1..^paletteLength];
    var update = data[^paletteLength..];

    var input = new Cursor(picture);
    var dictionaryOffset = input.Word();
    var dictionary = Array.Empty<byte>();
    if (dictionaryOffset != 0) {
      if (dictionaryOffset < 2 || dictionaryOffset >= picture.Length)
        throw new InvalidDataException("M95 dictionary offset is outside the picture.");

      dictionary = _UnpackDictionary(picture[dictionaryOffset..]);
      input = new(picture[2..dictionaryOffset]);
    }

    var next = (byte[])this._older.Clone();
    var dictionaryPosition = 0;
    for (var y = 0; y < _HEIGHT; y += 8)
      for (var x = 0; x < _WIDTH; x += 16) {
        var modes = input.Byte();
        _Tile(modes & 15, x, y, next, this._previous, ref input, dictionary, ref dictionaryPosition);
        _Tile(modes >> 4, x + 8, y, next, this._previous, ref input, dictionary, ref dictionaryPosition);
      }

    var palette = this._palette;
    if (!update.IsEmpty) {
      palette = new byte[768];
      for (var i = 0; i < palette.Length; i += 3) {
        palette[i] = update[i + 2];
        palette[i + 1] = update[i + 1];
        palette[i + 2] = update[i];
      }
    }

    // Only successful pictures change the reference history or palette. The returned arrays
    // are snapshots; decoding a subsequent picture cannot alter them.
    this._older = this._previous;
    this._previous = next;
    this._palette = palette;
    frame = new() {
      Width = _WIDTH, Height = _HEIGHT, Format = PixelFormat.Indexed8,
      PixelData = (byte[])next.Clone(), Palette = (byte[])palette.Clone(), PaletteCount = 256,
    };
    return true;
  }

  private static void _Tile(int mode, int x, int y, byte[] target, byte[] previous,
      ref Cursor input, ReadOnlySpan<byte> dictionary, ref int dictionaryPosition) {
    switch (mode) {
      case 1:
        _Indexed(target, x, y, 8, 3, ref input);
        break;
      case 2:
        _CopyAbsolute(previous, target, input.Word(), x, y, 8);
        break;
      case 3:
        _CopyAbsolute(previous, target, y * _WIDTH + x, x, y, 8);
        break;
      case 4:
        if (dictionaryPosition > dictionary.Length - 64)
          throw new InvalidDataException("M95 dictionary tile exceeds the unpacked dictionary.");
        _Literal(target, x, y, dictionary.Slice(dictionaryPosition, 64));
        dictionaryPosition += 64;
        break;
      case 6:
      case 7:
        for (var dy = 0; dy < 8; dy += 4)
          for (var dx = 0; dx < 8; dx += 4)
            _CopyAbsolute(mode == 6 ? previous : target, target, input.Word(), x + dx, y + dy, 4);
        break;
      case 8:
        _Indexed(target, x, y, 8, 1, ref input);
        break;
      case 9:
      case 12: {
        var size = mode == 9 ? 2 : 4;
        for (var dy = 0; dy < 8; dy += size)
          for (var dx = 0; dx < 8; dx += size) {
            var displacement = input.Byte();
            var sx = x + dx + _SignedNibble(displacement & 15);
            var sy = y + dy + _SignedNibble(displacement >> 4);
            if (sx < 0 || sx > _WIDTH - size || sy < 0 || sy > _HEIGHT - size)
              throw new InvalidDataException("M95 relative motion points outside the previous picture.");
            _CopyAbsolute(previous, target, sy * _WIDTH + sx, x + dx, y + dy, size);
          }
        break;
      }
      case 10:
      case 11:
      case 13:
        for (var dy = 0; dy < 8; dy += 4)
          for (var dx = 0; dx < 8; dx += 4)
            if (mode == 11)
              _Grouped(target, x + dx, y + dy, ref input);
            else
              _Indexed(target, x + dx, y + dy, 4, mode == 10 ? 1 : 2, ref input);
        break;
      case 14:
        break;
      case 15:
        _Literal(target, x, y, input.Take(64));
        break;
      default:
        throw new NotSupportedException($"M95 picture mode 0x{mode:X} is undocumented.");
    }
  }

  private static int _SignedNibble(int value) => (value ^ 8) - 8;

  private static void _Literal(byte[] target, int x, int y, ReadOnlySpan<byte> data) {
    for (var row = 0; row < 8; ++row)
      data.Slice(row * 8, 8).CopyTo(target.AsSpan((y + row) * _WIDTH + x, 8));
  }

  private static void _CopyAbsolute(byte[] source, byte[] target, int offset, int x, int y, int size) {
    var sy = offset / _WIDTH;
    var sx = offset % _WIDTH;
    if (sy > _HEIGHT - size)
      throw new InvalidDataException("M95 absolute motion points outside the reference picture.");

    // C93 absolute motion wraps the horizontal coordinate within each source row. The inherited
    // C93 order copies the wrapped part of every row first, then the main part, one row at a time,
    // so a current-picture copy overlapping its own rows reads rows it has already rewritten.
    var main = Math.Min(size, _WIDTH - sx);
    var wrap = size - main;
    if (wrap > 0)
      for (var row = 0; row < size; ++row)
        source.AsSpan((sy + row) * _WIDTH, wrap).CopyTo(target.AsSpan((y + row) * _WIDTH + x + main, wrap));
    for (var row = 0; row < size; ++row)
      source.AsSpan((sy + row) * _WIDTH + sx, main).CopyTo(target.AsSpan((y + row) * _WIDTH + x, main));
  }

  private static void _Indexed(byte[] target, int x, int y, int size, int bits, ref Cursor input) {
    var colors = input.Take(1 << bits);
    var packed = input.Take(size * size * bits / 8);
    var mask = (1 << bits) - 1;
    var bit = 0;
    for (var row = 0; row < size; ++row)
      for (var col = 0; col < size; ++col) {
        var shift = bit & 7;
        var index = packed[bit >> 3] >> shift;
        if (shift + bits > 8)
          index |= packed[(bit >> 3) + 1] << (8 - shift);
        target[(y + row) * _WIDTH + x + col] = colors[index & mask];
        bit += bits;
      }
  }

  private static void _Grouped(byte[] target, int x, int y, ref Cursor input) {
    var colors = input.Take(4);
    var mask = input.Word();
    for (var row = 0; row < 4; ++row)
      for (var col = 0; col < 4; ++col) {
        var index = ((mask >> (row * 4 + col)) & 1) == 0 ? (row < 2 ? 0 : 3) : (col < 2 ? 1 : 2);
        target[(y + row) * _WIDTH + x + col] = colors[index];
      }
  }

  private static byte[] _UnpackDictionary(ReadOnlySpan<byte> source) {
    var input = new Cursor(source);
    var result = new byte[_PIXELS];
    var written = 0;
    while (true) {
      var tag = input.Word();
      for (var bit = 0; bit < 16; ++bit) {
        if ((tag & (1 << bit)) != 0) {
          if (written == result.Length)
            throw new InvalidDataException("M95 dictionary exceeds one picture.");
          result[written++] = input.Byte();
          continue;
        }

        var token = input.Word();
        var distance = token & 1023;
        if (distance == 0)
          return result.AsSpan(0, written).ToArray();
        var length = (token >> 10) + 3;
        if (distance > written || length > result.Length - written)
          throw new InvalidDataException("M95 dictionary match is outside the bounded output.");
        for (var i = 0; i < length; ++i) {
          result[written] = result[written - distance];
          ++written;
        }
      }
    }
  }

  private ref struct Cursor(ReadOnlySpan<byte> bytes) {
    private ReadOnlySpan<byte> _remaining = bytes;

    internal ReadOnlySpan<byte> Take(int length) {
      if (length > this._remaining.Length)
        throw new InvalidDataException("M95 picture or dictionary data is truncated.");
      var value = this._remaining[..length];
      this._remaining = this._remaining[length..];
      return value;
    }

    internal byte Byte() => this.Take(1)[0];
    internal ushort Word() => BinaryPrimitives.ReadUInt16LittleEndian(this.Take(2));
  }
}
