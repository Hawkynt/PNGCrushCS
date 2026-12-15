using System;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>Encodes independent Auravision AURA pictures in differential YUV 4:1:1.</summary>
/// <remarks>
/// Uses two identical tables of sixteen equally spaced differences. On the subsampled grid every
/// sample is rounded to a multiple of sixteen (maximum absolute error 15); modulo-byte differences
/// between those reconstructed values are exactly representable. Chroma resampling and RGB
/// conversion are additional losses. See the AURA specification in codec-notes.md.
/// </remarks>
[VerifiedBy(ConformanceOracle.FFmpeg)]
public sealed class AuraVideoEncoder : IVideoCodecEncoder<AuraVideoEncoder> {

  private static readonly CodecTag _Tag = CodecTag.FromCharacters("AURA");
  private readonly MediaStreamInfo _stream;

  private AuraVideoEncoder(MediaStreamInfo stream) {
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
  }

  public static string CodecName => AuraVideoDecoder.CodecName;
  public static CodecTag Codec => _Tag;

  public static AuraVideoEncoder Create(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    if (stream.Kind != MediaStreamKind.Video)
      throw new NotSupportedException("AURA can only encode video.");
    _ = CreativeYuvVideoDecoder.CreateShared(stream, aura: true);
    return new(stream);
  }

  public bool TryEncode(RawImage frame, long? presentationTimestamp, out CodedPacket packet) {
    ArgumentNullException.ThrowIfNull(frame);
    var width = this._stream.Width;
    var height = this._stream.Height;
    if (frame.Width != width || frame.Height != height || !frame.HasEnoughPixelData)
      throw new InvalidDataException("AURA frame has invalid geometry or insufficient pixel data.");

    var (luma, cb, cr) = Yuv411Planes.FromImage(frame);
    var groups = width / 4;
    var data = new byte[48 + groups * height * 3];
    "YUV411"u8.CopyTo(data);
    for (var i = 0; i < 16; ++i)
      data[16 + i] = data[32 + i] = (byte)(i << 4);

    var at = 48;
    for (var row = 0; row < height; ++row) {
      var y = row * width;
      var c = row * groups;
      var yPred = 0;
      var uPred = 0;
      var vPred = 0;

      for (var group = 0; group < groups; ++group) {
        var u = _Index(cb[c + group], ref uPred, group == 0);
        var y0 = _Index(luma[y++], ref yPred, group == 0);
        var v = _Index(cr[c + group], ref vPred, group == 0);
        var y1 = _Index(luma[y++], ref yPred);
        var y2 = _Index(luma[y++], ref yPred);
        var y3 = _Index(luma[y++], ref yPred);
        data[at++] = (byte)((u << 4) | y0);
        data[at++] = (byte)((v << 4) | y1);
        data[at++] = (byte)((y3 << 4) | y2);
      }
    }

    packet = new(this._stream.Index, data, PresentationTimestamp: presentationTimestamp,
      DecodeTimestamp: presentationTimestamp, Duration: 1, IsKeyFrame: true);
    return true;
  }

  private static int _Index(byte sample, ref int predictor, bool seed = false) {
    var value = Math.Min(15, (sample + 8) >> 4);
    var index = seed ? value : (value - predictor) & 15;
    predictor = value;
    return index;
  }

  public MediaStreamInfo DescribeStream() => this._stream;
}
