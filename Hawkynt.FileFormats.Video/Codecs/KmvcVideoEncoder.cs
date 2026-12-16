using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using FileFormat.Bmp;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>Encodes independently decodable KMVC PAL8 pictures with a per-picture RGB palette.</summary>
/// <remarks>Writes method 3 with fill and literal blocks. At most 255 distinct RGB colors are
/// accepted, reserving index zero; alpha is discarded. No color quantization or motion search.
/// Independent FFmpeg verification is pending.</remarks>
// No VerifiedBy claim until the external oracle test has passed.
public sealed class KmvcVideoEncoder : IVideoCodecEncoder<KmvcVideoEncoder> {
  private static readonly CodecTag _Tag = CodecTag.FromCharacters("KMVC");
  private readonly MediaStreamInfo _stream;

  public static string CodecName => KmvcVideoDecoder.CodecName;
  public static CodecTag Codec => _Tag;

  public static KmvcVideoEncoder Create(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    KmvcVideoDecoder.ValidateGeometry(stream);
    return new(stream);
  }

  private KmvcVideoEncoder(MediaStreamInfo stream) {
    var header = new BitmapInfoHeader(
      HeaderSize: BitmapInfoHeader.StructSize, Width: stream.Width, Height: stream.Height,
      Planes: 1, BitsPerPixel: 8, Compression: unchecked((int)_Tag.Value),
      ImageSize: 0, XPixelsPerMeter: 0, YPixelsPerMeter: 0, ColorsUsed: 0, ImportantColors: 0);
    var format = new byte[BitmapInfoHeader.StructSize + 12];
    header.WriteTo(format);
    BinaryPrimitives.WriteUInt16LittleEndian(format.AsSpan(BitmapInfoHeader.StructSize + 10), 255);
    this._stream = new() {
      Index = stream.Index, Kind = MediaStreamKind.Video, Codec = _Tag, Handler = _Tag,
      CodecId = "V_MS/VFW/FOURCC", Width = stream.Width, Height = stream.Height,
      BitsPerPixel = 8, TimeBase = stream.TimeBase, FrameRate = stream.FrameRate,
      DeclaredFrameCount = stream.DeclaredFrameCount, CodecPrivateData = format,
      Name = stream.Name, Language = stream.Language,
    };
  }

  public MediaStreamInfo DescribeStream() => this._stream;

  /// <summary>Writes one keyframe and refuses pictures exceeding the palette capacity.</summary>
  public bool TryEncode(RawImage frame, long? presentationTimestamp, out CodedPacket packet) {
    var width = this._stream.Width;
    var height = this._stream.Height;
    var rgb = LosslessEncoderInput.Prepare(frame, PixelFormat.Rgb24, width, height, CodecName).PixelData;
    var palette = new byte[255 * 3];
    var colors = new Dictionary<int, byte>();
    // The reference decoder treats byte 1 == 127 as a palette-only event.
    // Reserve entry 1 for a harmless black when the first actual color would collide.
    if (rgb[0] == 127)
      colors.Add(0, 1);
    var stride = (width + 7) & ~7;
    var pixels = new byte[stride * ((height + 7) & ~7)];
    for (var y = 0; y < height; ++y)
      for (var x = 0; x < width; ++x) {
        var offset = (y * width + x) * 3;
        var color = (rgb[offset] << 16) | (rgb[offset + 1] << 8) | rgb[offset + 2];
        if (!colors.TryGetValue(color, out var index)) {
          if (colors.Count == 255)
            throw new NotSupportedException("KMVC encoder supports at most 255 distinct RGB colors per picture.");
          index = (byte)(colors.Count + 1);
          colors.Add(color, index);
          rgb.AsSpan(offset, 3).CopyTo(palette.AsSpan((index - 1) * 3));
        }
        pixels[y * stride + x] = index;
      }

    var writer = new PacketWriter();
    writer.Bytes.Add(0xC3);
    writer.Bytes.AddRange(palette);
    writer.Bytes.Add(8);
    writer.StartFlags();
    for (var y = 0; y < height; y += 8)
      for (var x = 0; x < width; x += 8)
        _EncodeBlock(writer, pixels, stride, x, y, 8);

    packet = new(this._stream.Index, writer.Bytes.ToArray(), PresentationTimestamp: presentationTimestamp,
      DecodeTimestamp: presentationTimestamp, IsKeyFrame: true);
    return true;
  }

  private static void _EncodeBlock(PacketWriter writer, byte[] pixels, int stride, int x, int y, int size) {
    var color = pixels[y * stride + x];
    var solid = true;
    for (var dy = 0; dy < size && solid; ++dy)
      for (var dx = 0; dx < size; ++dx)
        if (pixels[(y + dy) * stride + x + dx] != color) {
          solid = false;
          break;
        }

    writer.Bit(!solid);
    if (solid) {
      if (size != 8)
        writer.Bit(false);
      writer.Bytes.Add(color);
      return;
    }

    if (size == 2) {
      for (var dy = 0; dy < 2; ++dy)
        for (var dx = 0; dx < 2; ++dx)
          writer.Bytes.Add(pixels[(y + dy) * stride + x + dx]);
      return;
    }

    var half = size / 2;
    for (var child = 0; child < 4; ++child)
      _EncodeBlock(writer, pixels, stride, x + (child & 1) * half, y + (child >> 1) * half, half);
  }

  private sealed class PacketWriter {
    public List<byte> Bytes { get; } = [];
    private int _flagOffset;
    private int _remaining;

    public void StartFlags() {
      this._flagOffset = this.Bytes.Count;
      this.Bytes.Add(0);
      this._remaining = 8;
    }

    public void Bit(bool value) {
      --this._remaining;
      if (value)
        this.Bytes[this._flagOffset] |= (byte)(1 << this._remaining);
      if (this._remaining == 0)
        this.StartFlags();
    }
  }
}
