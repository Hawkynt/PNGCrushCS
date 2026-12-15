using System;
using System.Buffers.Binary;
using System.IO;
using System.IO.Compression;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>Decodes Feeble Files / ScummVM DXA indexed pictures, palette updates and temporal block deltas.</summary>
/// <remarks>
/// Adapted from FFmpeg libavcodec/dxa.c, copyright (c) 2007 Konstantin Shishkov,
/// LGPL-2.1-or-later. See THIRD-PARTY-NOTICE.Dxa.txt.
/// Methods 4, 6 and 7 lack verified payload semantics and are refused.
/// </remarks>
public sealed class DxaVideoDecoder : IVideoCodecDecoder<DxaVideoDecoder> {
  internal const int PaletteBytes = 768;
  private static readonly int[] _HighShifts = [0, 8, 8, 8, 4, 4];
  private static readonly int[] _LowShifts = [0, 0, 8, 4, 0, 4];
  private readonly int _width;
  private readonly int _height;
  private readonly int _size;
  private byte[] _palette = new byte[PaletteBytes];
  private byte[]? _previous;

  public static string CodecName => "Feeble Files / ScummVM DXA";

  public static bool Accepts(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    return stream.Kind == MediaStreamKind.Video &&
      (stream.Codec.EqualsIgnoringCase(CodecTag.FromCharacters("DEXA")) ||
       stream.Codec.EqualsIgnoringCase(CodecTag.FromCharacters("DXA ")) ||
       string.Equals(stream.CodecId, "dxa", StringComparison.OrdinalIgnoreCase));
  }

  internal static void Validate(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    if (stream.Kind != MediaStreamKind.Video || stream.BitsPerPixel is not (0 or 8))
      throw new NotSupportedException("DXA requires an 8-bit indexed video stream.");
    if (stream.Width is < 4 or > 2048 || stream.Height is < 4 or > 2048 ||
        stream.Width % 4 != 0 || stream.Height % 4 != 0)
      throw new NotSupportedException($"DXA dimensions must be multiples of four, at most 2048: {stream.Width}x{stream.Height}.");
  }

  public static DxaVideoDecoder Create(MediaStreamInfo stream) {
    Validate(stream);
    return new(stream.Width, stream.Height);
  }

  private DxaVideoDecoder(int width, int height) {
    this._width = width;
    this._height = height;
    this._size = width * height;
  }

  /// <summary>Decodes one complete packet without changing the reference on malformed input.</summary>
  public bool TryDecode(CodedPacket packet, out RawImage frame) {
    var bytes = packet.Data.Span;
    var palette = this._palette;
    if (bytes.StartsWith("CMAP"u8)) {
      if (bytes.Length < 4 + PaletteBytes)
        throw new InvalidDataException("Truncated DXA CMAP palette.");
      palette = bytes.Slice(4, PaletteBytes).ToArray();
      bytes = bytes[(4 + PaletteBytes)..];
      if (bytes.IsEmpty)
        throw new InvalidDataException("DXA CMAP has no following picture.");
    }

    byte[] pixels;
    if (bytes.IsEmpty || bytes.SequenceEqual("NULL"u8))
      pixels = this._previous ?? new byte[this._size];
    else {
      if (bytes.Length < 9 || !bytes.StartsWith("FRAM"u8))
        throw new InvalidDataException("DXA packet lacks a complete FRAM or NULL header.");
      if (BinaryPrimitives.ReadUInt32BigEndian(bytes[5..]) != bytes.Length - 9)
        throw new InvalidDataException("DXA FRAM payload length does not match the packet.");
      var method = bytes[4];
      if (method is not (2 or 3 or 5 or 12 or 13))
        throw new NotSupportedException($"DXA compression method {method} is not supported.");
      if (method != 2 && this._previous is null)
        throw new InvalidDataException("DXA delta has no reference picture.");
      var data = _Inflate(bytes[9..], method is 12 or 13 ? this._size * 2 + 12 : this._size);
      if (method == 12)
        pixels = this._DecodeMethod12(data, this._previous!);
      else if (method == 13)
        pixels = this._DecodeBlocks(data, this._previous!);
      else {
        if (data.Length != this._size)
          throw new InvalidDataException("DXA inflated index plane has the wrong length.");
        pixels = data;
        if (method != 2)
          for (var i = 0; i < pixels.Length; ++i)
            pixels[i] ^= this._previous![i];
      }
    }

    this._palette = palette;
    this._previous = pixels;
    frame = new() {
      Width = this._width, Height = this._height, Format = PixelFormat.Indexed8,
      PixelData = (byte[])pixels.Clone(), Palette = (byte[])palette.Clone(), PaletteCount = 256,
    };
    return true;
  }

