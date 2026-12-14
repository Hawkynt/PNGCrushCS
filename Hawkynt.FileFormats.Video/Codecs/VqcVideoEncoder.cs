using System;
using System.Buffers.Binary;
using System.IO;
using FileFormat.Codecs.Vqc;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>Encodes independent ViewQuest VQC1 or VQC2 frames with unit-scale quantisation.</summary>
/// <remarks>Lossy. FFmpeg has a decoder but no encoder; it decodes what this writes to the planes this package's decoder produces.</remarks>
[VerifiedBy(ConformanceOracle.FFmpeg)]
public sealed class VqcVideoEncoder : IVideoCodecEncoder<VqcVideoEncoder> {
  private static readonly CodecTag _Vqc1 = CodecTag.FromCharacters("VQC1");
  private static readonly CodecTag _Vqc2 = CodecTag.FromCharacters("VQC2");
  private readonly MediaStreamInfo _stream;
  private readonly Yuv420Packing _packing;

  private VqcVideoEncoder(MediaStreamInfo requested) {
    _ = VqcCoding.FrameSize(requested.Width, requested.Height);
    var tag = requested.Codec.EqualsIgnoringCase(_Vqc2) ? _Vqc2 : _Vqc1;
    var format = new byte[40];
    BinaryPrimitives.WriteInt32LittleEndian(format, 40);
    BinaryPrimitives.WriteInt32LittleEndian(format.AsSpan(4), requested.Width);
    BinaryPrimitives.WriteInt32LittleEndian(format.AsSpan(8), requested.Height);
    BinaryPrimitives.WriteInt16LittleEndian(format.AsSpan(12), 1);
    BinaryPrimitives.WriteInt16LittleEndian(format.AsSpan(14), 12);
    (tag.EqualsIgnoringCase(_Vqc2) ? "VQC2"u8 : "VQC1"u8).CopyTo(format.AsSpan(16));
    this._stream = new() {
      Index = requested.Index, Kind = MediaStreamKind.Video, Codec = tag, Handler = tag,
      CodecId = "V_MS/VFW/FOURCC", CodecPrivateData = format,
      Width = requested.Width, Height = requested.Height, BitsPerPixel = 12,
      TimeBase = requested.TimeBase, FrameRate = requested.FrameRate,
      DeclaredFrameCount = requested.DeclaredFrameCount, Language = requested.Language, Name = requested.Name,
    };
    this._packing = Yuv420Packing.For(this._stream, Yuv420Order.PlanarCbCr, "VQC");
  }

  public static string CodecName => "ViewQuest VQC";
  public static CodecTag Codec => _Vqc1;
  public static bool Accepts(MediaStreamInfo stream) => VqcVideoDecoder.Accepts(stream);

  public static VqcVideoEncoder Create(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    if (stream.Kind != MediaStreamKind.Video)
      throw new NotSupportedException("VQC can only encode a video stream.");
    return new(stream);
  }

  public MediaStreamInfo DescribeStream() => this._stream;

  public bool TryEncode(RawImage frame, long? presentationTimestamp, out CodedPacket packet) {
    ArgumentNullException.ThrowIfNull(frame);
    if (frame.Width != this._stream.Width || frame.Height != this._stream.Height || !frame.HasEnoughPixelData)
      throw new InvalidDataException("VQC source frame has incorrect dimensions or incomplete pixel data.");
    var data = VqcCoding.Encode(this._packing.PlanesOf(frame), frame.Width, frame.Height,
      this._stream.Codec.EqualsIgnoringCase(_Vqc2));
    packet = new(this._stream.Index, data, PresentationTimestamp: presentationTimestamp,
      DecodeTimestamp: presentationTimestamp, Duration: 1, IsKeyFrame: true);
    return true;
  }
}
