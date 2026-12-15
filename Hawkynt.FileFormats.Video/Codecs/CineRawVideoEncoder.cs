using System;
using System.Buffers.Binary;
using System.IO;
using FileFormat.Cine;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>Writes native uncompressed Phantom Cine mono or matching Bayer samples.</summary>
public sealed class CineRawVideoEncoder : IVideoCodecEncoder<CineRawVideoEncoder> {

  private readonly MediaStreamInfo _stream;
  private readonly int _depth;
  private readonly RawCfaInfo? _cfa;
  private readonly int _length;

  private CineRawVideoEncoder(MediaStreamInfo stream) {
    if (stream.Width <= 0 || stream.Height <= 0 || stream.Index != 0)
      throw new InvalidDataException("Cine requires positive geometry and video stream zero.");
    var rate = stream.FrameRate;
    if (rate.Numerator <= 0 || rate.Denominator != 1 || rate.Numerator > uint.MaxValue)
      throw new NotSupportedException("Cine encoding requires a positive integer frame rate.");

    this._depth = stream.BitsPerPixel == 0 ? 8 : stream.BitsPerPixel;
    uint cfa = 0;
    if (!stream.CodecPrivateData.IsEmpty) {
      var config = stream.CodecPrivateData.Span;
      if (config.Length != 20 || CineContainer._U32(config, 4) != 0)
        throw new NotSupportedException("Cine encoding only writes unpacked samples.");
      cfa = CineContainer._U32(config, 8);
      this._depth = CineContainer._U16(config, 2);
    }
    if (this._depth is not (8 or 16))
      throw new NotSupportedException("Cine encoding supports 8/16-bit mono or Bayer.");

    if (cfa != 0) {
      var pattern = cfa switch {
        3 => RawCfaPattern.Gbrg,
        4 => RawCfaPattern.Rggb,
        5 => RawCfaPattern.Grbg,
        6 => RawCfaPattern.Bggr,
        _ => throw new NotSupportedException($"Cine CFA layout {cfa:X8} is unsupported for encoding."),
      };
      this._cfa = new(pattern, this._depth);
    }

    this._stream = CineContainer.CreateRawStream(stream.Width, stream.Height, this._depth, (uint)rate.Numerator, cfa);
    this._length = checked(stream.Width * stream.Height * (this._depth / 8));
  }

  public static string CodecName => CineRawVideoDecoder.CodecName;
  public static CodecTag Codec => CineContainer.RawCodec;

  public static CineRawVideoEncoder Create(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    return new(stream);
  }

  public MediaStreamInfo DescribeStream() => this._stream;

  public bool TryEncode(RawImage frame, long? presentationTimestamp, out CodedPacket packet) {
    ArgumentNullException.ThrowIfNull(frame);
    if (frame.Width != this._stream.Width || frame.Height != this._stream.Height || !frame.HasEnoughPixelData)
      throw new InvalidDataException("Cine source image does not match its stream geometry.");

    var data = new byte[this._length];
    if (this._cfa is { } cfa) {
      if (frame.Format != PixelFormat.Cfa16 || frame.CfaInfo is not { } source
          || source.Pattern != cfa.Pattern || source.BitDepth > this._depth)
        throw new NotSupportedException("Cine CFA encoding needs matching Bayer phase and sufficient storage depth.");
      if (this._depth == 16)
        frame.PixelData.AsSpan(0, data.Length).CopyTo(data);
      else
        for (var i = 0; i < data.Length; ++i)
          data[i] = checked((byte)BinaryPrimitives.ReadUInt16LittleEndian(frame.PixelData.AsSpan(i * 2)));
    } else {
      var format = this._depth == 8 ? PixelFormat.Gray8 : PixelFormat.Gray16;
      var gray = frame.Format == format ? frame : FastRawImageConverter.Convert(frame, format);
      if (this._depth == 8)
        gray.PixelData.AsSpan(0, data.Length).CopyTo(data);
      else
        for (var i = 0; i < data.Length; i += 2)
          BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(i), BinaryPrimitives.ReadUInt16BigEndian(gray.PixelData.AsSpan(i)));
    }

    packet = new(0, data, presentationTimestamp, presentationTimestamp, Duration: 1, IsKeyFrame: true);
    return true;
  }
}
