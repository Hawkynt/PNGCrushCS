using System;
using System.IO;
using System.IO.Compression;
using FileFormat.Codecs.IgCodec;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>
/// Encodes IgCodec (<c>IGC1</c>–<c>IGC4</c>) the way the vendor driver does; see
/// <c>Codecs/IgCodec/SPEC.md</c>.
/// </summary>
/// <remarks>
/// Planar YUV input takes the driver's packed 4:2:2 path: the picture's samples become its records
/// unchanged except that a zero sample becomes 1, and every packet is complete. Every other input is
/// converted to 8-bit BGR and takes the driver's RGB path: its fixed-point colour conversion (chroma
/// from the first pixel of each pair) and, between key frames, a zero record for every pair whose two
/// pixels repeat the previous picture's. <c>IGC2</c> and <c>IGC4</c> never reset that reference;
/// <c>IGC1</c> and <c>IGC3</c> reset it once a second of stream time (the driver uses the wall clock),
/// or every 25 pictures when the frame rate is unknown.
/// <para/>
/// The fourth byte of 32-bit input with alpha is kept, as the driver keeps it; it is never coded but
/// takes part in the "unchanged pair" comparison.
/// <para/>
/// <c>IGC1</c>/<c>IGC2</c> packets are FastLZ level 2, byte-identical to the driver; <c>IGC3</c>/<c>IGC4</c>
/// are zlib at the smallest-size setting, whose exact bytes depend on the runtime's zlib. A packet is
/// flagged as a key frame exactly when it has no zero record, which is when it decodes on its own.
/// </remarks>
public sealed class IgCodecVideoEncoder : IVideoCodecEncoder<IgCodecVideoEncoder> {

  private static readonly CodecTag _Default = CodecTag.FromCharacters("IGC1");

  private readonly MediaStreamInfo _stream;
  private readonly IgCodecVariant _variant;
  private readonly PackedYuv422Packing _packing;
  private readonly int _width;
  private readonly int _height;
  private readonly int _keyInterval;
  private readonly byte[] _reference;
  private bool _referenceIsRgb = true;
  private long _frames;

  private IgCodecVideoEncoder(MediaStreamInfo stream, CodecTag tag, IgCodecVariant variant, PackedYuv422Packing packing) {
    this._variant = variant;
    this._packing = packing;
    this._width = stream.Width;
    this._height = stream.Height;
    this._reference = new byte[IgCodecPairs.CheckedPixels(stream) * 4];
    var rate = stream.FrameRate.IsKnown && stream.FrameRate.Denominator != 0
      ? (double)stream.FrameRate.Numerator / stream.FrameRate.Denominator : 0;
    this._keyInterval = rate >= 1 && rate < 1000 ? (int)Math.Round(rate) : 25;
    this._stream = new() {
      Index = stream.Index,
      Kind = MediaStreamKind.Video,
      Codec = tag,
      Handler = tag,
      TimeBase = stream.TimeBase,
      FrameRate = stream.FrameRate,
      DeclaredFrameCount = stream.DeclaredFrameCount,
      Width = stream.Width,
      Height = stream.Height,
      // The driver states 16 bits a pixel whatever its input was.
      BitsPerPixel = 16,
      Language = stream.Language,
      Name = stream.Name,
    };
  }

  public static string CodecName => "IgCodec";

  public static CodecTag Codec => _Default;

  public static bool Accepts(MediaStreamInfo stream) => IgCodecVideoDecoder.Accepts(stream);

  /// <summary>Encodes as the variant the stream names, or <c>IGC1</c> when it names none.</summary>
  public static IgCodecVideoEncoder Create(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);

