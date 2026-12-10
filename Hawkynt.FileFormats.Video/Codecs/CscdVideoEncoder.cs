using System;
using System.IO;
using System.IO.Compression;
using FileFormat.Codecs.Cscd;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>Selects the packet compression method written by <see cref="CscdVideoEncoder"/>.</summary>
public enum CscdCompressionMode {

  /// <summary>Compresses each frame or additive delta with zlib (method 1).</summary>
  Zlib = 0,

  /// <summary>Compresses each frame or additive delta with LZO1X (method 0).</summary>
  Lzo = 1,
}

/// <summary>Encodes CamStudio Screen Codec (<c>CSCD</c>) in both zlib and LZO1X compression modes.</summary>
/// <remarks>
/// Inverse of <see cref="CscdVideoDecoder"/> and verified frame-for-frame against FFmpeg's
/// LGPL-2.1-or-later <c>libavcodec/cscd.c</c> decoder.
/// <para/>
/// Each packet opens with a two-byte header: bit 0 of byte 0 selects key frame (<c>1</c>) versus
/// additive modulo-256 delta (<c>0</c>), bits 1..7 select compression (<c>0</c> = LZO1X, non-zero =
/// zlib), and byte 1 is reserved (<c>0</c>). Rows are stored bottom-up and padded to a four-byte
/// Windows bitmap stride.
/// <para/>
/// 16-bit (RGB555), 24-bit (BGR24), and 32-bit (BGRA32) depths are supported. 8-bit palettised
/// streams are refused by name, matching the format and FFmpeg's decoder. When
/// <see cref="MediaStreamInfo.BitsPerPixel"/> is unset (<c>0</c>), 24-bit BGR24 is used.
/// </remarks>
[VerifiedBy(ConformanceOracle.FFmpeg)]
public sealed class CscdVideoEncoder : IVideoCodecEncoder<CscdVideoEncoder> {

  private const int _KEY_FRAME_INTERVAL = 120;

  private static readonly CodecTag _Tag = CodecTag.FromCharacters("CSCD");

  private readonly MediaStreamInfo _stream;
  private readonly int _width;
  private readonly int _height;
  private readonly int _bytesPerPixel;
  private readonly int _stride;
  private readonly CscdCompressionMode _mode;
  private readonly byte[] _previous;
  private bool _hasReference;
  private int _framesSinceKeyFrame;

  private CscdVideoEncoder(MediaStreamInfo stream, int bytesPerPixel, CscdCompressionMode mode) {
    this._width = stream.Width;
    this._height = stream.Height;
    this._bytesPerPixel = bytesPerPixel;
    this._stride = checked((stream.Width * bytesPerPixel + 3) / 4 * 4);
    this._mode = mode;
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
      BitsPerPixel = bytesPerPixel * 8,
      Language = stream.Language,
      Name = stream.Name,
    };
  }

  public static string CodecName => "CamStudio Screen Codec";

  public static CodecTag Codec => _Tag;

  public static CscdVideoEncoder Create(MediaStreamInfo stream) => Create(stream, CscdCompressionMode.Zlib);

  /// <summary>Creates a CSCD encoder using the requested <see cref="CscdCompressionMode"/>.</summary>
  public static CscdVideoEncoder Create(MediaStreamInfo stream, CscdCompressionMode mode) {
    ArgumentNullException.ThrowIfNull(stream);
    if (stream.Kind != MediaStreamKind.Video)
      throw new NotSupportedException("CamStudio Screen Codec can only encode a video stream.");
    if (!Enum.IsDefined(mode))
      throw new ArgumentOutOfRangeException(nameof(mode), mode, "Unknown CSCD compression mode.");
    if (stream.Width <= 0 || stream.Height <= 0)
      throw new InvalidDataException(
        $"CSCD stream {stream.Index} states a picture of {stream.Width}x{stream.Height}, which has no pixels.");

    var bytesPerPixel = stream.BitsPerPixel switch {
      0 or 24 => 3,
      16 => 2,
      32 => 4,
      8 => throw new NotSupportedException(
        $"CSCD stream {stream.Index} states 8 bits a pixel. CSCD has no palettised mode."),
      _ => throw new NotSupportedException(
        $"CSCD stream {stream.Index} states {stream.BitsPerPixel} bits a pixel; defined layouts are 16, 24 and 32."),
    };

    var stride = ((long)stream.Width * bytesPerPixel + 3) / 4 * 4;
    if (stride * stream.Height > int.MaxValue)
      throw new InvalidDataException($"CSCD stream {stream.Index}'s frame is too large to hold in memory.");

    return new(stream, bytesPerPixel, mode);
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

    var method = this._mode == CscdCompressionMode.Lzo ? 0 : 1;
    var headerByte = (byte)((method << 1) | (isKeyFrame ? 1 : 0));

    byte[] payload;
    if (this._mode == CscdCompressionMode.Lzo) {
      var compressed = Lzo1x.Compress(uncompressed);
      payload = new byte[2 + compressed.Length];
      payload[0] = headerByte;
      payload[1] = 0;
      compressed.CopyTo(payload, 2);
    } else {
      using var output = new MemoryStream();
      output.WriteByte(headerByte);
      output.WriteByte(0);
      using (var zlib = new ZLibStream(output, CompressionLevel.Optimal, leaveOpen: true))
        zlib.Write(uncompressed);
      payload = output.ToArray();
    }

    packet = new(
      this._stream.Index,
      payload,
      PresentationTimestamp: presentationTimestamp,
      DecodeTimestamp: presentationTimestamp,
      Duration: 1,
      IsKeyFrame: isKeyFrame);
    return true;
  }

  public MediaStreamInfo DescribeStream() => this._stream;

  private byte[] _PackBottomUp(RawImage frame) {
    var result = new byte[checked(this._stride * this._height)];
    var rowBytes = this._width * this._bytesPerPixel;

    switch (this._bytesPerPixel) {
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
        for (var y = 0; y < this._height; ++y)
          Buffer.BlockCopy(src, y * rowBytes, result, (this._height - 1 - y) * this._stride, rowBytes);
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
