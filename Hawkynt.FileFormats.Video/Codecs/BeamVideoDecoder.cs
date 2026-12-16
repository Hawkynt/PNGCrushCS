using System;
using System.Buffers.Binary;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>Beam Software VBV1 indexed 4x4 block pictures.</summary>
/// <remarks>Converted from FFmpeg libavcodec/vb.c (LGPL-2.1-or-later); see Formats/Siff/THIRD-PARTY-NOTICE.FFmpeg.txt.</remarks>
public sealed class BeamVideoDecoder : IVideoCodecDecoder<BeamVideoDecoder> {
  private static readonly CodecTag _Tag = CodecTag.FromCharacters("VBV1");
  private static ReadOnlySpan<ushort> _Patterns => [
    0x0660, 0xFF00, 0xCCCC, 0xF000, 0x8888, 0x000F, 0x1111, 0xFEC8,
    0x8CEF, 0x137F, 0xF731, 0xC800, 0x008C, 0x0013, 0x3100, 0xCC00,
    0x00CC, 0x0033, 0x3300, 0x0FF0, 0x6666, 0x00F0, 0x0F00, 0x2222,
    0x4444, 0xF600, 0x8CC8, 0x006F, 0x1331, 0x318C, 0xC813, 0x33CC,
    0x6600, 0x0CC0, 0x0066, 0x0330, 0xF900, 0xC88C, 0x009F, 0x3113,
    0x6000, 0x0880, 0x0006, 0x0110, 0xCC88, 0xFC00, 0x00CF, 0x88CC,
    0x003F, 0x1133, 0x3311, 0xF300, 0x6FF6, 0x0603, 0x08C6, 0x8C63,
    0xC631, 0x6310, 0xC060, 0x0136, 0x136C, 0x36C8, 0x6C80, 0x324C,
  ];

  private readonly int _width;
  private readonly int _height;
  private byte[] _previous;
  private byte[] _palette = new byte[768];

  private BeamVideoDecoder(int width, int height) {
    this._width = width;
    this._height = height;
    this._previous = new byte[width * height];
  }

  public static string CodecName => "Beam Software VB";

  public static bool Accepts(MediaStreamInfo stream)
    => stream.Kind == MediaStreamKind.Video && stream.Codec.EqualsIgnoringCase(_Tag);

  public static BeamVideoDecoder Create(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    if (!Accepts(stream) || stream.BitsPerPixel is not (0 or 8))
      throw new NotSupportedException("Beam Video RGB555 and non-VBV1 picture coding are not supported.");
    if (stream.Width <= 0 || stream.Height <= 0 || stream.Width % 4 != 0 || stream.Height % 4 != 0
        || (long)stream.Width * stream.Height > 64 * 1024 * 1024)
      throw new NotSupportedException("Beam Video requires positive, four-pixel-aligned dimensions within the 64-megapixel decoding limit.");
    return new(stream.Width, stream.Height);
  }

  public bool TryDecode(CodedPacket packet, out RawImage frame) {
    var input = packet.Data.Span;
    var flags = BinaryPrimitives.ReadUInt16LittleEndian(_Take(ref input, 2));
    var offset = 0L;
    if ((flags & 1) != 0) {
      var motion = _Take(ref input, 4);
      var x = BinaryPrimitives.ReadInt16LittleEndian(motion);
      var y = BinaryPrimitives.ReadInt16LittleEndian(motion[2..]);
      if (Math.Abs((int)y) > this._height)
        throw new InvalidDataException("Beam Video global motion is outside the picture.");
      offset = x + (long)y * this._width;
    }

    var indices = (flags & 8) != 0 ? this._DecodeBlocks(_Chunk(ref input), offset) : (byte[])this._previous.Clone();
    var palette = (byte[])this._palette.Clone();
    if ((flags & 16) != 0) {
      var chunk = _Chunk(ref input);
      var start = _Byte(ref chunk);
      var count = (int)_Byte(ref chunk);
      if (count == 0)
        count = 256;
      if (start + count > 256)
        throw new InvalidDataException("Beam Video palette runs outside its 256 entries.");
      _Take(ref chunk, 3 * count).CopyTo(palette.AsSpan(start * 3));
    }

    this._previous = indices;
    this._palette = palette;
    frame = new() {
      Width = this._width,
      Height = this._height,
      Format = PixelFormat.Indexed8,
      PixelData = (byte[])indices.Clone(),
      Palette = (byte[])palette.Clone(),
      PaletteCount = 256,
    };
    return true;
  }

  private byte[] _DecodeBlocks(ReadOnlySpan<byte> input, long globalOffset) {
    var result = new byte[this._previous.Length];
    var control = 0;
    var block = 0;
    for (var y = 0; y < this._height; y += 4)
      for (var x = 0; x < this._width; x += 4, ++block) {
        if ((block & 3) == 0)
          control = _Byte(ref input);
        var type = (control >> 6) & 3;
        control <<= 2;
        var at = y * this._width + x;
        var source = at + globalOffset;
        switch (type) {
          case 0:
            this._CopyBlock(result, at, source);
            break;
          case 1: {
            var motion = _Byte(ref input);
            if (motion == 0) {
              for (var row = 0; row < 4; ++row)
                _Take(ref input, 4).CopyTo(result.AsSpan(at + row * this._width, 4));
            } else {
              var dx = ((motion & 15) ^ 8) - 8;
              var dy = ((motion >> 4) ^ 8) - 8;
              this._CopyBlock(result, at, source + dx + (long)dy * this._width);
            }
            break;
          }
          case 2: {
            var color = _Byte(ref input);
            for (var row = 0; row < 4; ++row)
              result.AsSpan(at + row * this._width, 4).Fill(color);
            break;
          }
          case 3: {
            var code = _Byte(ref input);
            var mode = code >> 6;
            if (mode == 3)
              throw new InvalidDataException("Beam Video pattern mode 3 is invalid.");
            var pattern = (int)_Patterns[code & 63];
            if (mode == 1)
              pattern = ~pattern;
            var a = _Byte(ref input);
            var b = mode == 0 ? _Byte(ref input) : (byte)0;
            for (var row = 0; row < 4; ++row)
              for (var col = 0; col < 4; ++col, pattern >>= 1) {
                var old = source + row * this._width + col;
                result[at + row * this._width + col] = (pattern & 1) == 0 ? a
                  : mode == 0 ? b : old >= 0 && old < this._previous.Length ? this._previous[(int)old] : a;
              }
            break;
          }
        }
      }
    return result;
  }

  private void _CopyBlock(byte[] target, int at, long source) {
    for (var row = 0; row < 4; ++row) {
      var from = source + row * this._width;
      if (from >= 0 && from <= this._previous.Length - 4)
        this._previous.AsSpan((int)from, 4).CopyTo(target.AsSpan(at + row * this._width, 4));
    }
  }

  private static byte _Byte(ref ReadOnlySpan<byte> input) => _Take(ref input, 1)[0];

  private static ReadOnlySpan<byte> _Chunk(ref ReadOnlySpan<byte> input) {
    var size = BinaryPrimitives.ReadUInt32LittleEndian(_Take(ref input, 4));
    if (size < 4 || size - 4 > input.Length)
      throw new InvalidDataException("Beam Video chunk length is invalid.");
    return _Take(ref input, (int)size - 4);
  }

  private static ReadOnlySpan<byte> _Take(ref ReadOnlySpan<byte> input, int count) {
    if (count < 0 || count > input.Length)
      throw new InvalidDataException("Beam Video packet is truncated.");
    var result = input[..count];
    input = input[count..];
    return result;
  }
}
