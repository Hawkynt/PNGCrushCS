using System;
using System.Buffers.Binary;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>Decodes Silicon Graphics MVC2 4x4 blocks into BGRA32 pictures.</summary>
/// <remarks>
/// Adapted from FFmpeg libavcodec/mvcdec.c, copyright (c) 2012 Peter Ross,
/// licensed LGPL-2.1-or-later; see THIRD-PARTY-NOTICE.Mvc2.txt.
/// The nonzero bitmap feature is refused, as in FFmpeg. Each packet is independent.
/// </remarks>
public sealed class Mvc2VideoDecoder : IVideoCodecDecoder<Mvc2VideoDecoder> {

  private static readonly CodecTag _Tag = CodecTag.FromCharacters("mvc2");
  private readonly int _width;
  private readonly int _height;
  private readonly bool _bottomUp;

  private Mvc2VideoDecoder(int width, int height, bool bottomUp) {
    this._width = width;
    this._height = height;
    this._bottomUp = bottomUp;
  }

  public static string CodecName => "Silicon Graphics Motion Video Compressor 2";

  public static bool Accepts(MediaStreamInfo stream) =>
    stream.Kind == MediaStreamKind.Video && stream.Codec.EqualsIgnoringCase(_Tag);

  public static Mvc2VideoDecoder Create(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    if (!Accepts(stream))
      throw new NotSupportedException("MVC2 requires an mvc2 video stream.");
    var width = stream.Width & ~3;
    var height = stream.Height & ~3;
    if (width <= 0 || height <= 0 || stream.Width > ushort.MaxValue || stream.Height > ushort.MaxValue
        || (long)width * height * 4 > int.MaxValue)
      throw new NotSupportedException($"MVC2 cannot represent a {stream.Width}x{stream.Height} picture.");

    // FFmpeg's mv demuxer stores the marker with its terminator (av_strdup, nine bytes); this
    // package's SGI Movie container and raw codec use the eight bytes without it. Both mean the same.
    var marker = stream.CodecPrivateData.Span;
    return new(width, height, marker.EndsWith("BottomUp\0"u8) || marker.EndsWith("BottomUp"u8));
  }

  /// <summary>Decodes a complete intra picture; an empty packet supplies no picture.</summary>
  public bool TryDecode(CodedPacket packet, out RawImage frame) {
    var data = packet.Data.Span;
    if (data.IsEmpty) {
      frame = null!;
      return false;
    }

    _Require(data, 6);
    if ((BinaryPrimitives.ReadUInt16BigEndian(data) & ~3) != this._width
        || (BinaryPrimitives.ReadUInt16BigEndian(data[2..]) & ~3) != this._height)
      throw new InvalidDataException("MVC2 packet dimensions disagree with the stream.");
    if (data[4] != 0)
      throw new NotSupportedException("MVC2 bitmap feature is not documented or implemented by the reference decoder.");

    var count = data[5];
    data = data[6..];
    _Require(data, count * 3);
    Span<uint> palette = stackalloc uint[128];
    palette.Clear();
    for (var i = 0; i < Math.Min((int)count, 128); ++i)
      palette[i] = _Colour(data[i * 3], data[i * 3 + 1], data[i * 3 + 2]);
    data = data[(count * 3)..];

    // Every block needs at least one byte, even in the shortest solid-grey form.
    _Require(data, this._width / 4 * (this._height / 4));
    var pixels = new byte[this._width * this._height * 4];
    Span<uint> colours = stackalloc uint[8];
    for (var y = 0; y < this._height; y += 4)
      for (var x = 0; x < this._width; x += 4) {
        _Require(data, 1);
        var first = data[0];
        data = data[1..];
        var mask = 0;
        if ((first & 0x80) != 0) {
          var component = (byte)(((first & 63) << 2) | ((first & 63) >> 4));
          if ((first & 0x40) != 0)
            colours.Fill(_Colour(component, component, component));
          else {
            _Require(data, 2);
            colours.Fill(_Colour(data[1], data[0], component));
            data = data[2..];
          }
        } else {
          _Require(data, 1);
          var second = data[0];
          data = data[1..];
          if ((second & 0x80) != 0) {
            colours.Fill(palette[first]);
            if (first != (second & 127)) {
              for (var q = 0; q < 4; ++q)
                colours[q * 2 + 1] = palette[second & 127];
              _Require(data, 2);
              mask = BinaryPrimitives.ReadUInt16LittleEndian(data);
              data = data[2..];
            }
          } else {
            _Require(data, 8);
            colours[0] = palette[first];
            colours[1] = palette[second];
            for (var i = 0; i < 6; ++i)
              colours[i + 2] = palette[data[i] & 127];
            mask = BinaryPrimitives.ReadUInt16LittleEndian(data[6..]);
            data = data[8..];
          }
        }

        for (var row = 0; row < 4; ++row) {
          var targetY = this._bottomUp ? this._height - 1 - y - row : y + row;
          var target = pixels.AsSpan((targetY * this._width + x) * 4, 16);
          for (var col = 0; col < 4; ++col) {
            var pair = ((row / 2) * 2 + col / 2) * 2;
            var index = pair + ((mask >> (row * 4 + col)) & 1);
            BinaryPrimitives.WriteUInt32LittleEndian(target[(col * 4)..], colours[index]);
          }
        }
      }

    frame = new() { Width = this._width, Height = this._height, Format = PixelFormat.Bgra32, PixelData = pixels };
    return true;
  }

  private static uint _Colour(byte red, byte green, byte blue) =>
    0xFF000000u | ((uint)red << 16) | ((uint)green << 8) | blue;

  private static void _Require(ReadOnlySpan<byte> data, int bytes) {
    if (data.Length < bytes)
      throw new InvalidDataException("Truncated MVC2 frame.");
  }
}
