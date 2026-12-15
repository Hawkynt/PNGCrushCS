using System;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>Writes ATI VCR1 intra pictures using a 16-entry modular luma delta table.</summary>
/// <remarks>Native chroma and row starts are exact; every other native luma byte differs by at most 15.
/// FFmpeg is the intended external oracle, not yet measured; see the VCR1 oracle test.</remarks>
public sealed class Vcr1VideoEncoder : IVideoCodecEncoder<Vcr1VideoEncoder> {

  private static readonly CodecTag _Tag = CodecTag.FromCharacters("VCR1");
  private readonly MediaStreamInfo _stream;
  private readonly int _packetSize;

  private Vcr1VideoEncoder(MediaStreamInfo requested) {
    (_, this._packetSize) = Vcr1Packing.Geometry(requested);
    this._stream = new() {
      Index = requested.Index, Kind = MediaStreamKind.Video, Codec = _Tag, Handler = _Tag,
      CodecId = "V_MS/VFW/FOURCC", Width = requested.Width, Height = requested.Height,
      BitsPerPixel = 24, TimeBase = requested.TimeBase, FrameRate = requested.FrameRate,
      DeclaredFrameCount = requested.DeclaredFrameCount, Language = requested.Language, Name = requested.Name,
    };
  }

  public static string CodecName => "ATI VCR1";
  public static CodecTag Codec => _Tag;

  public static Vcr1VideoEncoder Create(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    if (stream.Kind != MediaStreamKind.Video)
      throw new NotSupportedException("VCR1 can only encode video.");
    return new(stream);
  }

  public MediaStreamInfo DescribeStream() => this._stream;

  public bool TryEncode(RawImage frame, long? presentationTimestamp, out CodedPacket packet) {
    ArgumentNullException.ThrowIfNull(frame);
    var (width, height) = (this._stream.Width, this._stream.Height);
    if (frame.Width != width || frame.Height != height || !frame.HasEnoughPixelData)
      throw new InvalidDataException($"VCR1 requires complete {width}x{height} source pictures.");

    var yuv = frame.Format == PixelFormat.Yuv410P8 ? frame : FastRawImageConverter.Convert(frame, PixelFormat.Yuv410P8);
    var luma = yuv.GetPlaneData(0);
    var cb = yuv.GetPlaneData(1);
    var cr = yuv.GetPlaneData(2);
    var data = new byte[this._packetSize];
    for (var i = 0; i < 16; ++i) {
      data[2 * i] = (byte)(i * 16);
      data[2 * i + 1] = i >= 8 ? (byte)255 : (byte)0;
    }

    var pos = 32;
    var chroma = 0;
    for (var y = 0; y < height; y += 4) {
      for (var row = 0; row < 4; ++row)
        data[pos++] = luma[(y + row) * width];

      for (var row = 0; row < 4; ++row) {
        var samples = luma.Slice((y + row) * width, width);
        var previous = samples[0];
        for (var x = 0; x < width; x += row == 0 ? 4 : 8) {
          var first = _WritePair(samples, x, ref previous);
          var second = _WritePair(samples, x + 2, ref previous);
          if (row == 0) {
            data[pos] = second;
            data[pos + 1] = cr[chroma];
            data[pos + 2] = first;
            data[pos + 3] = cb[chroma++];
          } else {
            data[pos] = _WritePair(samples, x + 4, ref previous);
            data[pos + 1] = _WritePair(samples, x + 6, ref previous);
            data[pos + 2] = first;
            data[pos + 3] = second;
          }
          pos += 4;
        }
      }
    }

    packet = new(this._stream.Index, data, PresentationTimestamp: presentationTimestamp,
      DecodeTimestamp: presentationTimestamp, Duration: 1, IsKeyFrame: true);
    return true;
  }

  private static byte _WritePair(ReadOnlySpan<byte> row, int x, ref byte previous) {
    var low = x == 0 ? 0 : _Index(row[x], ref previous);
    var high = _Index(row[x + 1], ref previous);
    return (byte)(low | (high << 4));
  }

  private static int _Index(byte target, ref byte previous) {
    // All sixteen reconstructed candidates share the low nibble. Clamp the nearest
    // candidate to the byte range rather than choosing an apparent match across a wrap.
    var residue = previous & 15;
    var candidate = residue + 16 * Math.Clamp((target - residue + 8) / 16, 0, 15);
    var index = ((candidate - previous) & 255) >> 4;
    previous = (byte)candidate;
    return index;
  }
}
