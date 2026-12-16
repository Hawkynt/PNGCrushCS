using System;
using System.Buffers.Binary;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>Decodes the eight Amuse Graphics Movie FourCCs.</summary>
/// <remarks>Converted from FFmpeg's agm.c (Paul B Mahol, LGPL-2.1-or-later); see Agm/SPEC.md.</remarks>
public sealed class AgmVideoDecoder : IVideoCodecDecoder<AgmVideoDecoder> {
  private readonly int _variant;
  private readonly int _width;
  private readonly int _height;
  private byte[]? _previous;
  private AgmDctPicture? _previousDct;

  public static string CodecName => "Amuse Graphics Movie (AGM0-AGM7)";

  private static int _Variant(CodecTag tag) {
    for (var i = 0; i < 8; ++i)
      if (tag.EqualsIgnoringCase(CodecTag.FromCharacters($"AGM{i}")))
        return i;
    return -1;
  }

  public static bool Accepts(MediaStreamInfo stream) => stream.Kind == MediaStreamKind.Video && _Variant(stream.Codec) >= 0;

  public static AgmVideoDecoder Create(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    if (!Accepts(stream))
      throw new NotSupportedException($"Not an AGM stream: {stream.Codec}.");
    var variant = _Variant(stream.Codec);
    _ValidateSize(stream.Width, stream.Height);
    if (variant == 5 && ((stream.Width | stream.Height) & 1) != 0)
      throw new NotSupportedException("AGM5 requires even picture dimensions.");
    return new(variant, stream.Width, stream.Height);
  }

  internal static void _ValidateSize(int width, int height) {
    // Limit both visible and coded geometry before allocation, including malicious tiny visible frames.
    if (width <= 0 || height <= 0 || (long)width * height > 64L * 1024 * 1024)
      throw new InvalidDataException($"Invalid or excessive AGM dimensions {width}x{height}.");
  }

  private AgmVideoDecoder(int variant, int width, int height) {
    this._variant = variant;
    this._width = width;
    this._height = height;
  }

  public bool TryDecode(CodedPacket packet, out RawImage frame) {
    frame = default!;
    var data = packet.Data.Span;
    if (data.IsEmpty)
      return false;
    if (data.Length < 8 || (BinaryPrimitives.ReadUInt32LittleEndian(data[4..]) & 0x1FFFFFFFu) > data.Length - 8)
      throw new InvalidDataException("Truncated AGM packet header or payload.");

    var compressed = BinaryPrimitives.ReadUInt32LittleEndian(data) != 0;
    data = data[8..];
    if (compressed) {
      if (this._variant is 0 or 1)
        throw new NotSupportedException($"AGM{this._variant} legacy Huffman wrapper is undocumented and unsupported by FFmpeg.");
      data = AgmEntropy.Expand(data, checked(this._width * this._height * 9 + 10000));
    }

    if (this._variant is 4 or 5) {
      if (!compressed) {
        if (data.Length < 4)
          throw new InvalidDataException("Truncated AGM raw header.");
        data = data[4..];
      }
      var rgb = this._variant == 4;
      var length = this._width * this._height * (rgb ? 3 : 1) + (rgb ? 0 : this._width * this._height / 2);
      byte[] current;
      if (packet.IsKeyFrame) {
        if (data.Length < length)
          throw new InvalidDataException("Truncated AGM raw intra picture.");
        current = new byte[length];
        Span<byte> predictors = stackalloc byte[6];
        predictors.Clear();
        var channels = rgb ? 3 : 6;
        for (var i = 0; i < length; ++i) {
          var channel = i % channels;
          predictors[channel] = unchecked((byte)(predictors[channel] + data[i]));
          current[this._RawPosition(i, rgb)] = predictors[channel];
        }
      } else {
        if (this._previous == null)
          throw new InvalidDataException("AGM inter picture has no reference.");
        current = (byte[])this._previous.Clone();
        var position = 0;
        while (!data.IsEmpty && position < length) {
          if (data.Length < 4)
            throw new InvalidDataException("Truncated AGM delta group.");
          var count = 1;
          if (data[3] == 0x77) {
            count = data[0] | data[1] << 8 | data[2] << 16;
            data = data[4..];
            if (data.Length < 4)
              throw new InvalidDataException("Truncated AGM delta run.");
          }
          for (var repeat = 0; repeat < count && position < length; ++repeat)
            for (var i = 0; i < 4 && position < length; ++i) {
              var target = this._RawPosition(position++, rgb);
              current[target] = unchecked((byte)(current[target] + data[i]));
            }
          data = data[4..];
        }
      }
      this._previous = current;
      frame = new() { Width = this._width, Height = this._height, Format = rgb ? PixelFormat.Bgr24 : PixelFormat.Yuv420P8, PixelData = (byte[])current.Clone() };
    } else {
      var picture = AgmDctPicture.Decode(data, this._width, this._height, this._variant is 3 or 7, packet.IsKeyFrame, this._previousDct);
      frame = picture.Crop(this._width, this._height);
      this._previousDct = picture;
    }
    return true;
  }

  private int _RawPosition(int position, bool rgb) {
    if (rgb) {
      var stride = this._width * 3;
      return (this._height - 1 - position / stride) * stride + position % stride;
    }
    var chromaWidth = this._width / 2;
    var group = position / 6;
    var x = group % chromaWidth;
    var y = this._height / 2 - 1 - group / chromaWidth;
    var luma = this._width * this._height;
    return (position % 6) switch {
      0 => (2 * y + 1) * this._width + 2 * x,
      1 => (2 * y + 1) * this._width + 2 * x + 1,
      2 => 2 * y * this._width + 2 * x,
      3 => 2 * y * this._width + 2 * x + 1,
      4 => luma + y * chromaWidth + x,
      _ => luma + luma / 4 + y * chromaWidth + x,
    };
  }
}
