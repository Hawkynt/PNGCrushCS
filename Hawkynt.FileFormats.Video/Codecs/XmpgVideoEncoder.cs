using System;
using System.Collections.Generic;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>Writes independent MPEG-1 intra pictures under the Xing XMPG FourCC.</summary>
/// <remarks>
/// Each packet is a complete elementary sequence, with no predicted pictures or timestamp reordering.
/// The coding is lossy. FFmpeg reads what it writes; no original Xing decoder has been run against
/// it. See Codecs/Mpeg/Xmpg.md.
/// </remarks>
[VerifiedBy(ConformanceOracle.FFmpeg)]
public sealed class XmpgVideoEncoder : IVideoCodecEncoder<XmpgVideoEncoder> {

  private static readonly CodecTag _Tag = CodecTag.FromCharacters("XMPG");
  private readonly Mpeg1VideoEncoder _mpeg;
  private readonly MediaStreamInfo _stream;
  private bool _finished;

  private XmpgVideoEncoder(MediaStreamInfo stream) {
    this._mpeg = Mpeg1VideoEncoder.Create(stream);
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
      BitsPerPixel = 12,
      Language = stream.Language,
      Name = stream.Name,
    };
  }

  public static string CodecName => XmpgVideoDecoder.CodecName;
  public static CodecTag Codec => _Tag;

  public static XmpgVideoEncoder Create(MediaStreamInfo stream) {
    if (!XmpgVideoDecoder.Accepts(stream))
      throw new NotSupportedException($"XMPG cannot encode stream '{stream.Codec}'.");

    return new(stream);
  }

  public bool TryEncode(RawImage frame, long? presentationTimestamp, out CodedPacket packet) {
    if (this._finished)
      throw new InvalidOperationException("This XMPG encoder has already been flushed.");

    var duration = VideoTiming.FrameDurationIn(this._stream.FrameRate, this._stream.TimeBase);
    packet = new(this._stream.Index, this._mpeg.EncodeIndependentPicture(frame),
      PresentationTimestamp: presentationTimestamp, DecodeTimestamp: presentationTimestamp,
      Duration: duration > 0 ? duration : null, IsKeyFrame: true);
    return true;
  }

  public IEnumerable<CodedPacket> Flush() {
    this._finished = true;
    return [];
  }

  public MediaStreamInfo DescribeStream() => this._stream;
}
