using System;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>Writes C93 literal blocks and an exact RGB palette for every frame.</summary>
public sealed class C93VideoEncoder : IVideoCodecEncoder<C93VideoEncoder> {
  private readonly MediaStreamInfo _stream;
  private bool _written;

  private C93VideoEncoder(MediaStreamInfo stream) => this._stream = new() {
    Index = stream.Index, Kind = MediaStreamKind.Video, Codec = Codec, Handler = Codec,
    CodecId = "c93", Width = C93VideoDecoder.Width, Height = C93VideoDecoder.Height,
    BitsPerPixel = 8, FrameRate = new(25, 2), TimeBase = new(2, 25),
    DeclaredFrameCount = stream.DeclaredFrameCount,
  };

  public static string CodecName => C93VideoDecoder.CodecName;
  public static CodecTag Codec => C93VideoDecoder.Tag;
  public static C93VideoEncoder Create(MediaStreamInfo stream) {
    C93VideoDecoder.Validate(stream);
    return new(stream);
  }
  public MediaStreamInfo DescribeStream() => this._stream;

  public bool TryEncode(RawImage frame, long? presentationTimestamp, out CodedPacket packet) {
    const int width = C93VideoDecoder.Width, height = C93VideoDecoder.Height;
    var picture = LosslessEncoderInput.Prepare(frame, PixelFormat.Rgb24, width, height, CodecName);
    var rgb = picture.PixelData;
    var indices = new byte[width * height];
    var palette = new byte[768];
    var colors = new Dictionary<int, byte>(256);
    for (var i = 0; i < indices.Length; ++i) {
      var at = i * 3;
      var key = rgb[at] << 16 | rgb[at + 1] << 8 | rgb[at + 2];
      if (!colors.TryGetValue(key, out var index)) {
        if (colors.Count == 256)
          throw new NotSupportedException("C93 PAL8 cannot represent more than 256 distinct RGB colors per picture losslessly.");
        index = (byte)colors.Count;
        colors.Add(key, index);
        rgb.AsSpan(at, 3).CopyTo(palette.AsSpan(index * 3, 3));
      }
      indices[i] = index;
    }

    var data = new byte[1 + 480 + indices.Length + palette.Length];
    data[0] = (byte)(this._written ? 1 : 3);
    var pos = 1;
    for (var block = 0; block < 960; ++block) {
      if ((block & 1) == 0)
        data[pos++] = 0xFF;
      var x = block % 40 * 8;
      var y = block / 40 * 8;
      for (var row = 0; row < 8; ++row) {
        indices.AsSpan((y + row) * width + x, 8).CopyTo(data.AsSpan(pos, 8));
        pos += 8;
      }
    }
    palette.CopyTo(data, pos);
    this._written = true;
    packet = new(this._stream.Index, data, presentationTimestamp, presentationTimestamp, IsKeyFrame: true);
    return true;
  }
}
