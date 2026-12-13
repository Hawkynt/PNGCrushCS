using System;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;
using FileFormat.Jpeg;

namespace FileFormat.Codecs;

/// <summary>Stacks consecutive frames and encodes each stack with the managed baseline JPEG writer.</summary>
// No VerifiedBy claim until the external oracle test has run successfully.
public sealed class SmvVideoEncoder : IVideoCodecEncoder<SmvVideoEncoder> {

  private readonly MediaStreamInfo _stream;
  private readonly int _group;
  private readonly int _frameBytes;
  private readonly byte[] _stack;
  private readonly Queue<CodedPacket> _ready = new();
  private int _filled;
  private long _ordinal;
  private bool _finished;

  private SmvVideoEncoder(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    this._group = SmvJpegLayout.GroupSize(stream, allowDefault: true);
    SmvJpegLayout.ValidateGeometry(stream.Width, stream.Height, this._group);
    var rate = stream.FrameRate.IsKnown ? stream.FrameRate : new Rational(15, 1);
    if (rate.Numerator <= 0 || rate.Denominator <= 0 || rate.Numerator % rate.Denominator != 0
        || rate.Numerator / rate.Denominator > SmvJpegLayout.MaxU24)
      throw new NotSupportedException("SMV requires a positive integer frame rate.");
    var fps = rate.Numerator / rate.Denominator;
    this._stream = new() {
      Index = stream.Index, Kind = MediaStreamKind.Video, Codec = Codec, Handler = Codec, CodecId = "smvjpeg",
      Width = stream.Width, Height = stream.Height, FrameRate = new(fps, 1), TimeBase = new(1, fps),
      CodecPrivateData = SmvJpegLayout.Extra(this._group),
    };
    this._frameBytes = checked(stream.Width * stream.Height * 3);
    this._stack = new byte[checked(this._frameBytes * this._group)];
  }

  public static string CodecName => SmvVideoDecoder.CodecName;
  public static CodecTag Codec => SmvJpegLayout.Tag;
  public static bool Accepts(MediaStreamInfo stream) => SmvVideoDecoder.Accepts(stream);
  public static SmvVideoEncoder Create(MediaStreamInfo stream) => new(stream);
  public MediaStreamInfo DescribeStream() => this._stream;

  public bool TryEncode(RawImage frame, long? presentationTimestamp, out CodedPacket packet) {
    ArgumentNullException.ThrowIfNull(frame);
    if (this._finished)
      throw new InvalidOperationException("SMV encoder has been flushed.");
    if (frame.Width != this._stream.Width || frame.Height != this._stream.Height || !frame.HasEnoughPixelData)
      throw new InvalidDataException("SMV encoder received a picture with invalid dimensions or pixels.");
    if (presentationTimestamp is { } pts && pts != this._ordinal + this._filled)
      throw new InvalidDataException("SMV requires contiguous frame-ordinal timestamps starting at zero.");
    if (this._ordinal + this._filled >= SmvJpegLayout.MaxU24)
      throw new InvalidDataException("SMV frame count exceeds the 24-bit header field.");

    frame.ToRgb24().AsSpan(0, this._frameBytes).CopyTo(this._stack.AsSpan(this._filled * this._frameBytes));
    if (++this._filled == this._group)
      this._EmitGroup();
    return this._ready.TryDequeue(out packet);
  }

  private void _EmitGroup() {
    // Pad the final group with the last actual picture; the file header excludes the padding.
    for (var i = this._filled; i < this._group; ++i)
      this._stack.AsSpan((this._filled - 1) * this._frameBytes, this._frameBytes)
        .CopyTo(this._stack.AsSpan(i * this._frameBytes, this._frameBytes));

    var image = new RawImage {
      Width = this._stream.Width, Height = this._stream.Height * this._group,
      Format = PixelFormat.Rgb24, PixelData = this._stack,
    };
    var jpeg = FormatIO.Encode<JpegFile>(image);
    SmvJpegLayout.ValidateJpeg(jpeg, this._stream.Width, this._stream.Height, this._group, this._filled);
    for (var i = 0; i < this._filled; ++i) {
      var ordinal = this._ordinal++;
      this._ready.Enqueue(new(this._stream.Index, jpeg, ordinal, ordinal, 1, IsKeyFrame: true));
    }
    this._filled = 0;
  }

  public IEnumerable<CodedPacket> Flush() {
    if (!this._finished) {
      this._finished = true;
      if (this._filled != 0)
        this._EmitGroup();
    }
    while (this._ready.TryDequeue(out var packet))
      yield return packet;
  }
}
