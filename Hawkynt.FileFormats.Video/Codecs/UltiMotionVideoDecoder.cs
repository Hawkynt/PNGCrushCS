using System;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>Decodes IBM UltiMotion packets to native planar YUV 4:1:0.</summary>
/// <remarks>Adapted from FFmpeg ulti.c, copyright (C) 2004 Konstantin Shishkov, LGPL-2.1-or-later.</remarks>
public sealed class UltiMotionVideoDecoder : IVideoCodecDecoder<UltiMotionVideoDecoder> {

  private static readonly CodecTag _Tag = CodecTag.FromCharacters("ULTI");
  private readonly int _width;
  private readonly int _height;
  private byte[] _picture;

  public static string CodecName => "IBM UltiMotion";

  public static bool Accepts(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    return stream.Kind == MediaStreamKind.Video && stream.Codec.EqualsIgnoringCase(_Tag);
  }

  public static UltiMotionVideoDecoder Create(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    UltiMotionTables.ValidateGeometry(stream.Width, stream.Height);
    return new(stream.Width, stream.Height);
  }

  private UltiMotionVideoDecoder(int width, int height) {
    this._width = width;
    this._height = height;
    var luma = width * height;
    this._picture = new byte[luma + luma / 8];
    this._picture.AsSpan(0, luma).Fill(16);
    this._picture.AsSpan(luma).Fill(128);
  }

  public bool TryDecode(CodedPacket packet, out RawImage frame) {
    var data = packet.Data.Span;
    var picture = (byte[])this._picture.Clone();
    if (!data.IsEmpty)
      this._Decode(data, picture);
    this._picture = picture;
    frame = new() {
      Width = this._width, Height = this._height, Format = PixelFormat.Yuv410P8,
      PixelData = (byte[])picture.Clone(),
      ColorInfo = RawImageColorInfo.Bt601Limited,
    };
    return true;
  }

  private void _Decode(ReadOnlySpan<byte> data, Span<byte> picture) {
    var block = 0;
    var columns = this._width / 8;
    var count = columns * (this._height / 8);
    var modifier = false;
    var unique = false;
    var oneShot = false;
    Span<byte> samples = stackalloc byte[16];
    Span<byte> gradient = stackalloc byte[4];
    while (block < count) {
      var opcode = _Read(ref data);
      if (opcode is >= 0x70 and <= 0x77) {
        switch (opcode) {
          case 0x70:
            var flag = _Read(ref data);
            if (flag > 1)
              throw new InvalidDataException("Invalid UltiMotion modifier.");
            modifier = flag != 0;
            break;
          case 0x71: oneShot = true; break;
          case 0x72: unique = !unique; break;
          case 0x73: return;
          case 0x74:
            var skip = _Read(ref data);
            if (skip > count - block)
              throw new InvalidDataException("UltiMotion skip exceeds the picture.");
            block += skip;
            break;
          default: throw new InvalidDataException($"Reserved UltiMotion escape {opcode:X2}.");
        }
        continue;
      }

      var separate = unique || oneShot;
      oneShot = false;
      var chroma = opcode != 0 && !separate ? _Read(ref data) : 0;
      for (var quadrant = 0; quadrant < 4; ++quadrant) {
        var mode = (opcode >> (6 - quadrant * 2)) & 3;
        if (mode == 0)
          continue;
        if (separate)
          chroma = _Read(ref data);
        switch (mode) {
          case 1:
            var value = _Read(ref data);
            var angle = (value >> 6) switch { 0 => 0, 1 => 2, 2 => 6, _ => 12 };
            gradient[0] = gradient[1] = (byte)(value & 63);
            gradient[2] = gradient[3] = (byte)Math.Min(63, gradient[0] + (angle == 0 ? 0 : 1));
            _Gradient(gradient, samples, angle);
            break;
          case 2:
            if (modifier) {
              _ReadFour(ref data, gradient);
              _Gradient(gradient, samples, 16);
            } else {
              var index = (_Read(ref data) << 8) | _Read(ref data);
              UltiMotionTables.Codebook.Slice((index & 4095) * 4, 4).CopyTo(gradient);
              _Gradient(gradient, samples, index >> 12);
            }
            break;
          case 3:
            if (modifier) {
              for (var row = 0; row < 4; ++row)
                _ReadFour(ref data, samples.Slice(row * 4, 4));
            } else {
              var a = _Read(ref data);
              var c = _Read(ref data);
              var d = _Read(ref data) & 63;
              var e = _Read(ref data) & 63;
              if ((a & 128) != 0) {
                gradient[0] = (byte)(((a & 15) << 2) | (c >> 6));
                gradient[1] = (byte)(c & 63);
                gradient[2] = (byte)d;
                gradient[3] = (byte)e;
                _Gradient(gradient, samples, (a >> 4) & 7);
              } else {
                var mask = (a << 8) | c;
                for (var i = 0; i < 16; ++i)
                  samples[i] = (byte)((mask & (0x8000 >> i)) != 0 ? e : d);
              }
            }
            break;
        }
        var x = block % columns * 8 + (quadrant >= 2 ? 4 : 0);
        var y = block / columns * 8 + (quadrant is 1 or 2 ? 4 : 0);
        this._Paint(picture, x, y, samples, chroma);
      }
      ++block;
    }
  }

  private static byte _Read(ref ReadOnlySpan<byte> data) {
    if (data.IsEmpty)
      throw new InvalidDataException("Truncated UltiMotion packet.");
    var value = data[0];
    data = data[1..];
    return value;
  }

  private static void _ReadFour(ref ReadOnlySpan<byte> data, scoped Span<byte> samples) {
    var packed = (_Read(ref data) << 16) | (_Read(ref data) << 8) | _Read(ref data);
    for (var i = 0; i < 4; ++i)
      samples[i] = (byte)((packed >> (18 - i * 6)) & 63);
  }

  private static void _Gradient(ReadOnlySpan<byte> values, Span<byte> samples, int angle) {
    // Each digit selects one of the four luma values. Angles 8..15 reverse the selection.
    var pattern = (angle & 7) switch {
      0 => "0123012301230123",
      1 => "1233012301230012",
      2 => "1233122301120012",
      3 => "2333122301120001",
      4 => "3333222211110000",
      5 => "3332322121101000",
      6 => "3322321122101100",
      _ => "3321321032102100",
    };
    if (angle == 16)
      pattern = "0011001122332233";
    for (var i = 0; i < 16; ++i) {
      var index = pattern[i] - '0';
      samples[i] = values[(angle & 8) != 0 ? 3 - index : index];
    }
  }

  private void _Paint(Span<byte> picture, int x, int y, ReadOnlySpan<byte> samples, int chroma) {
    for (var i = 0; i < 16; ++i)
      picture[(y + i / 4) * this._width + x + i % 4] = UltiMotionTables.Luma[samples[i]];
    var luma = this._width * this._height;
    var offset = y / 4 * (this._width / 4) + x / 4;
    picture[luma + offset] = UltiMotionTables.Chroma[chroma >> 4];
    picture[luma + luma / 16 + offset] = UltiMotionTables.Chroma[chroma & 15];
  }
}
