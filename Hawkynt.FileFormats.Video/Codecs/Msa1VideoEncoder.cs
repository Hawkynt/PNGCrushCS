using System;
using System.Buffers.Binary;
using System.IO;
using FileFormat.Bmp;
using FileFormat.Codecs.Msa1;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>Encodes MSA1 using lossless native fill, palette/escape and skip blocks.</summary>
/// <remarks>RGB input is converted to the native 4:2:0 sample grid; native 4:2:0 input is written exactly.</remarks>
[VerifiedBy(ConformanceOracle.FFmpeg)]
public sealed class Msa1VideoEncoder : IVideoCodecEncoder<Msa1VideoEncoder> {
  private readonly MediaStreamInfo _stream;
  private byte[]? _previous;
  private Msa1VideoEncoder(MediaStreamInfo stream) {
    var tag = Codec;
    var format = new byte[BitmapInfoHeader.StructSize];
    new BitmapInfoHeader(
      HeaderSize: BitmapInfoHeader.StructSize, Width: stream.Width, Height: stream.Height,
      Planes: 1, BitsPerPixel: 24, Compression: unchecked((int)tag.Value), ImageSize: 0,
      XPixelsPerMeter: 0, YPixelsPerMeter: 0, ColorsUsed: 0, ImportantColors: 0).WriteTo(format);
    this._stream = new() {
      Index = stream.Index, Kind = MediaStreamKind.Video, Codec = tag, Handler = tag,
      CodecId = "V_MS/VFW/FOURCC", Width = stream.Width, Height = stream.Height,
      BitsPerPixel = 24, CodecPrivateData = format, TimeBase = stream.TimeBase,
      FrameRate = stream.FrameRate, DeclaredFrameCount = stream.DeclaredFrameCount,
      Language = stream.Language, Name = stream.Name,
    };
  }

  public static string CodecName => Msa1VideoDecoder.CodecName;
  public static CodecTag Codec => Msa1VideoDecoder.Tag;
  public static Msa1VideoEncoder Create(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    Msa1VideoDecoder.ValidateGeometry(stream);
    if (stream.BitsPerPixel is not (0 or 12 or 24))
      throw new NotSupportedException("MSA1 writes only 8-bit 4:2:0 samples.");
    return new(stream);
  }

  public MediaStreamInfo DescribeStream() => this._stream;

  public bool TryEncode(RawImage frame, long? presentationTimestamp, out CodedPacket packet) {
    ArgumentNullException.ThrowIfNull(frame);
    var width = this._stream.Width;
    var height = this._stream.Height;
    if (frame.Width != width || frame.Height != height)
      throw new InvalidDataException("MSA1 frame dimensions differ from the stream.");
    var pixels = RawYuvPlanes.Subsampled(frame, PixelFormat.Yuv420P8, width / 2, height / 2);
    var key = this._previous == null;
    var header = new byte[Msa1VideoDecoder.HeaderSize];
    BinaryPrimitives.WriteUInt32BigEndian(header, key ? 0u : 1u);
    BinaryPrimitives.WriteUInt16BigEndian(header.AsSpan(14), (ushort)width);
    BinaryPrimitives.WriteUInt16BigEndian(header.AsSpan(16), (ushort)height);
    header[22] = 100;
    byte[] data;
    if (!key && pixels.AsSpan().SequenceEqual(this._previous))
      data = header;
    else {
      var writer = new Msa1RangeWriter();
      Msa1Blocks[] blocks = [new(width, height, 100, true), new(width / 2, height / 2, 100, false), new(width / 2, height / 2, 100, false)];
      for (var my = 0; my < height / 16; ++my)
        for (var mx = 0; mx < width / 16; ++mx)
          for (var p = 0; p < 3; ++p) {
            var shift = p == 0 ? 0 : 1;
            var stride = width >> shift;
            var size = 16 >> shift;
            var planeOffset = p == 0 ? 0 : width * height + (p - 1) * width * height / 4;
            var offset = my * size * stride + mx * size;
            ReadOnlySpan<byte> previous = key ? default : this._previous.AsSpan(planeOffset);
            blocks[p].Encode(writer, pixels.AsSpan(planeOffset), previous, stride, offset, size);
          }
      data = [.. header, .. writer.Finish()];
    }
    this._previous = pixels;
    packet = new(StreamIndex: this._stream.Index, Data: data, PresentationTimestamp: presentationTimestamp,
      DecodeTimestamp: presentationTimestamp, IsKeyFrame: key);
    return true;
  }
}