  private static byte[] _Inflate(ReadOnlySpan<byte> compressed, int limit) {
    using var source = new MemoryStream(compressed.ToArray());
    using var zlib = new ZLibStream(source, CompressionMode.Decompress);
    var result = new byte[limit];
    var length = 0;
    while (length < result.Length) {
      var read = zlib.Read(result.AsSpan(length));
      if (read == 0)
        break;
      length += read;
    }
    if (zlib.ReadByte() != -1)
      throw new InvalidDataException("DXA inflated payload exceeds its picture bound.");
    return result.AsSpan(0, length).ToArray();
  }

  // ScummVM method 12 is an inline stream. FFmpeg also accepts method 12
  // with the method 13 partition layout. Require complete consumption for the
  // inline form so a partitioned header is not mistaken for a string of skips.
  private byte[] _DecodeMethod12(ReadOnlySpan<byte> payload, byte[] previous) {
    try {
      return this._DecodeInlineBlocks(payload, previous);
    } catch (InvalidDataException) when (payload.Length >= 12 + this._size / 16) {
      return this._DecodeBlocks(payload, previous);
    }
  }

  private byte[] _DecodeInlineBlocks(ReadOnlySpan<byte> stream, byte[] previous) {
    var result = (byte[])previous.Clone();
    for (var y = 0; y < this._height; y += 4)
      for (var x = 0; x < this._width; x += 4) {
        var opcode = _Byte(ref stream);
        switch (opcode) {
          case 0 or 5:
            break;
          case 2:
            this._Fill(result, x, y, 4, _Byte(ref stream));
            break;
          case 3:
            this._Raw(result, x, y, 4, ref stream);
            break;
          case 4:
            this._Motion(result, previous, x, y, 4, _Byte(ref stream));
            break;
          case 1 or >= 10 and <= 15: {
            var mask = opcode == 1
              ? _Word(ref stream, 2)
              : _ExpandMask(opcode, _Byte(ref stream));
            for (var i = 0; i < 16; ++i)
              if ((mask & (0x8000u >> i)) != 0)
                result[(y + i / 4) * this._width + x + i % 4] = _Byte(ref stream);
            break;
          }
          default:
            throw new InvalidDataException($"Unknown DXA method 12 block opcode {opcode}.");
        }
      }
    if (!stream.IsEmpty)
      throw new InvalidDataException("DXA method 12 inline stream has trailing bytes.");
    return result;
  }

