using System;
using System.Collections.Generic;
using System.IO;
using FileFormat.Codecs.RealVideo6;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>Encodes RealVideo 6 (<c>RV60</c>) intra and predicted pictures.</summary>
/// <remarks>
/// No encoder for RealVideo 6 has been published apart from RealNetworks' own, so this one writes a
/// small subset of the syntax that every RealVideo 6 decoder must read: 16x16 coding units only,
/// intra-coded with planar, DC, horizontal or vertical prediction, or predicted from the previous
/// picture by a skip, a merge or one whole-sample vector, each with a 16x16 residual transform, at one
/// fixed quantiser with the deblocking filter on. It writes no B pictures, no second forward
/// reference, no smaller units or partitions and no quantiser changes, all of which RealNetworks'
/// encoder uses to spend fewer bits. Pictures are grouped as one intra picture and eleven predicted
/// ones. Every reference is reconstructed with the decoder's own code before it is predicted from.
/// </remarks>
[VerifiedBy(ConformanceOracle.FFmpeg)]
public sealed class Rv60VideoEncoder : IVideoCodecEncoder<Rv60VideoEncoder> {

  private static readonly CodecTag _Tag = CodecTag.FromCharacters("RV60");

  /// <summary>The quantiser every block is coded at, of 0 to 31.</summary>
  private const int _QUANTISER = 18;

  /// <summary>Pictures per group: one intra picture and eleven predicted ones.</summary>
  private const int _GROUP_SIZE = 12;

  private readonly MediaStreamInfo _requested;
  private readonly int _width;
  private readonly int _height;
  private MediaStreamInfo? _stream;
  private Rv60Frame? _reference;
  private int _groupPosition;
  private int _pictureNumber;

  private Rv60VideoEncoder(MediaStreamInfo requested) {
    this._requested = requested;
    this._width = requested.Width;
    this._height = requested.Height;
  }

  public static string CodecName => "RealVideo 6 (RV60)";

  public static CodecTag Codec => _Tag;

  public static Rv60VideoEncoder Create(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    if (stream.Kind != MediaStreamKind.Video)
      throw new NotSupportedException("RealVideo 6 can only encode a video stream.");

    if (stream.Width < 4 || stream.Height < 4 || (stream.Width & 3) != 0 || (stream.Height & 3) != 0
        || stream.Width > Rv60FrameHeader.MAX_WIDTH || stream.Height > Rv60FrameHeader.MAX_WIDTH - 4)
      throw new NotSupportedException(
        $"RealVideo 6 states a picture's size in units of four samples, at most 8192x8188; {stream.Width}x{stream.Height} was asked for.");

    if (((stream.Width + 15L) & ~15L) * ((stream.Height + 15L) & ~15L) > Rv60VideoDecoder.MAX_SAMPLES)
      throw new NotSupportedException($"{stream.Width}x{stream.Height} is larger than this package decodes RealVideo 6 at.");

    return new(stream);
  }

  public bool TryEncode(RawImage frame, long? presentationTimestamp, out CodedPacket packet) {
    ArgumentNullException.ThrowIfNull(frame);
    if (frame.Width != this._width || frame.Height != this._height)
      throw new InvalidDataException(
        $"This RealVideo 6 stream is {this._width}x{this._height}; a picture of {frame.Width}x{frame.Height} arrived.");

    var source = this._ToFrame(frame);
    var isIntra = this._groupPosition == 0 || this._reference == null;
    var header = new Rv60FrameHeader {
      Type = isIntra ? Rv60PictureType.Intra : Rv60PictureType.Predicted,
      Quantiser = _QUANTISER,
      Timestamp = this._Timestamp(),
      Width = this._width,
      Height = this._height,
      Deblock = true,
      DeblockChroma = true,
    };

    var target = new Rv60Frame(this._width, this._height);
    var rows = new Rv60PictureEncoder(source, header, target, isIntra ? null : this._reference)
      .WithReferenceLuma(isIntra ? null : this._reference!.Luma)
      .EncodeRows();

    var (bytes, offsets) = _Assemble(header, rows);
    packet = new(
      this._requested.Index,
      bytes,
      PresentationTimestamp: presentationTimestamp,
      DecodeTimestamp: presentationTimestamp,
      Duration: 1,
      IsKeyFrame: isIntra,
      FragmentOffsets: offsets);

    this._reference = target;
    this._groupPosition = (this._groupPosition + 1) % _GROUP_SIZE;
    ++this._pictureNumber;
    return true;
  }

