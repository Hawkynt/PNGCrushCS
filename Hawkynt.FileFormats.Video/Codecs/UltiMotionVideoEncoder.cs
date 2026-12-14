using System;
using System.IO;
using FileFormat.Bmp;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>Writes independent IBM UltiMotion pictures with quantized native luma and chroma.</summary>
/// <remarks>FFmpeg decodes the AVI it writes to exactly the planes this package's decoder returns.</remarks>
[VerifiedBy(ConformanceOracle.FFmpeg)]
public sealed class UltiMotionVideoEncoder : IVideoCodecEncoder<UltiMotionVideoEncoder> {

  private static readonly CodecTag _Tag = CodecTag.FromCharacters("ULTI");
  private readonly MediaStreamInfo _stream;
  private static readonly byte[] _LumaIndices = _Indices(UltiMotionTables.Luma);
  private static readonly byte[] _ChromaIndices = _Indices(UltiMotionTables.Chroma);

  public static string CodecName => "IBM UltiMotion";
  public static CodecTag Codec => _Tag;

  public static UltiMotionVideoEncoder Create(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    if (stream.Kind != MediaStreamKind.Video)
      throw new NotSupportedException("UltiMotion encodes video only.");
    UltiMotionTables.ValidateGeometry(stream.Width, stream.Height);
    return new(stream);
  }

  private UltiMotionVideoEncoder(MediaStreamInfo stream) {
    var header = new BitmapInfoHeader(
      HeaderSize: BitmapInfoHeader.StructSize, Width: stream.Width, Height: stream.Height,
      Planes: 1, BitsPerPixel: 24, Compression: unchecked((int)_Tag.Value), ImageSize: 0,
      XPixelsPerMeter: 0, YPixelsPerMeter: 0, ColorsUsed: 0, ImportantColors: 0);
    var format = new byte[BitmapInfoHeader.StructSize];
    header.WriteTo(format);
    this._stream = new() {
      Index = stream.Index, Kind = MediaStreamKind.Video, Codec = _Tag, Handler = _Tag,
      CodecId = "V_MS/VFW/FOURCC", TimeBase = stream.TimeBase, FrameRate = stream.FrameRate,
      DeclaredFrameCount = stream.DeclaredFrameCount, Width = stream.Width, Height = stream.Height,
      BitsPerPixel = 24, CodecPrivateData = format, Language = stream.Language, Name = stream.Name,
    };
  }

  public MediaStreamInfo DescribeStream() => this._stream;

  private static byte[] _Indices(ReadOnlySpan<byte> table) {
    var result = new byte[256];
    for (var i = 0; i < result.Length; ++i)
      result[i] = (byte)UltiMotionTables.Nearest(table, i);
    return result;
  }

  public bool TryEncode(RawImage frame, long? presentationTimestamp, out CodedPacket packet) {
    ArgumentNullException.ThrowIfNull(frame);
    var width = this._stream.Width;
    var height = this._stream.Height;
    if (frame.Width != width || frame.Height != height)
      throw new InvalidDataException("UltiMotion frame geometry changed.");
    var planes = RawYuvPlanes.Subsampled(frame, PixelFormat.Yuv410P8, width / 4, height / 4);
    var luma = width * height;
    var chroma = luma / 16;
    using var output = new MemoryStream(3 + luma / 64 * 53);
    output.WriteByte(0x70);
    output.WriteByte(1);
    output.WriteByte(0x72);
    Span<byte> samples = stackalloc byte[64];
    Span<byte> modes = stackalloc byte[4];
    for (var y = 0; y < height; y += 8)
      for (var x = 0; x < width; x += 8) {
        var opcode = 0;
        for (var q = 0; q < 4; ++q) {
          var tx = x + (q >= 2 ? 4 : 0);
          var ty = y + (q is 1 or 2 ? 4 : 0);
          var quadrant = samples.Slice(q * 16, 16);
          for (var i = 0; i < 16; ++i)
            quadrant[i] = _LumaIndices[planes[(ty + i / 4) * width + tx + i % 4]];
          var uniform = true;
          for (var i = 1; i < 16; ++i)
            uniform &= quadrant[i] == quadrant[0];
          modes[q] = uniform ? (byte)1 : (byte)3;
          opcode = (opcode << 2) | modes[q];
        }
        // Only modes 1 and 3 are used. 0x70..0x77 are reserved escapes, so use literals for
        // all quadrants in the one combination that conflicts with those escapes.
        if (opcode is >= 0x70 and <= 0x77) {
          modes.Fill(3);
          opcode = 0xff;
        }
        output.WriteByte((byte)opcode);
        for (var q = 0; q < 4; ++q) {
          var tx = x + (q >= 2 ? 4 : 0);
          var ty = y + (q is 1 or 2 ? 4 : 0);
          var offset = ty / 4 * (width / 4) + tx / 4;
          output.WriteByte((byte)((_ChromaIndices[planes[luma + offset]] << 4) | _ChromaIndices[planes[luma + chroma + offset]]));
          var quadrant = samples.Slice(q * 16, 16);
          if (modes[q] == 1) {
            output.WriteByte(quadrant[0]);
            continue;
          }
          for (var row = 0; row < 4; ++row) {
            var i = row * 4;
            var packed = (quadrant[i] << 18) | (quadrant[i + 1] << 12) | (quadrant[i + 2] << 6) | quadrant[i + 3];
            output.WriteByte((byte)(packed >> 16));
            output.WriteByte((byte)(packed >> 8));
            output.WriteByte((byte)packed);
          }
        }
      }
    packet = new(this._stream.Index, output.ToArray(), PresentationTimestamp: presentationTimestamp,
      DecodeTimestamp: presentationTimestamp, Duration: 1, IsKeyFrame: true);
    return true;
  }
}
