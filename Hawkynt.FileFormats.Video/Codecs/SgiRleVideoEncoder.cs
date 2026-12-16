using System;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>Encodes independent SGI RLE eight-bit pictures, quantizing RGB to RBG323.</summary>
/// <remarks>Lossless at native precision. The packet grammar is the inverse of <see cref="SgiRleVideoDecoder"/>.</remarks>
[VerifiedBy(ConformanceOracle.FFmpeg)]
public sealed class SgiRleVideoEncoder : IVideoCodecEncoder<SgiRleVideoEncoder> {
  private readonly MediaStreamInfo _stream;
  private SgiRleVideoEncoder(MediaStreamInfo stream) {
    this._stream = new() {
      Index = stream.Index, Kind = MediaStreamKind.Video, Codec = Codec, Handler = Codec,
      Width = stream.Width, Height = stream.Height, BitsPerPixel = 8,
      TimeBase = stream.TimeBase, FrameRate = stream.FrameRate, DeclaredFrameCount = stream.DeclaredFrameCount,
      Language = stream.Language, Name = stream.Name,
    };
  }

  public static string CodecName => SgiRleVideoDecoder.CodecName;
  public static CodecTag Codec => CodecTag.FromCharacters("rle1");

  public static bool Accepts(MediaStreamInfo stream) => SgiRleVideoDecoder.Accepts(stream);

  public static SgiRleVideoEncoder Create(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    SgiRlePixels.Validate(stream);
    return new(stream);
  }

  public MediaStreamInfo DescribeStream() => this._stream;

  public bool TryEncode(RawImage frame, long? presentationTimestamp, out CodedPacket packet) {
    ArgumentNullException.ThrowIfNull(frame);
    if (frame.Width != this._stream.Width || frame.Height != this._stream.Height || !frame.HasEnoughPixelData)
      throw new InvalidDataException("SGI RLE source geometry or pixel buffer is invalid.");

    if (frame.Format is not (PixelFormat.Rgb24 or PixelFormat.Bgr24 or PixelFormat.Rgba32
        or PixelFormat.Bgra32 or PixelFormat.Argb32 or PixelFormat.Indexed8 or PixelFormat.Indexed4
        or PixelFormat.Indexed1 or PixelFormat.Gray8 or PixelFormat.Rgb565))
      throw new NotSupportedException($"SGI RLE cannot encode {frame.Format}.");

    var rgb = frame.ToRgb24();
    var coded = new byte[frame.Width * frame.Height];
    for (var i = 0; i < coded.Length; ++i)
      coded[i] = (byte)((rgb[3 * i] & 0xE0) | ((rgb[3 * i + 2] >> 3) & 0x18) | (rgb[3 * i + 1] >> 5));

    using var output = new MemoryStream();
    for (var i = 0; i < coded.Length;) {
      var repeat = _RepeatLength(coded, i);
      if (repeat > 1 || i == coded.Length - 1) {
        output.WriteByte((byte)repeat);
        output.WriteByte(coded[i]);
        i += repeat;
        continue;
      }

      var start = i++;
      while (i < coded.Length && i - start < 63 && _RepeatLength(coded, i) == 1)
        ++i;
      var length = i - start;
      output.WriteByte((byte)(192 + length));
      output.Write(coded.AsSpan(start, length));
    }

    packet = new(this._stream.Index, output.ToArray(), PresentationTimestamp: presentationTimestamp,
      DecodeTimestamp: presentationTimestamp, IsKeyFrame: true);
    return true;
  }

  private static int _RepeatLength(ReadOnlySpan<byte> pixels, int start) {
    var limit = Math.Min(191, pixels.Length - start);
    var length = 1;
    while (length < limit && pixels[start + length] == pixels[start])
      ++length;
    return length;
  }
}
