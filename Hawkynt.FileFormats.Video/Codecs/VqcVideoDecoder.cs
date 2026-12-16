using System;
using FileFormat.Codecs.Vqc;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>Decodes ViewQuest VQC1/VQC2 subversion 5 into native 8-bit YUV 4:2:0 planes.</summary>
public sealed class VqcVideoDecoder : IVideoCodecDecoder<VqcVideoDecoder> {
  private static readonly CodecTag _Vqc1 = CodecTag.FromCharacters("VQC1");
  private static readonly CodecTag _Vqc2 = CodecTag.FromCharacters("VQC2");
  private readonly int _width;
  private readonly int _height;

  private VqcVideoDecoder(int width, int height) {
    _ = VqcCoding.FrameSize(width, height);
    this._width = width;
    this._height = height;
  }

  public static string CodecName => "ViewQuest VQC";
  public static bool Accepts(MediaStreamInfo stream) => stream.Kind == MediaStreamKind.Video
    && (stream.Codec.EqualsIgnoringCase(_Vqc1) || stream.Codec.EqualsIgnoringCase(_Vqc2));

  public static VqcVideoDecoder Create(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    if (!Accepts(stream))
      throw new NotSupportedException("VQC requires a VQC1 or VQC2 video stream.");
    return new(stream.Width, stream.Height);
  }

  public bool TryDecode(CodedPacket packet, out RawImage frame) {
    if (packet.Data.IsEmpty) {
      frame = null!;
      return false;
    }
    frame = new() {
      Width = this._width, Height = this._height, Format = PixelFormat.Yuv420P8,
      PixelData = VqcCoding.Decode(packet.Data.Span, this._width, this._height),
    };
    return true;
  }
}
