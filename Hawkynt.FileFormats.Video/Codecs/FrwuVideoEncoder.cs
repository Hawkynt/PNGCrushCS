using System;
using System.Buffers.Binary;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>
/// Encodes FRWU: Forward Uncompressed, uncompressed 4:2:2 YUV carried as two fields of UYVY rows
/// behind an <c>FRW1</c> marker, and nothing else.
/// </summary>
/// <remarks>
/// The mirror of <see cref="FrwuVideoDecoder"/>, writing the layout that decoder reads back: the
/// <c>FRW1</c> marker, then the even, top rows as the first field and the odd, bottom rows as the
/// second, each field behind four flag bytes and a little-endian size, each row exactly <c>width</c>
/// times two bytes of UYVY with no padding. Nothing is predicted and nothing is entropy coded, so
/// every packet is a key frame and the stream this encoder describes is decodable with nothing more
/// than the tag and the picture size.
/// <para/>
/// <b>Lossless on the samples it is given.</b> A <see cref="PixelFormat.Yuv422P8"/> picture goes
/// into the packet and comes back from the decoder identical. An eight-bit planar picture of any
/// other subsampling keeps its luma untouched and has its chroma averaged onto this grid, so one
/// already sited at a pair per two columns is reproduced exactly too. Anything else — the RGB a
/// caller is likeliest to hold — is first converted to 4:4:4 under the ITU-R BT.601 studio-swing
/// convention this package's uncompressed YUV decoders display with, and it is there and only there
/// that the rounding of the matrix enters.
/// <para/>
/// <b>The flag bytes.</b> The bottom field's four flags carry <c>0x80</c> in their top byte and the
/// top field's are nought — the hint the FATE films put on the bottom field and ffmpeg's decoder
/// reads past. They are written to match the films; nothing here or in ffmpeg acts on them.
/// <para/>
/// <b>Verified against ffmpeg's own decode, exactly.</b> Packets written here were muxed into an AVI
/// and read back through ffmpeg as <c>yuv422p</c> planes, over pictures of even width at an odd and
/// an even height apiece, and compared sample for sample against what went in. The encoder is also
/// the reverse of the decoder beside it, which was checked against the FATE <c>frwu.avi</c> and
/// against ffmpeg's decode of that file.
/// <para/>
/// <b>What refuses.</b> A stream that is not video or has no pixels, an odd width — the decoder
/// refuses the same width and for the same reason — and a frame whose geometry differs from the
/// stream's.
/// </remarks>
[VerifiedBy(ConformanceOracle.FFmpeg)]
public sealed class FrwuVideoEncoder : IVideoCodecEncoder<FrwuVideoEncoder> {

  private static readonly CodecTag _Tag = CodecTag.FromCharacters("FRWU");

  private readonly MediaStreamInfo _stream;
  private readonly PackedYuv422Packing _packing;
  private readonly int _width;
  private readonly int _height;
  private readonly int _stride;

  private FrwuVideoEncoder(MediaStreamInfo stream, PackedYuv422Packing packing) {
    this._packing = packing;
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
      BitsPerPixel = 16,
      Language = stream.Language,
      Name = stream.Name,
    };
    this._width = stream.Width;
    this._height = stream.Height;
    this._stride = stream.Width * 2;
  }

  public static string CodecName => "Forward Uncompressed (FRWU)";

  public static CodecTag Codec => _Tag;

  public static FrwuVideoEncoder Create(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);

    if (stream.Kind != MediaStreamKind.Video)
      throw new NotSupportedException("FRWU can only encode a video stream.");

    return new(stream, PackedYuv422Packing.For(stream, PackedYuv422Order.CbLumaCrLuma, "FRWU"));
  }

  public bool TryEncode(RawImage frame, long? presentationTimestamp, out CodedPacket packet) {
    ArgumentNullException.ThrowIfNull(frame);
    if (frame.Width != this._stream.Width || frame.Height != this._stream.Height)
      throw new InvalidDataException(
        $"FRWU geometry is fixed at {this._stream.Width}x{this._stream.Height}; received {frame.Width}x{frame.Height}.");
    if (!frame.HasEnoughPixelData)
      throw new InvalidDataException("The source RawImage does not contain enough pixel data for its declared format and dimensions.");

    // The picture packs to a UYVY raster first — the same two-pixels-to-four-bytes layout the
    // package's UYVY decoder reads — and the raster is then split into the two fields FRWU carries:
    // the even, top rows in the first field and the odd, bottom rows in the second.
    var raster = this._packing.Pack(this._packing.PlanesOf(frame));

    var field0Height = (this._height + 1) / 2;
    var field1Height = this._height / 2;
    var field0Bytes = this._stride * field0Height;
    var field1Bytes = this._stride * field1Height;

    var data = new byte[4 + 8 + field0Bytes + 8 + field1Bytes];
    "FRW1"u8.CopyTo(data.AsSpan(0, 4));

    // The top field: no flag, the size of its rows, then the even rows in order.
    BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(4, 4), 0);
    BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(8, 4), (uint)field0Bytes);
    for (var row = 0; row < field0Height; ++row)
      raster.AsSpan(2 * row * this._stride, this._stride).CopyTo(data.AsSpan(12 + row * this._stride, this._stride));

    // The bottom field: 0x80 in the top of its four flag bytes — the hint the FATE films carry and
    // ffmpeg reads past — the size of its rows, then the odd rows.
    var field1 = 12 + field0Bytes;
    BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(field1, 4), 0x8000_0000u);
    BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(field1 + 4, 4), (uint)field1Bytes);
    for (var row = 0; row < field1Height; ++row)
      raster.AsSpan((2 * row + 1) * this._stride, this._stride).CopyTo(data.AsSpan(field1 + 8 + row * this._stride, this._stride));

    packet = new(
      this._stream.Index,
      data,
      PresentationTimestamp: presentationTimestamp,
      DecodeTimestamp: presentationTimestamp,
      Duration: 1,
      IsKeyFrame: true);

    return true;
  }

  public MediaStreamInfo DescribeStream() => this._stream;
}