  public IEnumerable<CodedPacket> Flush() => [];

  public MediaStreamInfo DescribeStream() => this._stream ??= new() {
    Index = this._requested.Index,
    Kind = MediaStreamKind.Video,
    Codec = _Tag,
    Handler = _Tag,
    CodecId = "V_REAL/RV60",
    TimeBase = this._requested.TimeBase,
    FrameRate = this._requested.FrameRate,
    Width = this._width,
    Height = this._height,
    BitsPerPixel = 12,
    CodecPrivateData = _PrivateData(this._width, this._height),
    Language = this._requested.Language,
    Name = this._requested.Name,
  };

  /// <summary>
  /// The codec-specific bytes after a RealMedia video description's fixed fields, in the shape the
  /// RealMedia HD files measured carry them: eight bytes of flags and version, two bytes whose meaning
  /// is not known (zero in one file), then the width and the height. Decoders measured ignore them.
  /// </summary>
  private static byte[] _PrivateData(int width, int height)
    => [0x01, 0x08, 0x10, 0x00, 0x40, 0x00, 0x00, 0x00, 0x00, 0x00,
      (byte)(width >> 8), (byte)width, (byte)(height >> 8), (byte)height];

  /// <summary>The picture's time in milliseconds, which is what orders B pictures between references.</summary>
  private int _Timestamp() {
    var rate = this._requested.FrameRate;
    var milliseconds = rate.Numerator > 0 && rate.Denominator > 0
      ? this._pictureNumber * 1000L * rate.Denominator / rate.Numerator
      : this._pictureNumber * 40L;
    return (int)(milliseconds & 0xFFFFFF);
  }

  /// <summary>
  /// Joins header, slice table and rows into a picture, and states where each row begins so that a
  /// container may split a large picture between rows.
  /// </summary>
  private static (byte[] Bytes, int[] Offsets) _Assemble(Rv60FrameHeader header, List<byte[]> rows) {
    var writer = new Rv60BitWriter();
    header.Write(writer);

    // Slice sizes: the first as it is, every later one as a signed difference from the one before.
    var largest = rows[0].Length;
    for (var i = 1; i < rows.Count; ++i)
      largest = Math.Max(largest, Math.Abs(rows[i].Length - rows[i - 1].Length));

    var bits = Math.Max(1, 32 - int.LeadingZeroCount(largest));
    writer.WriteBits(bits - 1, 5);
    writer.WriteBit(1);
    for (var i = 1; i < rows.Count; ++i)
      writer.WriteBit(rows[i].Length >= rows[i - 1].Length ? 1 : 0);

    writer.WriteBits(rows[0].Length, bits);
    for (var i = 1; i < rows.Count; ++i)
      writer.WriteBits(Math.Abs(rows[i].Length - rows[i - 1].Length), bits);

    var head = writer.ToArray();
    var total = head.Length;
    foreach (var row in rows)
      total += row.Length;

    var result = new byte[total];
    var offsets = new int[rows.Count];
    head.CopyTo(result, 0);
    var at = head.Length;
    for (var i = 0; i < rows.Count; ++i) {
      if (i > 0)
        offsets[i] = at;

      rows[i].CopyTo(result, at);
      at += rows[i].Length;
    }

    return (result, offsets);
  }

  private Rv60Frame _ToFrame(RawImage frame) {
    var planes = RawYuvPlanes.Subsampled(frame, PixelFormat.Yuv420P8, this._width / 2, this._height / 2);
    var result = new Rv60Frame(this._width, this._height);
    var at = 0;
    for (var plane = 0; plane < 3; ++plane) {
      var width = plane == 0 ? this._width : this._width / 2;
      var height = plane == 0 ? this._height : this._height / 2;
      var target = result.Plane(plane);
      var stride = result.Stride(plane);
      var paddedHeight = plane == 0 ? result.AlignedHeight : result.AlignedHeight / 2;
      for (var y = 0; y < paddedHeight; ++y) {
        var row = Math.Min(y, height - 1);
        planes.AsSpan(at + row * width, width).CopyTo(target.AsSpan(y * stride));
        target.AsSpan(y * stride + width, stride - width).Fill(planes[at + row * width + width - 1]);
      }

      at += width * height;
    }

    return result;
  }
}
