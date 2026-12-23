using System;
using System.Collections.Generic;
using System.IO;
using FileFormat.Bmp;
using FileFormat.Codecs.Cavs;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>
/// Encodes Chinese AVS video, AVS1-P2 (GB/T 20090.2) JiZhun profile — the write direction of
/// <see cref="CavsVideoDecoder"/>.
/// </summary>
/// <remarks>
/// <b>What it writes.</b> A JiZhun level 4.0 (0x40) progressive 4:2:0 8-bit stream with
/// <c>low_delay</c> set, so every picture is displayed as soon as it is decoded and coding order is
/// display order. Every <see cref="_KEY_FRAME_INTERVAL"/>th picture is an intra picture preceded by a
/// sequence header, which makes each such packet a random access point; the pictures between are P
/// pictures predicting from the picture before. Each picture is one slice of 2D-VLC macroblocks at a
/// fixed quantisation parameter, with the loop filter on. A P macroblock is skipped when the
/// skip prediction leaves no residual worth coding, otherwise coded as P_16X16 with the better of the
/// skip vector and a whole-sample vector searched within ±7 samples of zero and of the skip vector,
/// or coded intra when neither predicts the block much better than its own mean. Intra blocks use the
/// most probable luma mode and DC chroma. The Annex A start code emulation markers are inserted.
/// <para/>
/// <b>Not written.</b> B pictures, field coding, the other P partitions and multiple references,
/// changes of the quantisation parameter, weighted quantisation and the AVS+ Broadcasting tools
/// (AEC). Those are encoder choices: the decoder reads all of them.
/// <para/>
/// <b>Exact by construction.</b> Reconstruction runs through the decoder's own macroblock process
/// (<see cref="CavsDecoderCore"/>), so the encoder's references are what any decoder rebuilds. FFmpeg's
/// <c>cavs</c> decoder reproduces the encoder's reconstruction sample for sample; that is what the
/// oracle tests check.
/// <para/>
/// <b>Sizes.</b> Any width and height from 1 up to 8192x4320 coded samples; the coded area is
/// padded to whole macroblocks by repeating the last column and row, and the sequence header states
/// the real size.
/// </remarks>
[VerifiedBy(ConformanceOracle.FFmpeg)]
public sealed class CavsVideoEncoder : IVideoCodecEncoder<CavsVideoEncoder> {

  /// <summary>The four-character code AVI and FFmpeg's RIFF table give Chinese AVS.</summary>
  private static readonly CodecTag _Tag = CodecTag.FromCharacters("CAVS");

  /// <summary>Pictures from one intra picture to the next.</summary>
  private const int _KEY_FRAME_INTERVAL = 12;

  /// <summary>The fixed picture_qp: 0 is finest, 63 coarsest; the step doubles every 8.</summary>
  private const int _QUANTISATION_PARAMETER = 26;

  /// <summary>level_id 0x40 (level 4.0); FFmpeg and this decoder decode every level alike.</summary>
  private const int _LEVEL = 0x40;

  /// <summary>frame_rate_code values 1-8 (table 7, as in MPEG-2).</summary>
  private static readonly (int Numerator, int Denominator)[] _FrameRates = [
    (24000, 1001), (24, 1), (25, 1), (30000, 1001), (30, 1), (50, 1), (60000, 1001), (60, 1),
  ];

  private readonly MediaStreamInfo _requested;
  private readonly int _width;
  private readonly int _height;
  private readonly int _codedWidth;
  private readonly int _codedHeight;
  private readonly byte[] _sequenceHeader;
  private readonly CavsDecoderCore _core = new();
  private int _pictureIndex;
  private int _sinceKeyFrame;
  private MediaStreamInfo? _stream;

  private CavsVideoEncoder(MediaStreamInfo stream) {
    this._requested = stream;
    this._width = stream.Width;
    this._height = stream.Height;
    this._codedWidth = (this._width + 15) & ~15;
    this._codedHeight = (this._height + 15) & ~15;
    this._sequenceHeader = this._WriteSequenceHeader(_FrameRateCode(stream.FrameRate));
    this._core.AdoptSequenceHeader(this._sequenceHeader);
  }

  public static string CodecName => CavsVideoDecoder.CodecName;

  public static CodecTag Codec => _Tag;

  public static CavsVideoEncoder Create(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    if (stream.Kind != MediaStreamKind.Video)
      throw new NotSupportedException("Chinese AVS can only encode a video stream.");
    if (stream.Width <= 0 || stream.Height <= 0)
      throw new NotSupportedException($"Chinese AVS cannot code a {stream.Width}x{stream.Height} picture.");
    if ((long)((stream.Width + 15) & ~15) * ((stream.Height + 15) & ~15) > CavsDecoderCore.MaxCodedSamples || stream.Width > 16383 || stream.Height > 16383)
      throw new NotSupportedException($"Chinese AVS pictures of {stream.Width}x{stream.Height} exceed this encoder's 8192x4320 limit.");

    return new(stream);
  }

  public bool TryEncode(RawImage frame, long? presentationTimestamp, out CodedPacket packet) {
    ArgumentNullException.ThrowIfNull(frame);
    if (frame.Width != this._width || frame.Height != this._height)
      throw new InvalidDataException($"This Chinese AVS stream is {this._width}x{this._height}; a {frame.Width}x{frame.Height} picture arrived.");

    var source = this._ToCodedPlanes(frame);
    var intra = this._sinceKeyFrame == 0;
    var writer = new CavsBitWriter(this._codedWidth * this._codedHeight / 2);
    if (intra)
      foreach (var b in this._sequenceHeader)
        writer.WriteBits(8, b);

    this._core.EncodePicture(writer, source, intra, this._pictureIndex, _QUANTISATION_PARAMETER);
    this._sinceKeyFrame = (this._sinceKeyFrame + 1) % _KEY_FRAME_INTERVAL;
    ++this._pictureIndex;

    packet = new(
      this._requested.Index,
      writer.ToArray(),
      PresentationTimestamp: presentationTimestamp,
      DecodeTimestamp: presentationTimestamp,
      Duration: 1,
      IsKeyFrame: intra);
    return true;
  }

