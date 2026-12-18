// Adapted from FFmpeg libavcodec/hnm4video.c, copyright (c) 2012 David Kment.
// Upstream: LGPL-2.1-or-later; this adaptation: LGPL-3.0-or-later.
// https://github.com/FFmpeg/FFmpeg/blob/master/libavcodec/hnm4video.c

using System;
using System.Buffers.Binary;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>Decodes the palettised Cryo HNM4 and HNM4A video variants.</summary>
public sealed class Hnm4VideoDecoder : IVideoCodecDecoder<Hnm4VideoDecoder> {

  private static readonly CodecTag _Tag = CodecTag.FromCharacters("HNM4");
  private readonly int _width;
  private readonly int _height;
  private readonly bool _variantA;
  private byte[] _current;
  private byte[] _previous;
  private readonly byte[] _palette = new byte[256 * 3];
  private bool _hasFrame;

  private Hnm4VideoDecoder(int width, int height, bool variantA) {
    this._width = width;
    this._height = height;
    this._variantA = variantA;
    this._current = new byte[width * height];
    this._previous = new byte[width * height];
  }

  /// <summary>The registered name for both HNM4 bitstream variants.</summary>
  public static string CodecName => "Cryo HNM4 video";

  /// <summary>Recognizes the native HNM4 codec tag or FFmpeg codec identifier.</summary>
  public static bool Accepts(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    return stream.Kind == MediaStreamKind.Video &&
      (stream.Codec.EqualsIgnoringCase(_Tag) || string.Equals(stream.CodecId, "hnm4video", StringComparison.OrdinalIgnoreCase));
  }

  /// <summary>Creates a decoder using the dimensions and explicit variant byte from the stream.</summary>
  public static Hnm4VideoDecoder Create(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    // The native header stores 16-bit dimensions; bound allocations to a practical image size.
    if (stream.Width <= 0 || stream.Height <= 0 || (stream.Height & 1) != 0 ||
        stream.Width > ushort.MaxValue || stream.Height > ushort.MaxValue ||
        (long)stream.Width * stream.Height > 16 * 1024 * 1024)
      throw new NotSupportedException("HNM4 requires positive dimensions, even height and at most 16777216 pixels.");
    if (stream.BitsPerPixel is not (0 or 8))
      throw new NotSupportedException("HNM4 video requires eight-bit palette indices.");
    if (stream.CodecPrivateData.IsEmpty)
      throw new InvalidDataException("HNM4 video requires a variant byte.");
    var version = stream.CodecPrivateData.Span[0];
    if (version is not (0x40 or 0x4a))
      throw new NotSupportedException($"HNM4 variant 0x{version:X2} is unsupported.");

    return new(stream.Width, stream.Height, version == 0x4a);
  }

  /// <summary>Applies a palette or picture chunk; palette-only packets produce no picture.</summary>
  public bool TryDecode(CodedPacket packet, out RawImage frame) {
    frame = null!;
    var data = packet.Data.Span;
    if (data.IsEmpty) {
      if (!this._hasFrame)
        return false;
      frame = this._Display();
      return true;
    }

    _Require(data.Length >= 8, "chunk header");
    var length = (int)(BinaryPrimitives.ReadUInt32LittleEndian(data) & 0x00ffffff);
    _Require(length == data.Length, "chunk size");
    switch (BinaryPrimitives.ReadUInt16LittleEndian(data[4..])) {
      case 0x4c50: // PL
        this._ReadPalette(data[8..], this._variantA && (data[7] & 0x80) != 0);
        return false;
      case 0x5a49: // IZ
        _Require(data.Length >= 12, "intra header");
        // FFmpeg unpacks into the current buffer and stops at the end code: an intra picture that
        // ends early (Lost Eden's PLAQUE0.HNM) leaves the rest of that buffer as it was.
        var key = (byte[])this._current.Clone();
        _DecodeIntra(data[12..], key);
        this._current = key;
        key.CopyTo(this._previous, 0);
        break;
      case 0x5549: // IU
        _Require(this._hasFrame, "interframe without an intra reference");
        // Work on a copy so a malformed packet does not corrupt the references.
        var target = (byte[])this._current.Clone();
        if (this._variantA)
          this._DecodeColumns(data[8..], target);
        else
          this._DecodePairs(data[8..], target);
        this._current = this._previous;
        this._previous = target;
        break;
      case 0x5649: // IV
        throw new NotSupportedException("HNM4 IV interframes use a different coding unsupported by the FFmpeg HNM4 reference decoder.");
      default:
        throw new InvalidDataException("Unknown HNM4 video chunk.");
    }

    this._hasFrame = true;
    frame = this._Display();
    return true;
  }

  private RawImage _Display() {
    var pixels = new byte[this._previous.Length];
    if (this._variantA)
      this._previous.CopyTo(pixels, 0);
    else
      for (var y = 0; y < this._height; ++y)
        for (var x = 0; x < this._width; ++x)
          pixels[y * this._width + x] = this._previous[(y & ~1) * this._width + 2 * x + (y & 1)];

    return new() {
      Width = this._width,
      Height = this._height,
      Format = PixelFormat.Indexed8,
      PixelData = pixels,
      Palette = (byte[])this._palette.Clone(),
      PaletteCount = 256,
    };
  }

