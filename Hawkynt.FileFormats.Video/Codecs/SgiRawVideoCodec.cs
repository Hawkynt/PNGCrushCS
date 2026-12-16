using System;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>Uncompressed packed ARGB and ABGR video as carried by SGI Movie.</summary>
[VerifiedBy(ConformanceOracle.FFmpeg)]
public sealed class SgiRawVideoCodec : IVideoCodecDecoder<SgiRawVideoCodec>, IVideoCodecEncoder<SgiRawVideoCodec> {
  private static readonly CodecTag _Argb = CodecTag.FromCharacters("ARGB");
  private static readonly CodecTag _Abgr = CodecTag.FromCharacters("ABGR");
  private readonly MediaStreamInfo _stream;
  private readonly bool _argb;
  private readonly bool _bottomUp;
  private readonly int _stride;
  private readonly int _size;

  private SgiRawVideoCodec(MediaStreamInfo stream) {
    if (!Accepts(stream))
      throw new NotSupportedException($"Unsupported SGI raw video codec {stream.Codec}.");
    if (stream.Width <= 0 || stream.Height <= 0 || (Int128)stream.Width * stream.Height * 4 > int.MaxValue)
      throw new InvalidDataException("Invalid SGI raw video geometry.");
    if (!stream.CodecPrivateData.IsEmpty && !stream.CodecPrivateData.Span.SequenceEqual("BottomUp"u8))
      throw new NotSupportedException("Unsupported SGI raw video orientation.");
    this._argb = stream.Codec.EqualsIgnoringCase(_Argb);
    this._bottomUp = !stream.CodecPrivateData.IsEmpty;
    this._stride = stream.Width * 4;
    this._size = this._stride * stream.Height;
    this._stream = new() {
      Index = stream.Index, Kind = MediaStreamKind.Video, Codec = this._argb ? _Argb : _Abgr,
      Width = stream.Width, Height = stream.Height, BitsPerPixel = 32,
      TimeBase = stream.TimeBase, FrameRate = stream.FrameRate, DeclaredFrameCount = stream.DeclaredFrameCount,
      CodecPrivateData = stream.CodecPrivateData,
    };
  }

  public static string CodecName => "SGI raw video (ARGB/ABGR)";
  public static CodecTag Codec => _Abgr;

  public static bool Accepts(MediaStreamInfo stream)
    => stream.Kind == MediaStreamKind.Video
       && (stream.Codec.EqualsIgnoringCase(_Argb) || stream.Codec.EqualsIgnoringCase(_Abgr));

  public static SgiRawVideoCodec Create(MediaStreamInfo stream) => new(stream);
  public MediaStreamInfo DescribeStream() => this._stream;

  public bool TryDecode(CodedPacket packet, out RawImage frame) {
    if (packet.Data.Length != this._size)
      throw new InvalidDataException("SGI raw packet does not contain a complete raster.");
    var pixels = new byte[this._size];
    var source = packet.Data.Span;
    for (var y = 0; y < this._stream.Height; ++y) {
      var from = source.Slice((this._bottomUp ? this._stream.Height - 1 - y : y) * this._stride, this._stride);
      var to = pixels.AsSpan(y * this._stride, this._stride);
      for (var x = 0; x < this._stride; x += 4) {
        to[x] = from[x + (this._argb ? 1 : 3)];
        to[x + 1] = from[x + 2];
        to[x + 2] = from[x + (this._argb ? 3 : 1)];
        to[x + 3] = from[x];
      }
    }
    frame = new() { Width = this._stream.Width, Height = this._stream.Height, Format = PixelFormat.Rgba32, PixelData = pixels };
    return true;
  }

  public bool TryEncode(RawImage frame, long? presentationTimestamp, out CodedPacket packet) {
    if (frame.Width != this._stream.Width || frame.Height != this._stream.Height || !frame.HasEnoughPixelData)
      throw new InvalidDataException("SGI raw frame geometry or pixel buffer does not match the stream.");
    var source = frame.ToRgba32();
    var pixels = new byte[this._size];
    for (var y = 0; y < this._stream.Height; ++y) {
      var from = source.AsSpan(y * this._stride, this._stride);
      var to = pixels.AsSpan((this._bottomUp ? this._stream.Height - 1 - y : y) * this._stride, this._stride);
      for (var x = 0; x < this._stride; x += 4) {
        to[x] = from[x + 3];
        to[x + 1] = from[x + (this._argb ? 0 : 2)];
        to[x + 2] = from[x + 1];
        to[x + 3] = from[x + (this._argb ? 2 : 0)];
      }
    }
    packet = new(this._stream.Index, pixels, presentationTimestamp, presentationTimestamp, 1, true);
    return true;
  }
}
