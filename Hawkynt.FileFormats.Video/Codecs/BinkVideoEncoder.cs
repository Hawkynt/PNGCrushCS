using System;
using System.Buffers.Binary;
using System.IO;
using FileFormat.Codecs.Bink;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>
/// Encodes Bink Video 1 revision <c>i</c> (<c>BIKi</c>), the revision RAD's own tools wrote from 2001 on —
/// the writing half of <see cref="BinkVideoDecoder"/>, producing packets
/// <see cref="FileFormat.Bink.BinkWriter"/> lays out as a <c>.bik</c> file.
/// </summary>
/// <remarks>
/// <b>Source.</b> Converted from <c>libavcodec/binkvideoenc.c</c> of the mobipeg FFmpeg fork (quatric,
/// based on Justin Marshall's LibBink encoder; LGPL-2.1-or-later) — see
/// <c>Bink/THIRD-PARTY-NOTICE.FFmpeg-Bink.txt</c>. <see cref="BinkPlaneEncoder"/> holds the block choice and
/// the bitstream.
/// <para/>
/// <b>Packets.</b> Each picture is one packet: a 32-bit word (four plus the luma plane's byte count, which
/// revision <c>i</c> decoders step over), then the Y, V and U planes, each padded to a 32-bit boundary. The
/// chroma planes are coded at half the picture's size rounded up; a plane is padded to whole 8x8 blocks by
/// repeating its last column and row. The first picture and every 120th after it are marked key frames, and
/// code no block from the picture before.
/// <para/>
/// <b>Input.</b> <see cref="PixelFormat.Yuv420P8"/> is coded as it is; anything else is converted to it under
/// BT.601 studio range, the range <see cref="BinkVideoDecoder"/> outputs revision <c>i</c> in.
/// <para/>
/// <b>Lossy and lossless.</b> <see cref="Create(MediaStreamInfo)"/> uses the source encoder's defaults
/// (quantiser 11 from its quality 3, rate-distortion weight 0.2). <see cref="CreateLossless"/> sets the weight
/// to zero, so every block is chosen by distortion alone and the decoded planes equal the input's exactly —
/// raw blocks where nothing cheaper is exact.
/// <para/>
/// <b>Not produced.</b> The alpha plane (video flag 0x00100000), the scaled, run and residue block types,
/// non-identity Huffman trees, and the other revisions.
/// <para/>
/// <b>Measured.</b> FFmpeg's <c>binkvideo</c> decoder decodes this encoder's files to the planes the encoder
/// recorded as its reconstruction, sample for sample, and in lossless mode to the input picture.
/// </remarks>
[VerifiedBy(ConformanceOracle.FFmpeg)]
public sealed class BinkVideoEncoder : IVideoCodecEncoder<BinkVideoEncoder> {

  private const int _MAXIMUM_WIDTH = 7680;
  private const int _MAXIMUM_HEIGHT = 4800;
  private const int _KEY_INTERVAL = 120;

  private static readonly CodecTag _BIKI = CodecTag.FromCharacters("BIKi");

  private readonly MediaStreamInfo _requested;
  private readonly BinkPlaneEncoder _encoder;
  private readonly int _width;
  private readonly int _height;
  private readonly BinkPlaneEncoder.Plane[] _source;
  private BinkPlaneEncoder.Plane[] _current;
  private BinkPlaneEncoder.Plane[] _previous;
  private long _frameNumber;

  private BinkVideoEncoder(MediaStreamInfo requested, BinkPlaneEncoder encoder) {
    this._requested = requested;
    this._encoder = encoder;
    this._width = requested.Width;
    this._height = requested.Height;
    this._source = this._AllocatePlanes();
    this._current = this._AllocatePlanes();
    this._previous = this._AllocatePlanes();
  }

  public static string CodecName => BinkVideoDecoder.CodecName;

  public static CodecTag Codec => _BIKI;

  public static bool Accepts(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);