  private void _ReadPalette(ReadOnlySpan<byte> data, bool eightBit) {
    var reader = new _Reader(data);
    var palette = (byte[])this._palette.Clone();
    while (!reader.End) {
      var index = reader.Byte();
      var count = (int)reader.Byte();
      if (index == 255 && count == 255)
        break;
      if (count == 0)
        count = 256;
      for (var i = 0; i < count; ++i) {
        var entry = ((index + i) & 255) * 3;
        for (var channel = 0; channel < 3; ++channel) {
          var component = reader.Byte();
          _Require(eightBit || component <= 63, "six-bit palette component");
          palette[entry + channel] = eightBit ? component : (byte)(component << 2);
        }
      }
    }
    palette.CopyTo(this._palette, 0);
  }

  private static void _DecodeIntra(ReadOnlySpan<byte> data, Span<byte> target) {
    var reader = new _Reader(data);
    var position = 0;
    while (!reader.End) {
      if (reader.Bit()) {
        _Range(position, 1, target.Length);
        target[position++] = reader.Byte();
        continue;
      }

      int count, distance;
      if (reader.Bit()) {
        var word = reader.Word();
        count = word & 7;
        distance = (word >> 3) - 8192;
        if (count == 0) {
          count = reader.Byte();
          if (count == 0)
            break;
        }
      } else {
        count = (reader.Bit() ? 2 : 0) + (reader.Bit() ? 1 : 0);
        distance = reader.Byte() - 256;
      }

      count += 2;
      _Range(position, count, target.Length);
      _Range(position + distance, count, target.Length);
      for (var i = 0; i < count; ++i, ++position)
        target[position] = target[position + distance];
    }
  }

  private void _DecodePairs(ReadOnlySpan<byte> data, byte[] target) {
    var reader = new _Reader(data);
    var position = 0;
    while (!reader.End) {
      var opcode = reader.Byte();
      var count = opcode & 31;
      if (count == 0) {
        switch (opcode >> 5) {
          case 0:
            _Range(position, 2, target.Length);
            target[position++] = reader.Byte();
            target[position++] = reader.Byte();
            break;
          case 1:
            position += 2 * reader.Byte();
            break;
          case 2:
            position += 2 * reader.Word();
            break;
          case 3:
            count = 2 * reader.Byte();
            _Range(position, count, target.Length);
            target.AsSpan(position, count).Fill(reader.Byte());
            position += count;
            break;
          default:
            return;
        }
        _Range(position, 0, target.Length);
        continue;
      }

      var word = reader.Word();
      var source = (opcode & 0x20) != 0 ? this._previous : target;
      var offset = position + 2 * (word >> 1) - 32768;
      var backline = (opcode & 0x40) != 0;
      var step = (opcode & 0x80) != 0 ? -2 : 2;
      _Range(position, 2 * count, target.Length);
      var start = position;
      for (var i = 0; i < count; ++i, offset += step) {
        var first = backline ? offset - 2 * this._width + 1 : offset;
        var second = backline ? offset : offset + 1;
        _Range(first, 1, source.Length);
        _Range(second, 1, source.Length);
        target[position++] = source[first];
        target[position++] = source[second];
      }
      if ((word & 1) != 0)
        for (var i = start; i < position; i += 2)
          (target[i], target[i + 1]) = (target[i + 1], target[i]);
    }
  }

  private void _DecodeColumns(ReadOnlySpan<byte> data, byte[] target) {
    var reader = new _Reader(data);
    var position = 0;
    while (!reader.End) {
      var opcode = reader.Byte();
      var count = opcode & 63;
      if (count == 0) {
        switch (opcode >> 6) {
          case 0:
            position += reader.Byte();
            break;
          case 1:
            _Range(position, this._width + 1, target.Length);
            target[position] = reader.Byte();
            target[position + this._width] = reader.Byte();
            ++position;
            break;
          case 2:
            position += this._width;
            break;
          default:
            return;
        }
        _Range(position, 0, target.Length);
        continue;
      }

      var source = (opcode & 0x40) != 0 ? this._previous : target;
      var offset = position + reader.Word() - ((opcode & 0x80) != 0 ? 65536 : 0);
      _Range(position, this._width + count, target.Length);
      _Range(offset, this._width + count, source.Length);
      for (var i = 0; i < count; ++i, ++position, ++offset) {
        target[position] = source[offset];
        target[position + this._width] = source[offset + this._width];
      }
    }
  }

  private static void _Range(int start, int count, int length)
    => _Require(start >= 0 && count >= 0 && start <= length - count, "pixel range");

  private static void _Require(bool condition, string field) {
    if (!condition)
      throw new InvalidDataException($"Invalid or truncated HNM4 {field}.");
  }

  private ref struct _Reader {
    private readonly ReadOnlySpan<byte> _data;

    public _Reader(ReadOnlySpan<byte> data) => this._data = data;
    private int _position;
    private uint _bits;
    private int _remaining;

    public readonly bool End => this._position == this._data.Length;

    public byte Byte() {
      _Require(this._position < this._data.Length, "byte");
      return this._data[this._position++];
    }

    public ushort Word() {
      _Require(this._data.Length - this._position >= 2, "word");
      var value = BinaryPrimitives.ReadUInt16LittleEndian(this._data[this._position..]);
      this._position += 2;
      return value;
    }

    public bool Bit() {
      if (this._remaining == 0) {
        _Require(this._data.Length - this._position >= 4, "control word");
        this._bits = BinaryPrimitives.ReadUInt32LittleEndian(this._data[this._position..]);
        this._position += 4;
        this._remaining = 32;
      }
      var result = (this._bits & 0x80000000) != 0;
      this._bits <<= 1;
      --this._remaining;
      return result;
    }
  }
}
