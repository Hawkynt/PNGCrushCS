using System;
using System.Buffers.Binary;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>Decodes Beam Software's PAL8 VBV1 block video.</summary>
/// <remarks>Adapted from FFmpeg libavcodec/vb.c, copyright (c) 2007 Konstantin Shishkov,
/// LGPL-2.1-or-later. See BeamVb.md and THIRD-PARTY-NOTICE.BeamVb.txt.</remarks>
public sealed class BeamVbVideoDecoder : IVideoCodecDecoder<BeamVbVideoDecoder> {
  internal static readonly CodecTag Tag = CodecTag.FromCharacters("VBV1");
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
  private byte[] _alpha = new byte[256];

  public static string CodecName => "Beam Software VB Video";

  // Only PAL8 streams: SIFF version 2 tags RGB555 pictures VBV1 as well, and claiming them here
  // would shadow a decoder that can read them.
  public static bool Accepts(MediaStreamInfo stream) =>
    stream.Kind == MediaStreamKind.Video && stream.BitsPerPixel is 0 or 8 &&
    (stream.Codec.EqualsIgnoringCase(Tag) || string.Equals(stream.CodecId, "vb", StringComparison.OrdinalIgnoreCase));

  internal static void Validate(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    if (stream.Kind != MediaStreamKind.Video || stream.BitsPerPixel is not (0 or 8))
      throw new NotSupportedException("Beam VB supports PAL8 video only; RGB555 is not supported.");
    ValidateGeometry(stream);
  }

  internal static void ValidateGeometry(MediaStreamInfo stream) {
    if (stream.Width <= 0 || stream.Height <= 0 || ((stream.Width | stream.Height) & 3) != 0 ||
        (long)stream.Width * stream.Height > 64 * 1024 * 1024)
      throw new NotSupportedException("Beam VB requires positive dimensions divisible by four and at most 64 Mi pixels.");
  }

  public static BeamVbVideoDecoder Create(MediaStreamInfo stream) {
    Validate(stream);
    return new(stream.Width, stream.Height);
  }

  private BeamVbVideoDecoder(int width, int height) {
    this._width = width;
    this._height = height;
    this._previous = new byte[width * height];
  }

  public bool TryDecode(CodedPacket packet, out RawImage frame) {
    var data = packet.Data.Span;
    var current = (byte[])this._previous.Clone();
    var palette = (byte[])this._palette.Clone();
    var alpha = (byte[])this._alpha.Clone();
    if (!data.IsEmpty) {
      var flags = BinaryPrimitives.ReadUInt16LittleEndian(_Take(ref data, 2));
      long displacement = 0;
      if ((flags & 1) != 0) {
        var vector = _Take(ref data, 4);
        var dy = BinaryPrimitives.ReadInt16LittleEndian(vector[2..]);
        if (Math.Abs((int)dy) > this._height)
          throw new InvalidDataException("Beam VB global vertical motion is outside the picture.");
        displacement = BinaryPrimitives.ReadInt16LittleEndian(vector) + (long)dy * this._width;
      }

      if ((flags & 8) != 0)
        this._DecodeBlocks(_Chunk(ref data), current, displacement);

      if ((flags & 16) != 0) {
        var colors = _Chunk(ref data);
        var start = _Take(ref colors, 1)[0];
        var count = (int)_Take(ref colors, 1)[0];
        if (count == 0)
          count = 256;
        if (start + count > 256)
          throw new InvalidDataException("Beam VB palette update exceeds 256 entries.");
        _Take(ref colors, count * 3).CopyTo(palette.AsSpan(start * 3));
        alpha.AsSpan(start, count).Fill(255);
      }
    }

    this._previous = current;
    this._palette = palette;
    this._alpha = alpha;
    frame = new() {
      Width = this._width, Height = this._height, Format = PixelFormat.Indexed8,
      PixelData = (byte[])current.Clone(), Palette = (byte[])palette.Clone(),
      PaletteCount = 256, AlphaTable = (byte[])alpha.Clone(),
    };
    return true;
  }

  private void _DecodeBlocks(ReadOnlySpan<byte> data, byte[] current, long displacement) {
    var code = 0;
    var block = 0;
    var width = this._width;
    for (var y = 0; y < this._height; y += 4)
      for (var x = 0; x < width; x += 4, ++block) {
        if ((block & 3) == 0)
          code = _Take(ref data, 1)[0];
        var target = y * width + x;
        var source = target + displacement;
        switch (code & 0xC0) {
          case 0:
            this._CopyBlock(current, target, source);
            break;
          case 0x40:
            var vector = _Take(ref data, 1)[0];
            if (vector == 0) {
              var literal = _Take(ref data, 16);
              for (var row = 0; row < 4; ++row)
                literal.Slice(row * 4, 4).CopyTo(current.AsSpan(target + row * width, 4));
            } else {
              var dx = ((vector & 15) ^ 8) - 8;
              var dy = ((vector >> 4) ^ 8) - 8;
              this._CopyBlock(current, target, source + dx + (long)dy * width);
            }
            break;
          case 0x80:
            var color = _Take(ref data, 1)[0];
            for (var row = 0; row < 4; ++row)
              current.AsSpan(target + row * width, 4).Fill(color);
            break;
          default:
            var patternCode = _Take(ref data, 1)[0];
            var method = patternCode >> 6;
            if (method == 3)
              throw new InvalidDataException("Beam VB pattern method 3 is invalid.");
            var pattern = _Patterns[patternCode & 63];
            var first = _Take(ref data, 1)[0];
            var second = method == 0 ? _Take(ref data, 1)[0] : first;
            for (var i = 0; i < 16; ++i) {
              var bit = (pattern & (1 << i)) != 0;
              var offset = i / 4 * width + i % 4;
              var reference = source + offset;
              current[target + offset] = method switch {
                0 => bit ? second : first,
                1 when !bit && reference >= 0 && reference < this._previous.Length => this._previous[(int)reference],
                2 when bit && reference >= 0 && reference < this._previous.Length => this._previous[(int)reference],
                _ => first,
              };
            }
            break;
        }
        code <<= 2;
      }
  }

  private void _CopyBlock(byte[] current, int target, long source) {
    for (var row = 0; row < 4; ++row) {
      var offset = source + row * this._width;
      var destination = current.AsSpan(target + row * this._width, 4);
      if (offset >= 0 && offset <= this._previous.Length - 4)
        this._previous.AsSpan((int)offset, 4).CopyTo(destination);
      else
        destination.Clear();
    }
  }

  private static ReadOnlySpan<byte> _Chunk(ref ReadOnlySpan<byte> data) {
    var size = BinaryPrimitives.ReadUInt32LittleEndian(_Take(ref data, 4));
    if (size < 4 || size - 4 > (uint)data.Length)
      throw new InvalidDataException("Beam VB chunk length is invalid.");
    return _Take(ref data, (int)(size - 4));
  }

  private static ReadOnlySpan<byte> _Take(ref ReadOnlySpan<byte> data, int size) {
    if (data.Length < size)
      throw new InvalidDataException("Truncated Beam VB packet.");
    var result = data[..size];
    data = data[size..];
    return result;
  }
}
