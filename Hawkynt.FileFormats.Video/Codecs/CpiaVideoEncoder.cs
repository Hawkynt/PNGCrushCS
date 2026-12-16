using System;
using System.Buffers.Binary;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>Writes independent, uncompressed CPiA 4:2:0 YUYV pictures.</summary>
/// <remarks>Native 4:2:0 samples are preserved; other inputs use the existing planar YUV conversion.
/// FFmpeg interoperability is covered by a forced-decoder test, pending execution.</remarks>
public sealed class CpiaVideoEncoder : IVideoCodecEncoder<CpiaVideoEncoder> {

  private static readonly CodecTag _Tag = CodecTag.FromCharacters("CPIA");
  private readonly MediaStreamInfo _stream;
  private readonly Yuv420Packing _packing;

  private CpiaVideoEncoder(MediaStreamInfo stream) {
    this._packing = Yuv420Packing.For(stream, Yuv420Order.PlanarCbCr, CodecName);
    this._stream = new() {
      Index = stream.Index, Kind = MediaStreamKind.Video, Codec = _Tag, Handler = _Tag,
      CodecId = "V_MS/VFW/FOURCC", Width = stream.Width, Height = stream.Height,
      BitsPerPixel = 12, TimeBase = stream.TimeBase, FrameRate = stream.FrameRate,
      DeclaredFrameCount = stream.DeclaredFrameCount, Language = stream.Language, Name = stream.Name,
    };
  }

  public static string CodecName => CpiaVideoDecoder.CodecName;
  public static CodecTag Codec => _Tag;

  public static CpiaVideoEncoder Create(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    if (stream.Kind != MediaStreamKind.Video)
      throw new NotSupportedException("CPiA can only encode video.");
    CpiaVideoDecoder.ValidateGeometry(stream);
    if (stream.Width % 8 != 0 || stream.Height % 4 != 0)
      throw new NotSupportedException("CPiA writer requires ROI dimensions divisible by eight and four.");
    return new(stream);
  }

  public MediaStreamInfo DescribeStream() => this._stream;

  public bool TryEncode(RawImage frame, long? presentationTimestamp, out CodedPacket packet) {
    ArgumentNullException.ThrowIfNull(frame);
    var width = this._stream.Width;
    var height = this._stream.Height;
    if (frame.Width != width || frame.Height != height || !frame.HasEnoughPixelData)
      throw new InvalidDataException("CPiA source geometry or pixel buffer does not match the stream.");

    var planes = this._packing.PlanesOf(frame);
    var luma = width * height;
    var chroma = luma / 4;
    var data = new byte[64 + luma + 2 * chroma + 3 * height + 4];
    data[0] = 0x19;
    data[1] = 0x68;
    data[16] = (byte)(width <= 176 && height <= 144 ? 0 : 1);
    data[25] = (byte)(width / 8);
    data[27] = (byte)(height / 4);

    var pos = 64;
    for (var y = 0; y < height; ++y) {
      var hasChroma = (y & 1) == 0;
      BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(pos), (ushort)(width * (hasChroma ? 2 : 1) + 1));
      pos += 2;
      if (hasChroma) {
        for (var x = 0; x < width; x += 2) {
          var yi = y * width + x;
          var ci = y / 2 * (width / 2) + x / 2;
          data[pos++] = planes[yi];
          data[pos++] = planes[luma + ci];
          data[pos++] = planes[yi + 1];
          data[pos++] = planes[luma + chroma + ci];
        }
      } else {
        planes.AsSpan(y * width, width).CopyTo(data.AsSpan(pos, width));
        pos += width;
      }

      data[pos++] = 0xfd;
    }

    data.AsSpan(pos, 4).Fill(0xff);
    packet = new(this._stream.Index, data, presentationTimestamp, presentationTimestamp, Duration: 1, IsKeyFrame: true);
    return true;
  }
}