  public IEnumerable<CodedPacket> Flush() => [];

  public MediaStreamInfo DescribeStream() {
    if (this._stream != null)
      return this._stream;

    var header = new BitmapInfoHeader(
      HeaderSize: BitmapInfoHeader.StructSize,
      Width: this._width,
      Height: this._height,
      Planes: 1,
      BitsPerPixel: 24,
      Compression: unchecked((int)_Tag.Value),
      ImageSize: 0,
      XPixelsPerMeter: 0,
      YPixelsPerMeter: 0,
      ColorsUsed: 0,
      ImportantColors: 0);

    var format = new byte[BitmapInfoHeader.StructSize];
    header.WriteTo(format);

    return this._stream = new() {
      Index = this._requested.Index,
      Kind = MediaStreamKind.Video,
      Codec = _Tag,
      Handler = _Tag,
      CodecId = "V_MS/VFW/FOURCC",
      TimeBase = this._requested.TimeBase,
      FrameRate = this._requested.FrameRate,
      Width = this._width,
      Height = this._height,
      BitsPerPixel = 24,
      CodecPrivateData = format,
    };
  }

  /// <summary>The nearest frame_rate_code, 25 pictures per second when none is stated.</summary>
  private static int _FrameRateCode(Rational rate) {
    if (rate.Numerator <= 0 || rate.Denominator <= 0)
      return 3;

    var wanted = (double)rate.Numerator / rate.Denominator;
    var best = 3;
    var bestDistance = double.MaxValue;
    for (var i = 0; i < _FrameRates.Length; ++i) {
      var distance = Math.Abs((double)_FrameRates[i].Numerator / _FrameRates[i].Denominator - wanted);
      if (distance < bestDistance) {
        bestDistance = distance;
        best = i + 1;
      }
    }

    return best;
  }

  /// <summary>sequence_header() of clause 7.1.2.1.</summary>
  private byte[] _WriteSequenceHeader(int frameRateCode) {
    var w = new CavsBitWriter(16);
    w.WriteStartCode(CavsDecoderCore.SequenceStartCode);
    w.WriteBits(8, CavsDecoderCore.ProfileJizhun);
    w.WriteBits(8, _LEVEL);
    w.WriteBit(1);                                // progressive_sequence
    w.WriteBits(14, (uint)this._width);           // horizontal_size
    w.WriteBits(14, (uint)this._height);          // vertical_size
    w.WriteBits(2, 1);                            // chroma_format: 4:2:0
    w.WriteBits(3, 1);                            // sample_precision: 8 bit
    w.WriteBits(4, 1);                            // aspect_ratio: square samples
    w.WriteBits(4, (uint)frameRateCode);
    w.WriteBits(18, 0x3FFFF);                     // bit_rate_lower: not stated
    w.WriteBit(1);                                // marker_bit
    w.WriteBits(12, 0);                           // bit_rate_upper
    w.WriteBit(1);                                // low_delay
    w.WriteBit(1);                                // marker_bit
    w.WriteBits(18, 0x3FFFF);                     // bbv_buffer_size
    w.WriteBits(3, 0);                            // reserved_bits
    return w.ToArray();
  }

  /// <summary>The picture as 4:2:0 planes of the whole coded area, padded by repeating the last column and row.</summary>
  private byte[] _ToCodedPlanes(RawImage frame) {
    var chromaWidth = (this._width + 1) / 2;
    var chromaHeight = (this._height + 1) / 2;
    var planes = RawYuvPlanes.Subsampled(frame, PixelFormat.Yuv420P8, chromaWidth, chromaHeight);
    var codedChromaWidth = this._codedWidth / 2;
    var codedChromaHeight = this._codedHeight / 2;
    var result = new byte[this._codedWidth * this._codedHeight + 2 * codedChromaWidth * codedChromaHeight];

    _Pad(planes, 0, this._width, this._height, result, 0, this._codedWidth, this._codedHeight);
    var lumaSize = this._width * this._height;
    var chromaSize = chromaWidth * chromaHeight;
    var codedLumaSize = this._codedWidth * this._codedHeight;
    var codedChromaSize = codedChromaWidth * codedChromaHeight;
    _Pad(planes, lumaSize, chromaWidth, chromaHeight, result, codedLumaSize, codedChromaWidth, codedChromaHeight);
    _Pad(planes, lumaSize + chromaSize, chromaWidth, chromaHeight, result, codedLumaSize + codedChromaSize, codedChromaWidth, codedChromaHeight);
    return result;
  }

  private static void _Pad(byte[] source, int sourceOffset, int width, int height, byte[] target, int targetOffset, int codedWidth, int codedHeight) {
    for (var y = 0; y < codedHeight; ++y) {
      var sourceRow = sourceOffset + Math.Min(y, height - 1) * width;
      var targetRow = targetOffset + y * codedWidth;
      Array.Copy(source, sourceRow, target, targetRow, width);
      target.AsSpan(targetRow + width, codedWidth - width).Fill(source[sourceRow + width - 1]);
    }
  }
}
