using System;
using System.IO;
using FileFormat.Core;
using FileFormat.Jpeg;

namespace FileFormat.Codecs;

/// <summary>Writes the fixed-table 4:2:0 SP5X profile using the managed JPEG encoder.</summary>
[VerifiedBy(ConformanceOracle.FFmpeg)]
public sealed class SunplusJpegVideoEncoder : IVideoCodecEncoder<SunplusJpegVideoEncoder> {
  private static readonly CodecTag _codec = CodecTag.FromCharacters("SP54");
  private readonly MediaStreamInfo _stream;
  private readonly int[][] _quantTables = SunplusJpegScan.QuantTablesNatural();

  private SunplusJpegVideoEncoder(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    if (stream.Kind != MediaStreamKind.Video)
      throw new NotSupportedException("Sunplus JPEG can only encode video.");
    SunplusJpegScan.ValidateGeometry(stream.Width, stream.Height);
    this._stream = new() {
      Index = stream.Index, Kind = MediaStreamKind.Video, Codec = _codec, Handler = _codec,
      Width = stream.Width, Height = stream.Height, BitsPerPixel = 12,
      TimeBase = stream.TimeBase, FrameRate = stream.FrameRate,
      DeclaredFrameCount = stream.DeclaredFrameCount, Language = stream.Language, Name = stream.Name,
    };
  }

  public static string CodecName => SunplusJpegVideoDecoder.CodecName;
  public static CodecTag Codec => _codec;
  public static SunplusJpegVideoEncoder Create(MediaStreamInfo stream) => new(stream);
  public MediaStreamInfo DescribeStream() => this._stream;

  public bool TryEncode(RawImage frame, long? presentationTimestamp, out CodedPacket packet) {
    ArgumentNullException.ThrowIfNull(frame);
    if (frame.Width != this._stream.Width || frame.Height != this._stream.Height || !frame.HasEnoughPixelData)
      throw new InvalidDataException("Sunplus JPEG frame geometry or pixel data does not match the stream.");
    var jpeg = JpegManagedEncoder.Encode(frame.ToRgb24(), frame.Width, frame.Height, 60,
      JpegMode.Baseline, JpegSubsampling.Chroma420, optimizeHuffman: false, isGrayscale: false,
      quantTablesNatural: this._quantTables);
    packet = new(this._stream.Index, SunplusJpegScan.FromJpeg(jpeg), presentationTimestamp,
      presentationTimestamp, IsKeyFrame: true);
    return true;
  }
}
