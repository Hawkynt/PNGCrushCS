using System;
using System.Collections.Generic;
using System.IO;
using FileFormat.Codecs.RealVideo;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>Encodes RealVideo 2 (<c>RV20</c>) intra and predicted pictures.</summary>
/// <remarks>
/// Writes bitstream version <c>0x20103001</c> — the one FFmpeg's own RealVideo 2 encoder and RealMedia
/// muxer state — so the pictures carry an eight-bit sequence number, no size table and no B pictures,
/// and every picture is decodable the moment it arrives. Pictures are grouped as one intra picture
/// followed by eleven predicted ones; intra pictures use Annex I with DC prediction, predicted
/// pictures use skipped, one-vector and plain intra macroblocks at a constant quantiser. That is a
/// subset of what RealNetworks' encoder produces (which also writes four-vector macroblocks, DQUANT,
/// AC prediction and B pictures) and of what every RealVideo 2 decoder must therefore read.
/// <para/>
/// Every picture is reconstructed by decoding the bytes just written, so the next one is predicted
/// from exactly the samples a decoder holds, loop filter included. A picture too large for one
/// RealMedia packet is cut into slices, which <see cref="CodedPacket.FragmentOffsets"/> reports.
/// </remarks>
[VerifiedBy(ConformanceOracle.FFmpeg)]
public sealed class RealVideo2Encoder : IVideoCodecEncoder<RealVideo2Encoder> {

  private static readonly CodecTag _Tag = CodecTag.FromCharacters("RV20");

  /// <summary>
  /// What FFmpeg's RealMedia muxer writes for its RealVideo 2 encoder: no size table, short vectors,
  /// bitstream version 2.1 (micro 3).
  /// </summary>
  private static readonly byte[] _PrivateData = [0, 0, 0, 8, 0x20, 0x10, 0x30, 0x01];

  private const int _QUANTISER = 8;
  private const int _GROUP_SIZE = 12;
  private const int _MAX_MACROBLOCKS = 1 << 14;

  private readonly MediaStreamInfo _requested;
  private readonly int _width;
  private readonly int _height;
  private readonly RealVideo2Decoder _reconstruction;
  private MediaStreamInfo? _stream;
  private int _groupPosition;
  private int _sequence;

  private RealVideo2Encoder(MediaStreamInfo requested) {
    this._requested = requested;
    this._width = requested.Width;
    this._height = requested.Height;
    this._reconstruction = RealVideo2Decoder.Create(this.DescribeStream());
  }

  public static string CodecName => "RealVideo 2 (RV20/RVTR)";

  public static CodecTag Codec => _Tag;

  public static RealVideo2Encoder Create(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);

    if (stream.Kind != MediaStreamKind.Video)
      throw new NotSupportedException("RealVideo 2 can only encode a video stream.");

    if (stream.Width <= 0 || stream.Height <= 0 || stream.Width > ushort.MaxValue || stream.Height > ushort.MaxValue)
      throw new NotSupportedException(
        $"A RealVideo 2 picture needs a size RealMedia's sixteen-bit fields can state; {stream.Width}x{stream.Height} was asked for.");

    var macroblocks = (long)((stream.Width + 15) >> 4) * ((stream.Height + 15) >> 4);
    if (macroblocks > _MAX_MACROBLOCKS)
      throw new NotSupportedException(
        $"A {stream.Width}x{stream.Height} picture holds {macroblocks} macroblocks; a RealVideo 2 slice header can "
        + $"address at most {_MAX_MACROBLOCKS}.");

    return new(stream);
  }

  public bool TryEncode(RawImage frame, long? presentationTimestamp, out CodedPacket packet) {
    ArgumentNullException.ThrowIfNull(frame);
    if (frame.Width != this._width || frame.Height != this._height)
      throw new InvalidDataException(
        $"This RealVideo 2 stream is {this._width}x{this._height}; a picture of {frame.Width}x{frame.Height} arrived.");

    var source = this._ToPlanes(frame);
    var reference = this._reconstruction.CurrentReference;
    var isIntra = this._groupPosition == 0 || reference == null;

    var bytes = new Rv20PictureEncoder(source, _QUANTISER, isIntra ? null : reference, this._sequence)
      .Encode(out var slices);
    packet = new(
      this._requested.Index,
      bytes,
      PresentationTimestamp: presentationTimestamp,
      DecodeTimestamp: presentationTimestamp,
      Duration: 1,
      IsKeyFrame: isIntra,
      FragmentOffsets: slices);

    this._reconstruction.TryDecode(packet, out _);
    this._groupPosition = (this._groupPosition + 1) % _GROUP_SIZE;
    this._sequence = (this._sequence + 1) & 0xFF;
    return true;
  }

  public IEnumerable<CodedPacket> Flush() => [];

  public MediaStreamInfo DescribeStream() => this._stream ??= new() {
    Index = this._requested.Index,
    Kind = MediaStreamKind.Video,
    Codec = _Tag,
    Handler = _Tag,
    CodecId = "V_REAL/RV20",
    TimeBase = this._requested.TimeBase,
    FrameRate = this._requested.FrameRate,
    Width = this._width,
    Height = this._height,
    BitsPerPixel = 12,
    CodecPrivateData = _PrivateData,
    Language = this._requested.Language,
    Name = this._requested.Name,
  };

  /// <summary>Converts the picture to 4:2:0 and pads it to whole macroblocks by repeating its edges.</summary>
  private Rv20Frame _ToPlanes(RawImage frame) {
    var chromaWidth = (this._width + 1) >> 1;
    var chromaHeight = (this._height + 1) >> 1;
    var planes = RawYuvPlanes.Subsampled(frame, PixelFormat.Yuv420P8, chromaWidth, chromaHeight);
    var target = new Rv20Frame(this._width, this._height);
    var lumaSamples = this._width * this._height;
    var chromaSamples = chromaWidth * chromaHeight;
    _Pad(planes.AsSpan(0, lumaSamples), this._width, this._height, target.Luma, target.LumaStride);
    _Pad(planes.AsSpan(lumaSamples, chromaSamples), chromaWidth, chromaHeight, target.Cb, target.ChromaStride);
    _Pad(planes.AsSpan(lumaSamples + chromaSamples, chromaSamples), chromaWidth, chromaHeight, target.Cr, target.ChromaStride);
    return target;
  }

  private static void _Pad(ReadOnlySpan<byte> source, int width, int height, byte[] target, int stride) {
    var rows = target.Length / stride;
    for (var y = 0; y < rows; ++y) {
      var from = source.Slice(Math.Min(y, height - 1) * width, width);
      var row = target.AsSpan(y * stride, stride);
      from.CopyTo(row);
      row[width..].Fill(from[width - 1]);
    }
  }
}
