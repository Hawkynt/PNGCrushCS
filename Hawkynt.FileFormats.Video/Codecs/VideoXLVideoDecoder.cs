using System;
using System.Buffers.Binary;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>Decodes Miro/Pinnacle VideoXL into native eight-bit planar YUV 4:1:1.</summary>
/// <remarks>Adapted from FFmpeg xl.c, copyright (c) 2004 Konstantin Shishkov, LGPL-2.1-or-later.
/// See the adjacent third-party notice and VideoXL.md for the bitstream contract.</remarks>
public sealed class VideoXLVideoDecoder : IVideoCodecDecoder<VideoXLVideoDecoder> {

  private readonly int _width;
  private readonly int _height;
  private readonly int _pixels;

  private VideoXLVideoDecoder(MediaStreamInfo stream) {
    this._pixels = VideoXLBitstream.ValidateGeometry(stream);
    this._width = stream.Width;
    this._height = stream.Height;
  }

  public static string CodecName => "Miro VideoXL (VIXL)";

  public static bool Accepts(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    return stream.Kind == MediaStreamKind.Video && (stream.Codec.EqualsIgnoringCase(VideoXLBitstream.Tag)
      || stream.Codec.EqualsIgnoringCase(VideoXLBitstream.PinnacleTag));
  }

  public static VideoXLVideoDecoder Create(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    if (!Accepts(stream))
      throw new NotSupportedException("The stream is not VideoXL video.");
    return new(stream);
  }

  public bool TryDecode(CodedPacket packet, out RawImage frame) {
    var data = packet.Data.Span;
    if (data.Length < this._pixels)
      throw new InvalidDataException($"VideoXL packet contains {data.Length} bytes; expected at least {this._pixels}.");

    var chroma = this._pixels / 4;
    var planes = new byte[this._pixels + 2 * chroma];
    for (var row = 0; row < this._height; ++row) {
      var start = row * this._width;
      var y = 0;
      var u = 0;
      var v = 0;
      for (var x = 0; x < this._width; x += 4) {
        var offset = start + this._width - 4 - x;
        var word = VideoXLBitstream.SwapWords(BinaryPrimitives.ReadUInt32LittleEndian(data[offset..]));
        var first = x == 0;
        y = VideoXLBitstream.Reconstruct((int)(word & 31), y, first);
        planes[start + x] = (byte)(y << 1);
        y = VideoXLBitstream.Reconstruct((int)((word >> 5) & 31), y, false);
        planes[start + x + 1] = (byte)(y << 1);
        y = VideoXLBitstream.Reconstruct((int)((word >> 10) & 31), y, false);
        planes[start + x + 2] = (byte)(y << 1);
        y = VideoXLBitstream.Reconstruct((int)((word >> 16) & 31), y, false);
        planes[start + x + 3] = (byte)(y << 1);
        u = VideoXLBitstream.Reconstruct((int)((word >> 21) & 31), u, first);
        v = VideoXLBitstream.Reconstruct((int)((word >> 26) & 31), v, first);
        planes[this._pixels + (start + x) / 4] = (byte)(u << 1);
        planes[this._pixels + chroma + (start + x) / 4] = (byte)(v << 1);
      }
    }

    frame = new() {
      Width = this._width, Height = this._height, Format = PixelFormat.Yuv411P8,
      PixelData = planes, ColorInfo = RawImageColorInfo.Bt601Limited,
    };
    return true;
  }
}