    if (stream.Kind != MediaStreamKind.Video)
      throw new NotSupportedException("IgCodec can only encode a video stream.");
    var named = IgCodecVariant.Of(stream.Codec.ToString());
    var tag = named == null ? _Default : CodecTag.FromCharacters(stream.Codec.ToString().ToUpperInvariant());
    return new(stream, tag, named ?? IgCodecVariant.Of("IGC1")!.Value,
      PackedYuv422Packing.For(stream, PackedYuv422Order.CbLumaCrLuma, "IgCodec"));
  }

  public MediaStreamInfo DescribeStream() => this._stream;

  public bool TryEncode(RawImage frame, long? presentationTimestamp, out CodedPacket packet) {
    ArgumentNullException.ThrowIfNull(frame);
    if (frame.Width != this._width || frame.Height != this._height)
      throw new InvalidDataException(
        $"IgCodec geometry is fixed at {this._width}x{this._height}; received {frame.Width}x{frame.Height}.");
    if (!frame.HasEnoughPixelData)
      throw new InvalidDataException("The source RawImage does not contain enough pixel data for its declared format and dimensions.");

    var records = _IsPlanarYuv(frame.Format) ? this._Packed(frame) : this._Rgb(frame);
    ++this._frames;
    var isKeyFrame = !_HasZeroRecord(records);

    packet = new(
      this._stream.Index,
      this._variant.Zlib ? _Deflate(records) : _FastLz(records),
      PresentationTimestamp: presentationTimestamp,
      DecodeTimestamp: presentationTimestamp,
      Duration: 1,
      IsKeyFrame: isKeyFrame);
    return true;
  }

  private static bool _IsPlanarYuv(PixelFormat format) => format.ToString().StartsWith("Yuv", StringComparison.Ordinal);

  /// <summary>Whether a record list holds an "unchanged" record (as opposed to zero samples, which never occur).</summary>
  private static bool _HasZeroRecord(ReadOnlySpan<byte> records) {
    for (var at = 0; at < records.Length; at += records[at] == 0 ? 1 : IgCodecPairs.RECORD_BYTES)
      if (records[at] == 0)
        return true;
    return false;
  }

  private byte[] _Packed(RawImage frame) {
    var topDown = this._packing.Pack(this._packing.PlanesOf(frame));
    var stride = this._width * 2;
    var records = new byte[topDown.Length];
    for (var row = 0; row < this._height; ++row)
      topDown.AsSpan((this._height - 1 - row) * stride, stride).CopyTo(records.AsSpan(row * stride));
    for (var i = 0; i < records.Length; ++i)
      if (records[i] == 0)
        records[i] = 1;

    // The next RGB picture must not mark pairs against a reference the decoder no longer holds.
    this._referenceIsRgb = false;
    return records;
  }

  private byte[] _Rgb(RawImage frame) {
    var bgra = PixelConverter.Convert(frame, PixelFormat.Bgra32).PixelData;
    // The driver sees 32-bit input with its fourth byte and widens 24-bit input with a zero one; the
    // fourth byte is never coded but takes part in the "unchanged pair" comparison.
    var keepAlpha = frame.Format is PixelFormat.Bgra32 or PixelFormat.Rgba32 or PixelFormat.Argb32;
    var stride = this._width * 4;
    var current = new byte[this._reference.Length];
    for (var row = 0; row < this._height; ++row) {
      var source = bgra.AsSpan((this._height - 1 - row) * stride, stride);
      var target = current.AsSpan(row * stride, stride);
      source.CopyTo(target);
      if (!keepAlpha)
        for (var x = 3; x < stride; x += 4)
          target[x] = 0;
    }

    var key = !this._referenceIsRgb || this._variant.PeriodicKeyFrames && this._frames % this._keyInterval == 0;
    this._referenceIsRgb = true;
    if (key) {
      for (var i = 0; i < current.Length; ++i)
        if (current[i] == 0)
          current[i] = 1;
      current.CopyTo(this._reference, 0);
    } else
      for (var at = 0; at < current.Length; at += 8) {
        var pair = current.AsSpan(at, 8);
        if (pair[0] == 0)
          pair[0] = 1;
        if (pair[4] == 0 && pair[5] == 0 && pair[6] == 0 && pair[7] == 0)
          pair[4] = 1;
        var previous = this._reference.AsSpan(at, 8);
        if (pair.SequenceEqual(previous))
          pair.Clear();
        else
          pair.CopyTo(previous);
      }

    var records = new byte[current.Length / 2];
    var length = 0;
    for (var at = 0; at < current.Length; at += 8)
      if (IgCodecPairs.TryPack(current.AsSpan(at, 4), current.AsSpan(at + 4, 4), records.AsSpan(length, IgCodecPairs.RECORD_BYTES)))
        length += IgCodecPairs.RECORD_BYTES;
      else
        records[length++] = 0;
    return records[..length];
  }

  private static byte[] _FastLz(ReadOnlySpan<byte> records) {
    var output = new byte[FastLz.MaxCompressedLength(records.Length)];
    return output[..FastLz.Compress(records, output, 2)];
  }

  private static byte[] _Deflate(ReadOnlySpan<byte> records) {
    using var target = new MemoryStream();
    using (var zlib = new ZLibStream(target, CompressionLevel.SmallestSize, leaveOpen: true))
      zlib.Write(records);
    return target.ToArray();
  }
}
