using System;
using System.Buffers.Binary;
using System.IO;
using FileFormat.Bmp;
using FileFormat.Codecs.Hap;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>Encodes independently decodable RivaTuner Video pictures with a bounded BC1 error.</summary>
[VerifiedBy(ConformanceOracle.FFmpeg)]
public sealed class Rtv1VideoEncoder : IVideoCodecEncoder<Rtv1VideoEncoder> {
  private static readonly CodecTag _Tag = CodecTag.FromCharacters("RTV1");
  private readonly MediaStreamInfo _stream;

  public static string CodecName => Rtv1VideoDecoder.CodecName;
  public static CodecTag Codec => _Tag;

  public static Rtv1VideoEncoder Create(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    if (stream.Kind != MediaStreamKind.Video || !Rtv1VideoDecoder.ValidSize(stream.Width, stream.Height))
      throw new NotSupportedException($"RTV1 requires a video stream with supported positive dimensions, not {stream.Width}x{stream.Height}.");
    if (stream.BitsPerPixel is not (0 or 24 or 32))
      throw new NotSupportedException($"RTV1 cannot write {stream.BitsPerPixel} bits per pixel.");
    return new(stream);
  }

  private Rtv1VideoEncoder(MediaStreamInfo stream) {
    var header = new BitmapInfoHeader(
      HeaderSize: BitmapInfoHeader.StructSize, Width: stream.Width, Height: stream.Height,
      Planes: 1, BitsPerPixel: 24, Compression: unchecked((int)_Tag.Value), ImageSize: 0,
      XPixelsPerMeter: 0, YPixelsPerMeter: 0, ColorsUsed: 0, ImportantColors: 0);
    var format = new byte[BitmapInfoHeader.StructSize];
    header.WriteTo(format);
    this._stream = new() {
      Index = stream.Index, Kind = MediaStreamKind.Video, Codec = _Tag, Handler = _Tag,
      CodecId = "V_MS/VFW/FOURCC", Width = stream.Width, Height = stream.Height,
      BitsPerPixel = 24, CodecPrivateData = format, TimeBase = stream.TimeBase,
      FrameRate = stream.FrameRate, DeclaredFrameCount = stream.DeclaredFrameCount,
      Language = stream.Language, Name = stream.Name,
    };
  }

  public MediaStreamInfo DescribeStream() => this._stream;

  public bool TryEncode(RawImage frame, long? presentationTimestamp, out CodedPacket packet) {
    var width = this._stream.Width;
    var height = this._stream.Height;
    ArgumentNullException.ThrowIfNull(frame);
    if (frame.Width != width || frame.Height != height || !frame.HasEnoughPixelData)
      throw new InvalidDataException("RTV1 source geometry or pixel data does not match the stream.");
    if (frame.Format is not (PixelFormat.Bgr24 or PixelFormat.Rgb24 or PixelFormat.Rgba32
      or PixelFormat.Bgra32 or PixelFormat.Argb32 or PixelFormat.Gray8 or PixelFormat.GrayAlpha16
      or PixelFormat.Rgb565 or PixelFormat.Indexed8 or PixelFormat.Indexed4 or PixelFormat.Indexed1 or PixelFormat.Indexed16))
      throw new NotSupportedException($"RTV1 cannot convert {frame.Format} to eight-bit BGR.");
    var picture = LosslessEncoderInput.Prepare(frame, PixelFormat.Bgr24, width, height, CodecName);
    var blocksX = (width + 3) / 4;
    var blocksY = (height + 3) / 4;

    using var output = new MemoryStream();
    var header = new byte[16];
    "DXT1"u8.CopyTo(header);
    BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(4), 1);
    BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(8), width);
    BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(12), height);
    output.Write(header, 0, header.Length);

    var rgba = new byte[64];
    var raw = new byte[48];
    var coded = new byte[8];
    var reconstructed = new byte[48];
    var previous = new byte[8];
    var run = 0;
    for (var by = 0; by < blocksY; ++by)
    for (var bx = 0; bx < blocksX; ++bx) {
      for (var y = 0; y < 4; ++y)
      for (var x = 0; x < 4; ++x) {
        var sourceY = Math.Min(height - 1, blocksY * 4 - 1 - by * 4 - y);
        var sourceX = Math.Min(width - 1, bx * 4 + x);
        var source = (sourceY * width + sourceX) * 3;
        var i = y * 4 + x;
        picture.PixelData.AsSpan(source, 3).CopyTo(raw.AsSpan(i * 3));
        raw.AsSpan(i * 3, 3).CopyTo(rgba.AsSpan(i * 4));
        rgba[i * 4 + 3] = 255;
      }

      HapBlockEncoding.CompressDxt1(rgba, 16, coded);
      var a = BinaryPrimitives.ReadUInt16LittleEndian(coded);
      var b = BinaryPrimitives.ReadUInt16LittleEndian(coded.AsSpan(2));
      if (a == b)
        coded.AsSpan(4).Clear();
      Rtv1VideoDecoder.DecodeBlock(coded, reconstructed);
      var useRaw = (a == 0 && b != 0) || (a == 1 && b == ushort.MaxValue);
      for (var i = 0; i < raw.Length && !useRaw; ++i)
        useRaw = Math.Abs(raw[i] - reconstructed[i]) > 16;

      if (!useRaw && coded.AsSpan().SequenceEqual(previous)) {
        if (run == ushort.MaxValue)
          _FlushRun(output, ref run);
        ++run;
        continue;
      }

      _FlushRun(output, ref run);
      if (useRaw) {
        output.WriteByte(1);
        output.WriteByte(0);
        output.WriteByte(255);
        output.WriteByte(255);
        output.Write(raw, 0, raw.Length);
      } else {
        output.Write(coded, 0, a == b ? 4 : 8);
        coded.CopyTo(previous, 0);
      }
    }

    _FlushRun(output, ref run);
    while (output.Length < 22)
      output.WriteByte(0);
    packet = new(this._stream.Index, output.ToArray(), PresentationTimestamp: presentationTimestamp,
      DecodeTimestamp: presentationTimestamp, IsKeyFrame: true);
    return true;
  }

  private static void _FlushRun(Stream output, ref int run) {
    if (run == 0)
      return;
    output.WriteByte(0);
    output.WriteByte(0);
    output.WriteByte((byte)run);
    output.WriteByte((byte)(run >> 8));
    run = 0;
  }
}