    return stream.Kind == MediaStreamKind.Video && stream.Codec.EqualsIgnoringCase(_BIKI);
  }

  public static BinkVideoEncoder Create(MediaStreamInfo stream) => _Create(stream, new() { Quantiser = 11, Lambda = 0.2 * _Step(11) });

  /// <summary>An encoder whose output decodes to exactly the planes it is given.</summary>
  public static BinkVideoEncoder CreateLossless(MediaStreamInfo stream) => _Create(stream, new() { Quantiser = 0, Lambda = 0 });

  /// <summary>The squared quantiser step of an orthonormal DCT coefficient, which scales the
  /// rate-distortion weight.</summary>
  private static double _Step(int quantiser) {
    var step = BinkTables.IntraQuant[quantiser * 64] / 65536.0;
    return step * step;
  }

  private static BinkVideoEncoder _Create(MediaStreamInfo stream, BinkPlaneEncoder encoder) {
    ArgumentNullException.ThrowIfNull(stream);
    if (!Accepts(stream))
      throw new NotSupportedException($"The Bink encoder writes revision i (BIKi) video; {stream.Codec} was asked for.");
    if (stream.Width is <= 0 or > _MAXIMUM_WIDTH || stream.Height is <= 0 or > _MAXIMUM_HEIGHT)
      throw new NotSupportedException($"A Bink picture is 1..7680 by 1..4800 pixels; {stream.Width}x{stream.Height} was asked for.");

    return new(stream, encoder);
  }

  private BinkPlaneEncoder.Plane[] _AllocatePlanes() {
    var chromaWidth = ((this._width + 15) >> 4) * 8;
    var chromaHeight = ((this._height + 15) >> 4) * 8;
    return [
      new((this._width + 7) & ~7, (this._height + 7) & ~7),
      new(chromaWidth, chromaHeight),
      new(chromaWidth, chromaHeight),
    ];
  }

  public bool TryEncode(RawImage frame, long? presentationTimestamp, out CodedPacket packet) {
    ArgumentNullException.ThrowIfNull(frame);
    if (frame.Width != this._width || frame.Height != this._height)
      throw new InvalidDataException($"The Bink stream is {this._width}x{this._height}; a {frame.Width}x{frame.Height} picture was given.");

    var yuv = frame.Format == PixelFormat.Yuv420P8 ? frame : FastRawImageConverter.Convert(frame, PixelFormat.Yuv420P8, RawImageColorInfo.Bt601Limited);
    var chromaWidth = (this._width + 1) >> 1;
    var chromaHeight = (this._height + 1) >> 1;
    _Pad(this._source[0], yuv.GetPlaneData(0), this._width, this._height);
    _Pad(this._source[1], yuv.GetPlaneData(1), chromaWidth, chromaHeight);
    _Pad(this._source[2], yuv.GetPlaneData(2), chromaWidth, chromaHeight);

    var isKey = this._frameNumber % _KEY_INTERVAL == 0;
    var writers = new BinkPlaneEncoder.BitWriter[3];
    ReadOnlySpan<int> order = [0, 2, 1];
    for (var i = 0; i < 3; ++i) {
      var plane = order[i];
      writers[i] = new();
      this._encoder.Encode(this._source[plane], isKey ? null : this._previous[plane], this._current[plane],
        plane == 0 ? this._width : this._width >> 1, writers[i]);
    }

    var planes = new[] { writers[0].ToArray(), writers[1].ToArray(), writers[2].ToArray() };
    var data = new byte[4 + planes[0].Length + planes[1].Length + planes[2].Length];
    BinaryPrimitives.WriteUInt32LittleEndian(data, (uint)(4 + planes[0].Length));
    var at = 4;
    foreach (var plane in planes) {
      plane.CopyTo(data, at);
      at += plane.Length;
    }

    (this._current, this._previous) = (this._previous, this._current);
    var timestamp = presentationTimestamp ?? this._frameNumber;
    packet = new(0, data, timestamp, timestamp, 1, isKey);
    ++this._frameNumber;
    return true;
  }

  private static void _Pad(BinkPlaneEncoder.Plane destination, ReadOnlySpan<byte> source, int width, int height) {
    var pixels = destination.Pixels;
    var stride = destination.Width;
    for (var r = 0; r < height; ++r) {
      source.Slice(r * width, width).CopyTo(pixels.AsSpan(r * stride));
      pixels.AsSpan(r * stride + width, stride - width).Fill(pixels[r * stride + width - 1]);
    }
    for (var r = height; r < destination.Height; ++r)
      Buffer.BlockCopy(pixels, (height - 1) * stride, pixels, r * stride, stride);
  }

  public MediaStreamInfo DescribeStream() => new() {
    Index = this._requested.Index,
    Kind = MediaStreamKind.Video,
    Codec = _BIKI,
    CodecId = "binkvideo",
    TimeBase = this._requested.TimeBase,
    FrameRate = this._requested.FrameRate,
    DeclaredFrameCount = this._requested.DeclaredFrameCount,
    Width = this._width,
    Height = this._height,
    BitsPerPixel = 12,
    CodecPrivateData = new byte[4],
    Language = this._requested.Language,
    Name = this._requested.Name,
  };
}
