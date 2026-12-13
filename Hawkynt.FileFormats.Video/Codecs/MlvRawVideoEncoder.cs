using System;
using System.Buffers.Binary;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>Encodes right-justified CFA samples into Canon's little-endian packed Bayer words.</summary>
public sealed class MlvRawVideoEncoder : IVideoCodecEncoder<MlvRawVideoEncoder> {
  private readonly MediaStreamInfo _stream;
  private readonly int _stride;

  private MlvRawVideoEncoder(MediaStreamInfo stream, int stride) {
    this._stream = stream;
    this._stride = stride;
  }

  public static string CodecName => MlvRawVideoDecoder.CodecName;
  public static CodecTag Codec => MlvRawVideoDecoder.RawTag;

  public static bool Accepts(MediaStreamInfo stream) => stream.Kind == MediaStreamKind.Video && stream.Codec == Codec;

  public static MlvRawVideoEncoder Create(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    var depth = stream.BitsPerPixel == 0 ? 14 : stream.BitsPerPixel;
    var rowBits = (long)stream.Width * depth;
    if (!Accepts(stream) || depth is not (10 or 12 or 14 or 16) || stream.Width <= 0 || stream.Height <= 0
        || stream.Width > ushort.MaxValue || stream.Height > ushort.MaxValue || rowBits % 16 != 0
        || rowBits / 8 * stream.Height > int.MaxValue || (long)stream.Width * stream.Height > int.MaxValue / 3)
      throw new NotSupportedException("Packed MLV encoding requires 10-, 12-, 14- or 16-bit word-aligned Bayer rows.");
    if (!stream.CodecPrivateData.IsEmpty)
      throw new NotSupportedException("Re-encoding with existing MLV calibration is not supported; remux to preserve it.");
    return new(new() {
      Index = stream.Index, Kind = MediaStreamKind.Video, Codec = Codec, Width = stream.Width, Height = stream.Height,
      BitsPerPixel = depth, TimeBase = stream.TimeBase, FrameRate = stream.FrameRate, DeclaredFrameCount = stream.DeclaredFrameCount,
      Language = stream.Language, Name = stream.Name,
    }, (int)(rowBits / 8));
  }

  public MediaStreamInfo DescribeStream() => this._stream;

  public bool TryEncode(RawImage frame, long? presentationTimestamp, out CodedPacket packet) {
    ArgumentNullException.ThrowIfNull(frame);
    var width = this._stream.Width;
    var height = this._stream.Height;
    var depth = this._stream.BitsPerPixel;
    if (frame.Width != width || frame.Height != height || !frame.HasEnoughPixelData)
      throw new InvalidDataException("Invalid MLV source frame geometry or sample buffer.");

    var isCfa = frame.Format == PixelFormat.Cfa16;
    if (isCfa && frame.CfaInfo != new RawCfaInfo(RawCfaPattern.Rggb, depth))
      throw new NotSupportedException("Packed MLV encoder requires matching RGGB CFA phase and bit depth.");
    // RGB inputs produce a synthetic mosaic, never recovered original sensor data.
    var source = isCfa ? frame.PixelData : frame.ToRgb24();
    var output = new byte[checked(this._stride * height)];
    var mask = (1u << depth) - 1;
    for (var y = 0; y < height; ++y) {
      uint reservoir = 0;
      var bits = 0;
      var at = y * this._stride;
      for (var x = 0; x < width; ++x) {
        var index = y * width + x;
        var channel = (y & 1) + (x & 1);
        uint value = isCfa ? BinaryPrimitives.ReadUInt16LittleEndian(source.AsSpan(index * 2))
          : (source[index * 3 + channel] * mask + 127) / 255;
        if (value > mask)
          throw new InvalidDataException("CFA sample exceeds declared MLV precision.");
        reservoir = (reservoir << depth) | value;
        bits += depth;
        if (bits < 16)
          continue;
        bits -= 16;
        BinaryPrimitives.WriteUInt16LittleEndian(output.AsSpan(at), (ushort)(reservoir >> bits));
        at += 2;
      }
    }
    packet = new(this._stream.Index, output, presentationTimestamp, presentationTimestamp, 1, true);
    return true;
  }
}
