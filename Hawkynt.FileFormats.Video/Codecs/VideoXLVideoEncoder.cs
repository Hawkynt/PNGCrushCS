using System;
using System.Buffers.Binary;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>Encodes independently decodable, lossy VideoXL pictures using reconstructed-sample prediction.</summary>
/// <remarks>FFmpeg has no encoder. This writer inverts the documented decoding process.
/// Native YUV 4:1:1 samples differ by at most 35; other source formats also incur conversion loss.
/// External verification is pending the native-plane oracle test.</remarks>
[VerifiedBy()]
public sealed class VideoXLVideoEncoder : IVideoCodecEncoder<VideoXLVideoEncoder> {

  private static readonly byte[] _Codes = _BuildCodes();
  private readonly MediaStreamInfo _stream;
  private readonly int _pixels;

  private VideoXLVideoEncoder(MediaStreamInfo stream) {
    this._pixels = VideoXLBitstream.ValidateGeometry(stream);
    this._stream = new() {
      Index = stream.Index, Kind = MediaStreamKind.Video, Codec = Codec, Handler = Codec,
      TimeBase = stream.TimeBase, FrameRate = stream.FrameRate, DeclaredFrameCount = stream.DeclaredFrameCount,
      Width = stream.Width, Height = stream.Height, BitsPerPixel = 8,
      Language = stream.Language, Name = stream.Name,
    };
  }

  public static string CodecName => VideoXLVideoDecoder.CodecName;
  public static CodecTag Codec => VideoXLBitstream.Tag;

  public static VideoXLVideoEncoder Create(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    if (stream.Kind != MediaStreamKind.Video)
      throw new NotSupportedException("VideoXL only encodes video streams.");
    return new(stream);
  }

  public MediaStreamInfo DescribeStream() => this._stream;

  public bool TryEncode(RawImage frame, long? presentationTimestamp, out CodedPacket packet) {
    ArgumentNullException.ThrowIfNull(frame);
    var width = this._stream.Width;
    var height = this._stream.Height;
    if (frame.Width != width || frame.Height != height || !frame.HasEnoughPixelData)
      throw new InvalidDataException("VideoXL source geometry or pixel data does not match the stream.");

    var (luma, cb, cr) = Yuv411Planes.FromImage(frame);
    var data = new byte[this._pixels];
    for (var row = 0; row < height; ++row) {
      var start = row * width;
      var y = 0;
      var u = 0;
      var v = 0;
      for (var x = 0; x < width; x += 4) {
        var index = start + x;
        var first = x == 0;
        var word = _Code(luma[index], ref y, first)
          | (_Code(luma[index + 1], ref y, false) << 5)
          | (_Code(luma[index + 2], ref y, false) << 10)
          | (_Code(luma[index + 3], ref y, false) << 16)
          | (_Code(cb[index / 4], ref u, first) << 21)
          | (_Code(cr[index / 4], ref v, first) << 26);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(start + width - 4 - x), VideoXLBitstream.SwapWords(word));
      }
    }

    packet = new(this._stream.Index, data, PresentationTimestamp: presentationTimestamp,
      DecodeTimestamp: presentationTimestamp, Duration: 1, IsKeyFrame: true);
    return true;
  }

  private static uint _Code(byte target, ref int previous, bool seed) {
    var index = seed ? Math.Min(31, (target + 3) / 8) : _Codes[previous * 256 + target];
    previous = VideoXLBitstream.Reconstruct(index, previous, seed);
    return (uint)index;
  }

  /// <summary>Nearest reconstructed value in the eight-bit linear domain, with lowest-index ties.</summary>
  private static byte[] _BuildCodes() {
    var result = new byte[128 * 256];
    for (var previous = 0; previous < 128; ++previous)
      for (var target = 0; target < 256; ++target) {
        var bestError = int.MaxValue;
        for (var index = 0; index < 32; ++index) {
          var error = Math.Abs(target - 2 * VideoXLBitstream.Reconstruct(index, previous, false));
          if (error >= bestError)
            continue;
          bestError = error;
          result[previous * 256 + target] = (byte)index;
        }
      }

    return result;
  }
}
