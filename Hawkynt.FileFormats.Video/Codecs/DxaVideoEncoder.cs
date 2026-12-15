using System;
using System.Buffers.Binary;
using System.IO;
using System.IO.Compression;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>Encodes independently decodable, zlib-compressed DXA palette frames.</summary>
[VerifiedBy(ConformanceOracle.None)]
public sealed class DxaVideoEncoder : IVideoCodecEncoder<DxaVideoEncoder> {

  private readonly MediaStreamInfo _stream;

  private DxaVideoEncoder(MediaStreamInfo stream) {
    var timeBase = stream.FrameRate.IsKnown ? new Rational(stream.FrameRate.Denominator, stream.FrameRate.Numerator)
      : stream.TimeBase.IsKnown ? stream.TimeBase : new Rational(1, 10);
    this._stream = new() {
      Index = stream.Index, Kind = MediaStreamKind.Video, Codec = Codec,
      Width = stream.Width, Height = stream.Height, BitsPerPixel = 8,
      TimeBase = timeBase, FrameRate = new(timeBase.Denominator, timeBase.Numerator),
      DeclaredFrameCount = stream.DeclaredFrameCount,
    };
  }

  public static string CodecName => DxaVideoDecoder.CodecName;
  public static CodecTag Codec => CodecTag.FromCharacters("DEXA");

  public static DxaVideoEncoder Create(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    if (!DxaVideoDecoder.Accepts(stream) || stream.Width is <= 0 or > 2048 || stream.Height is <= 0 or > 2048
        || (stream.Width & 3) != 0 || (stream.Height & 3) != 0)
      throw new NotSupportedException("DXA encoding requires DEXA video and complete 4x4 blocks up to 2048 pixels per axis.");
    return new(stream);
  }

  public MediaStreamInfo DescribeStream() => this._stream;

  public bool TryEncode(RawImage frame, long? presentationTimestamp, out CodedPacket packet) {
    ArgumentNullException.ThrowIfNull(frame);
    if (frame.Width != this._stream.Width || frame.Height != this._stream.Height || !frame.HasEnoughPixelData)
      throw new InvalidDataException("DXA picture does not match the stream geometry.");
    var pixels = frame.Width * frame.Height;
    var bgra = frame.ToBgra32();
    for (var i = 3; i < pixels * 4; i += 4)
      if (bgra[i] != 255)
        throw new NotSupportedException("DXA has no alpha channel.");
    var palette = ColorQuantizer.Quantize(bgra, pixels, 256);
    var indices = ColorQuantizer.PackIndices(palette.Indices, PixelFormat.Indexed8);

    using var compressed = new MemoryStream();
    using (var zlib = new ZLibStream(compressed, CompressionLevel.Optimal, leaveOpen: true))
      zlib.Write(indices);
    var data = new byte[checked(781 + (int)compressed.Length)];
    "CMAP"u8.CopyTo(data);
    palette.Palette.CopyTo(data, 4);
    "FRAM"u8.CopyTo(data.AsSpan(772));
    data[776] = 2;
    BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(777), (uint)compressed.Length);
    compressed.GetBuffer().AsSpan(0, (int)compressed.Length).CopyTo(data.AsSpan(781));
    packet = new(this._stream.Index, data, presentationTimestamp, presentationTimestamp, 1, true);
    return true;
  }
}
