using System;
using System.IO;
using System.IO.Compression;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>Encodes Screenpresso SPV1 screen-capture video (<c>SPV1</c>).</summary>
/// <remarks>
/// Inverse of <see cref="ScreenpressoVideoDecoder"/> and verified frame-for-frame against FFmpeg's
/// LGPL-2.1-or-later <c>libavcodec/screenpresso.c</c> decoder.
/// <para/>
/// Each packet opens with a two-byte header: bit 0 of byte 0 selects a key frame (<c>1</c>) versus
/// an additive modulo-256 delta (<c>0</c>), and bits 2..3 of byte 1 carry <c>componentSize - 1</c>
/// for 16-bit (RGB555), 24-bit (BGR24) or 32-bit (BGR0) native pixels. Rows are stored bottom-up and
/// padded to a four-byte stride before zlib compression.
/// <para/>
/// When <see cref="MediaStreamInfo.BitsPerPixel"/> is unset (<c>0</c>), 24-bit BGR24 is selected so
/// eight-bit colour inputs round-trip losslessly (dropping any alpha channel). Explicit 16-bit and
/// 32-bit streams are also supported. A key frame is emitted on the first frame and every 120 frames.
/// </remarks>
[VerifiedBy(ConformanceOracle.FFmpeg)]
public sealed class ScreenpressoVideoEncoder : IVideoCodecEncoder<ScreenpressoVideoEncoder> {

  private const int _KEY_FRAME_INTERVAL = 120;

  private static readonly CodecTag _Tag = CodecTag.FromCharacters("SPV1");

  private readonly MediaStreamInfo _stream;
  private readonly int _width;
  private readonly int _height;
  private readonly int _componentSize;
  private readonly int _stride;
  private readonly byte[] _previous;
  private bool _hasReference;
  private int _framesSinceKeyFrame;

  private ScreenpressoVideoEncoder(MediaStreamInfo stream, int componentSize) {
    this._width = stream.Width;
    this._height = stream.Height;
    this._componentSize = componentSize;
    this._stride = checked((stream.Width * componentSize + 3) & ~3);
    this._previous = new byte[checked(this._stride * stream.Height)];
    this._stream = new() {
      Index = stream.Index,
      Kind = MediaStreamKind.Video,
      Codec = _Tag,
      Handler = _Tag,
      TimeBase = stream.TimeBase,
      FrameRate = stream.FrameRate,
      DeclaredFrameCount = stream.DeclaredFrameCount,
      Width = stream.Width,
      Height = stream.Height,
      BitsPerPixel = componentSize * 8,
      Language = stream.Language,
      Name = stream.Name,
    };
  }

  public static string CodecName => "Screenpresso";

  public static CodecTag Codec => _Tag;

  public static ScreenpressoVideoEncoder Create(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    if (stream.Kind != MediaStreamKind.Video)
      throw new NotSupportedException("Screenpresso can only encode a video stream.");
    if (stream.Width <= 0 || stream.Height <= 0)
      throw new InvalidDataException(
        $"Screenpresso stream {stream.Index} states a picture of {stream.Width}x{stream.Height}, which has no pixels.");

    var componentSize = stream.BitsPerPixel switch {
      0 or 24 => 3,
      16 => 2,
      32 => 4,
      _ => throw new NotSupportedException(
        $"Screenpresso stream {stream.Index} states {stream.BitsPerPixel} bits per pixel; defined layouts are 16, 24 and 32."),
    };

    var stride = ((long)stream.Width * componentSize + 3) & ~3L;
    if (stride * stream.Height > int.MaxValue)
      throw new InvalidDataException($"Screenpresso stream {stream.Index}'s frame is too large to hold in memory.");

    return new(stream, componentSize);
  }

  public bool TryEncode(RawImage frame, long? presentationTimestamp, out CodedPacket packet) {
    var current = this._PackBottomUp(frame);
    var isKeyFrame = !this._hasReference || this._framesSinceKeyFrame >= _KEY_FRAME_INTERVAL;

    byte[] uncompressed;
    if (isKeyFrame) {
      uncompressed = current;
      this._framesSinceKeyFrame = 1;
    } else {
      uncompressed = new byte[current.Length];
      for (var i = 0; i < current.Length; ++i)
        uncompressed[i] = unchecked((byte)(current[i] - this._previous[i]));
      ++this._framesSinceKeyFrame;
    }

    current.CopyTo(this._previous, 0);
    this._hasReference = true;

    using var output = new MemoryStream();
    output.WriteByte(isKeyFrame ? (byte)0x01 : (byte)0x00);
    output.WriteByte((byte)((this._componentSize - 1) << 2));
    using (var zlib = new ZLibStream(output, CompressionLevel.Optimal, leaveOpen: true))
      zlib.Write(uncompressed);

    packet = new(
      this._stream.Index,
      output.ToArray(),
      PresentationTimestamp: presentationTimestamp,
      DecodeTimestamp: presentationTimestamp,
      Duration: 1,
      IsKeyFrame: isKeyFrame);
    return true;
  }

  public MediaStreamInfo DescribeStream() => this._stream;

  private byte[] _PackBottomUp(RawImage frame) {
    var result = new byte[checked(this._stride * this._height)];
    var rowBytes = this._width * this._componentSize;

    switch (this._componentSize) {
      case 3: {
        var prepared = LosslessEncoderInput.Prepare(frame, PixelFormat.Bgr24, this._width, this._height, CodecName);
        var src = prepared.PixelData;
        for (var y = 0; y < this._height; ++y)
          Buffer.BlockCopy(src, y * rowBytes, result, (this._height - 1 - y) * this._stride, rowBytes);
        return result;
      }
      case 4: {
        var prepared = LosslessEncoderInput.Prepare(frame, PixelFormat.Bgra32, this._width, this._height, CodecName);
        var src = prepared.PixelData;
        for (var y = 0; y < this._height; ++y) {
          var dstRow = (this._height - 1 - y) * this._stride;
          var srcRow = y * rowBytes;
          for (var x = 0; x < this._width; ++x) {
            result[dstRow + x * 4] = src[srcRow + x * 4];
            result[dstRow + x * 4 + 1] = src[srcRow + x * 4 + 1];
            result[dstRow + x * 4 + 2] = src[srcRow + x * 4 + 2];
            result[dstRow + x * 4 + 3] = 0;
          }
        }
        return result;
      }
      case 2: {
        var prepared = LosslessEncoderInput.Prepare(frame, PixelFormat.Rgb24, this._width, this._height, CodecName);
        var src = prepared.PixelData;
        for (var y = 0; y < this._height; ++y) {
          var dstRow = (this._height - 1 - y) * this._stride;
          var srcRow = y * this._width * 3;
          for (var x = 0; x < this._width; ++x) {
            var r = src[srcRow + x * 3] >> 3;
            var g = src[srcRow + x * 3 + 1] >> 3;
            var b = src[srcRow + x * 3 + 2] >> 3;
            var packed = (r << 10) | (g << 5) | b;
            result[dstRow + x * 2] = (byte)packed;
            result[dstRow + x * 2 + 1] = (byte)(packed >> 8);
          }
        }
        return result;
      }
      default:
        throw new InvalidOperationException();
    }
  }
}
