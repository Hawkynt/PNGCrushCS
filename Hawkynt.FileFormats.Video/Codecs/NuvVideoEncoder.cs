using System;
using System.Buffers.Binary;
using System.IO;
using FileFormat.Codecs.Cscd;
using FileFormat.Codecs.Nuv;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>Writes independent NuppelVideo RTJPEG or raw YUV420 frames, optionally LZO-compressed.</summary>
/// <remarks>External decoding is covered by a proposed oracle test; no verified oracle is claimed yet.</remarks>
public enum NuvCompression {
  Auto,
  Raw,
  RtJpeg,
  LzoRtJpeg,
  LzoRaw,
}

/// <summary>Encodes native RTJPEG video packets.</summary>
public sealed class NuvVideoEncoder : IVideoCodecEncoder<NuvVideoEncoder> {
  private readonly MediaStreamInfo _stream;
  /// <summary>Auto chooses the shortest representation; explicit modes are useful for interoperability.</summary>
  public NuvCompression Compression { get; set; }
  public static string CodecName => NuvVideoDecoder.CodecName;
  public static CodecTag Codec => NuvVideoDecoder.Tag;

  public static NuvVideoEncoder Create(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    if (stream.Kind != MediaStreamKind.Video)
      throw new NotSupportedException("NUV encodes video only.");
    var (width, height) = NuvVideoDecoder.Geometry(stream.Width, stream.Height);
    if (width != stream.Width || height != stream.Height)
      throw new NotSupportedException("NUV encoder requires even dimensions; pad odd input explicitly.");
    return new(stream);
  }

  private NuvVideoEncoder(MediaStreamInfo stream) {
    this._stream = new() {
      Index = stream.Index, Kind = MediaStreamKind.Video, Codec = Codec, CodecId = "nuv",
      Width = stream.Width, Height = stream.Height, BitsPerPixel = 12,
      TimeBase = stream.TimeBase, FrameRate = stream.FrameRate,
      DeclaredFrameCount = stream.DeclaredFrameCount, CodecPrivateData = RtJpeg.FixedQuantizers(),
    };
  }

  public MediaStreamInfo DescribeStream() => this._stream;

  public bool TryEncode(RawImage frame, long? presentationTimestamp, out CodedPacket packet) {
    ArgumentNullException.ThrowIfNull(frame);
    var width = this._stream.Width;
    var height = this._stream.Height;
    if (frame.Width != width || frame.Height != height)
      throw new InvalidDataException("NUV encoder requires constant geometry.");
    var pixels = RawYuvPlanes.Subsampled(frame, PixelFormat.Yuv420P8, width / 2, height / 2);
    var best = pixels;
    var mode = (byte)'0';
    var blockAligned = (width & 15) == 0 && (height & 15) == 0;
    if (this.Compression is NuvCompression.RtJpeg or NuvCompression.LzoRtJpeg) {
      if (!blockAligned)
        throw new NotSupportedException("RTJPEG encoding requires complete 16x16 macroblocks; use raw or LZO-raw for edge pixels.");
      best = RtJpeg.Encode(pixels, width, height);
      mode = (byte)'1';
      if (this.Compression == NuvCompression.LzoRtJpeg) {
        if (best.Length > pixels.Length + 12)
          throw new NotSupportedException("LZO RTJPEG exceeds the reference decoder's decompression bound.");
        best = Lzo1x.Compress(best);
        mode = (byte)'2';
      }
    } else if (this.Compression is NuvCompression.Auto or NuvCompression.LzoRaw) {
      var compressed = Lzo1x.Compress(pixels);
      if (this.Compression == NuvCompression.LzoRaw || compressed.Length < best.Length) {
        best = compressed;
        mode = (byte)'3';
      }
      if (this.Compression == NuvCompression.Auto && blockAligned) {
        var coded = RtJpeg.Encode(pixels, width, height);
        if (coded.Length < best.Length) {
          best = coded;
          mode = (byte)'1';
        }
        if (coded.Length <= pixels.Length) {
          var packed = Lzo1x.Compress(coded);
          if (packed.Length < best.Length) {
            best = packed;
            mode = (byte)'2';
          }
        }
      }
    } else if (this.Compression != NuvCompression.Raw)
      throw new NotSupportedException($"Unknown NUV compression {this.Compression}.");
    if (best.Length > 0xFFFFFF)
      throw new NotSupportedException("NUV packet exceeds the 24-bit payload size.");
    var bytes = new byte[12 + best.Length];
    bytes[0] = (byte)'V';
    bytes[1] = mode;
    BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(8), best.Length);
    best.CopyTo(bytes, 12);
    packet = new(this._stream.Index, bytes, presentationTimestamp, presentationTimestamp, IsKeyFrame: true);
    return true;
  }
}
