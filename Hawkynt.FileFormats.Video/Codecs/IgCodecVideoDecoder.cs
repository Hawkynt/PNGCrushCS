using System;
using System.IO;
using FileFormat.Codecs.IgCodec;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>
/// Decodes IgCodec (<c>IGC1</c>–<c>IGC4</c>): pair records of 4:2:2 samples with an "unchanged pair"
/// mark, behind FastLZ (<c>IGC1</c>, <c>IGC2</c>) or zlib (<c>IGC3</c>, <c>IGC4</c>).
/// </summary>
/// <remarks>
/// The layout was derived from the vendor driver by static analysis and black-box runs; see
/// <c>Codecs/IgCodec/SPEC.md</c>. Each packet is one back-end stream that decompresses to one record
/// per two pixels: <c>00</c> repeats the previous picture's pair, anything else is the four bytes
/// <c>U Y0 V Y1</c>. The bitstream has no key-frame flag; the reference before the first packet is
/// zero, so <c>IGC2</c> and <c>IGC4</c> streams, which the vendor never flags, decode from their
/// first packet. Rows are stored bottom-up.
/// <para/>
/// Pictures are returned as <see cref="PixelFormat.Yuv422P8"/> with the coded samples unchanged,
/// described as full-range BT.601 with chroma on the first pixel of each pair — what the vendor's
/// own RGB conversion assumes. An empty packet repeats the previous picture.
/// <para/>
/// <b>What refuses.</b> Odd widths, empty pictures, FastLZ levels other than 1 and 2, back-end data
/// that expands past one picture, and any other handler. Records that run past the decompressed data
/// read the bytes the previous packet left behind, as the driver does.
/// </remarks>
public sealed class IgCodecVideoDecoder : IVideoCodecDecoder<IgCodecVideoDecoder> {

  private static readonly RawImageColorInfo _Color = new() {
    Range = RawColorRange.Full,
    Matrix = RawMatrixCoefficients.Bt601,
    ChromaLocation = RawChromaLocation.Left,
  };

  private readonly IgCodecVariant _variant;
  private readonly PackedYuv422Packing _packing;
  private readonly int _streamIndex;
  private readonly int _stride;
  private readonly int _height;
  private readonly byte[] _scratch;
  private readonly byte[] _reference;

  private IgCodecVideoDecoder(MediaStreamInfo stream, IgCodecVariant variant, PackedYuv422Packing packing) {
    this._variant = variant;
    this._packing = packing;
    this._streamIndex = stream.Index;
    this._stride = stream.Width * 2;
    this._height = stream.Height;
    this._scratch = new byte[packing.FrameBytes];
    this._reference = new byte[packing.FrameBytes];
  }

  public static string CodecName => "IgCodec";

  public static bool Accepts(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);

    return stream.Kind == MediaStreamKind.Video && IgCodecVariant.Of(stream.Codec.ToString()) != null;
  }

  public static IgCodecVideoDecoder Create(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);

    if (stream.Kind != MediaStreamKind.Video)
      throw new NotSupportedException("IgCodec can only decode a video stream.");
    var variant = IgCodecVariant.Of(stream.Codec.ToString())
      ?? throw new NotSupportedException($"'{stream.Codec}' is not an IgCodec handler; IGC1 to IGC4 are.");
    IgCodecPairs.CheckedPixels(stream);

    return new(stream, variant, PackedYuv422Packing.For(stream, PackedYuv422Order.CbLumaCrLuma, "IgCodec"));
  }

  public bool TryDecode(CodedPacket packet, out RawImage frame) {
    if (!packet.Data.IsEmpty)
      this._Apply(packet.Data.Span);

    var topDown = new byte[this._reference.Length];
    for (var row = 0; row < this._height; ++row)
      this._reference.AsSpan(row * this._stride, this._stride)
        .CopyTo(topDown.AsSpan((this._height - 1 - row) * this._stride, this._stride));

    var image = this._packing.ToImage(this._packing.Unpack(topDown));
    frame = new() {
      Width = image.Width,
      Height = image.Height,
      Format = image.Format,
      PixelData = image.PixelData,
      ColorInfo = _Color,
    };
    return true;
  }

  private void _Apply(ReadOnlySpan<byte> packet) {
    try {
      IgCodecPairs.Decompress(packet, this._variant.Zlib, this._scratch);
    } catch (InvalidDataException ex) {
      throw new InvalidDataException(
        $"Video stream {this._streamIndex} carries an IgCodec packet whose {(this._variant.Zlib ? "zlib" : "FastLZ")} data is corrupt "
        + $"or larger than the {this._scratch.Length} byte(s) of one picture.", ex);
    }

    var at = 0;
    for (var pair = 0; pair < this._reference.Length; pair += IgCodecPairs.RECORD_BYTES) {
      // The scratch buffer holds one picture's worth of four-byte records, so the walk cannot leave it.
      if (this._scratch[at] == 0) {
        ++at;
        continue;
      }

      this._scratch.AsSpan(at, IgCodecPairs.RECORD_BYTES).CopyTo(this._reference.AsSpan(pair));
      at += IgCodecPairs.RECORD_BYTES;
    }
  }
}