  private byte[] _DecodeBlocks(ReadOnlySpan<byte> payload, byte[] previous) {
    var count = this._size / 16;
    if (payload.Length < 12 + count)
      throw new InvalidDataException("Truncated DXA block header or opcode stream.");
    var literalSize = BinaryPrimitives.ReadUInt32BigEndian(payload);
    var motionSize = BinaryPrimitives.ReadUInt32BigEndian(payload[4..]);
    var maskSize = BinaryPrimitives.ReadUInt32BigEndian(payload[8..]);
    var streams = payload[(12 + count)..];
    if ((ulong)literalSize + motionSize > (ulong)streams.Length ||
        maskSize > (ulong)streams.Length - literalSize - motionSize)
      throw new InvalidDataException("DXA block partitions exceed the inflated payload.");
    var codes = payload.Slice(12, count);
    var literals = streams[..(int)literalSize];
    var motion = streams.Slice((int)literalSize, (int)motionSize);
    // The reference decoder uses the remaining bytes as the mask partition.
    var masks = streams[((int)literalSize + (int)motionSize)..];
    var result = (byte[])previous.Clone();
    var block = 0;
    for (var y = 0; y < this._height; y += 4)
      for (var x = 0; x < this._width; x += 4) {
        var opcode = codes[block++];
        switch (opcode) {
          case 0 or 5:
            break;
          case 2:
            this._Fill(result, x, y, 4, _Byte(ref literals));
            break;
          case 3:
            this._Raw(result, x, y, 4, ref literals);
            break;
          case 4:
            this._Motion(result, previous, x, y, 4, _Byte(ref motion));
            break;
          case 1 or >= 10 and <= 15: {
            var mask = opcode == 1
              ? (uint)_Word(ref masks, 2)
              : _ExpandMask(opcode, _Byte(ref masks));
            for (var i = 0; i < 16; ++i)
              if ((mask & (0x8000u >> i)) != 0)
                result[(y + i / 4) * this._width + x + i % 4] = _Byte(ref literals);
            break;
          }
          case 8: {
            var selectors = _Byte(ref masks);
            for (var k = 0; k < 4; ++k) {
              var sx = x + (k % 2) * 2;
              var sy = y + (k / 2) * 2;
              switch ((selectors >> (6 - k * 2)) & 3) {
                case 1: this._Fill(result, sx, sy, 2, _Byte(ref literals)); break;
                case 2: this._Motion(result, previous, sx, sy, 2, _Byte(ref motion)); break;
                case 3: this._Raw(result, sx, sy, 2, ref literals); break;
              }
            }
            break;
          }
          case 32 or 33 or 34: {
            var colors = opcode - 30;
            var bits = colors == 2 ? 1 : 2;
            var pattern = _Word(ref masks, bits * 2);
            var entries = _Take(ref literals, colors);
            for (var i = 0; i < 16; ++i) {
              var index = (int)(pattern & ((1u << bits) - 1));
              if (index >= colors)
                throw new InvalidDataException("DXA pattern selects a missing colour.");
              result[(y + i / 4) * this._width + x + i % 4] = entries[index];
              pattern >>= bits;
            }
            break;
          }
          default:
            throw new InvalidDataException($"Unknown DXA block opcode {opcode}.");
        }
      }
    return result;
  }

  private static uint _ExpandMask(int opcode, byte mask) =>
    (uint)(((mask & 0xF0) << _HighShifts[opcode - 10]) | ((mask & 15) << _LowShifts[opcode - 10]));

  private static ReadOnlySpan<byte> _Take(ref ReadOnlySpan<byte> stream, int count) {
    if (stream.Length < count)
      throw new InvalidDataException("Truncated DXA block partition.");
    var result = stream[..count];
    stream = stream[count..];
    return result;
  }

  private static byte _Byte(ref ReadOnlySpan<byte> stream) => _Take(ref stream, 1)[0];

  private static uint _Word(ref ReadOnlySpan<byte> stream, int count) => count == 2
    ? BinaryPrimitives.ReadUInt16BigEndian(_Take(ref stream, 2))
    : BinaryPrimitives.ReadUInt32BigEndian(_Take(ref stream, 4));

  private void _Fill(byte[] result, int x, int y, int size, byte value) {
    for (var row = 0; row < size; ++row)
      result.AsSpan((y + row) * this._width + x, size).Fill(value);
  }

  private void _Raw(byte[] result, int x, int y, int size, ref ReadOnlySpan<byte> literals) {
    for (var row = 0; row < size; ++row)
      _Take(ref literals, size).CopyTo(result.AsSpan((y + row) * this._width + x, size));
  }

  private static int _SignedNibble(int value) => (value & 8) == 0 ? value : 8 - value;

  private void _Motion(byte[] result, byte[] previous, int x, int y, int size, byte vector) {
    var sx = x + _SignedNibble(vector >> 4);
    var sy = y + _SignedNibble(vector & 15);
    if (sx < 0 || sy < 0 || sx + size > this._width || sy + size > this._height)
      throw new InvalidDataException("DXA motion vector points outside the reference picture.");
    for (var row = 0; row < size; ++row)
      previous.AsSpan((sy + row) * this._width + sx, size).CopyTo(result.AsSpan((y + row) * this._width + x, size));
  }
}
