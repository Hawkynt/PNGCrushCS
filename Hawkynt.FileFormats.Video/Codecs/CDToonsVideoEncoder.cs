using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>Writes independent QkBk pictures with one palette and a full-canvas literal sprite.</summary>
/// <remarks>Only exactly representable RGBA colors are accepted: 255 opaque colors and transparent
/// black. No external decoder comparison has yet been measured.</remarks>
public sealed class CDToonsVideoEncoder : IVideoCodecEncoder<CDToonsVideoEncoder> {

  private static readonly CodecTag _Tag = CodecTag.FromCharacters("QkBk");
  private readonly MediaStreamInfo _stream;
  private ushort _frameId;
  private int _paletteId = 1;

  private CDToonsVideoEncoder(MediaStreamInfo stream) {
    this._stream = new() {
      Index = stream.Index, Kind = MediaStreamKind.Video, Codec = _Tag, Handler = _Tag,
      TimeBase = stream.TimeBase, FrameRate = stream.FrameRate, DeclaredFrameCount = stream.DeclaredFrameCount,
      Width = stream.Width, Height = stream.Height, BitsPerPixel = 8, Language = stream.Language, Name = stream.Name,
    };
  }

  public static string CodecName => CDToonsVideoDecoder.CodecName;
  public static CodecTag Codec => _Tag;

  public static CDToonsVideoEncoder Create(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    if (stream.Kind != MediaStreamKind.Video || stream.Width is <= 0 or > short.MaxValue
        || stream.Height is <= 0 or > short.MaxValue || (long)stream.Width * stream.Height > 64 * 1024 * 1024)
      throw new NotSupportedException("CDToons needs positive signed-16-bit dimensions and at most 64 Mi pixels.");
    if (stream.BitsPerPixel is not (0 or 8))
      throw new NotSupportedException("CDToons writes only eight-bit palette indices.");
    return new(stream);
  }

  public MediaStreamInfo DescribeStream() => this._stream;

  public bool TryEncode(RawImage frame, long? presentationTimestamp, out CodedPacket packet) {
    var width = this._stream.Width;
    var height = this._stream.Height;
    var rgba = LosslessEncoderInput.Prepare(frame, PixelFormat.Rgba32, width, height, CodecName).PixelData;
    var palette = new byte[1536];
    var colors = new Dictionary<uint, byte>();
    var indices = new byte[width * height];
    for (var i = 0; i < indices.Length; ++i) {
      var color = BinaryPrimitives.ReadUInt32LittleEndian(rgba.AsSpan(i * 4, 4));
      if (color == 0)
        continue;
      if ((color >> 24) != 255)
        throw new NotSupportedException("CDToons supports only opaque colors and transparent black.");
      if (!colors.TryGetValue(color, out var index)) {
        if (colors.Count == 255)
          throw new NotSupportedException("CDToons supports at most 255 distinct opaque colors.");
        index = (byte)(colors.Count + 1);
        colors.Add(color, index);
        for (var channel = 0; channel < 3; ++channel) {
          var component = (byte)(color >> (8 * channel));
          palette[index * 6 + channel * 2] = component;
          palette[index * 6 + channel * 2 + 1] = component;
        }
      }
      indices[i] = index;
    }

    const int definitionOffset = 64;
    const int paletteSize = 1550;
    var rowSize = width + (width + 127) / 128;
    var spriteSize = 28 + height * (2 + rowSize);
    var data = new byte[definitionOffset + paletteSize + spriteSize];
    var frameId = this._frameId;
    _Word(data, 0, 9);
    _Word(data, 2, frameId);
    _Word(data, 28, 2);
    _Word(data, 30, definitionOffset);
    data[34] = 2;
    _Word(data, 36, this._paletteId);
    // First placement clears the background; the second paints every pixel.
    _Word(data, 54, 3);
    _Word(data, 60, height);
    _Word(data, 62, width);
    _Definition(data, definitionOffset, this._paletteId, paletteSize, frameId);
    palette.CopyTo(data, definitionOffset + 14);
    var offset = definitionOffset + paletteSize;
    _Definition(data, offset, 3, spriteSize, frameId);
    _Word(data, offset + 14, height);
    _Word(data, offset + 16, width);
    offset += 28;
    for (var y = 0; y < height; ++y) {
      _Word(data, offset, rowSize);
      offset += 2;
      for (var x = 0; x < width;) {
        var count = Math.Min(128, width - x);
        data[offset++] = (byte)(count - 1);
        indices.AsSpan(y * width + x, count).CopyTo(data.AsSpan(offset));
        offset += count;
        x += count;
      }
    }

    this._frameId = unchecked((ushort)(frameId + 1));
    this._paletteId = 3 - this._paletteId;
    packet = new(this._stream.Index, data, PresentationTimestamp: presentationTimestamp,
      DecodeTimestamp: presentationTimestamp, IsKeyFrame: true);
    return true;
  }

  private static void _Definition(byte[] data, int offset, int id, int size, int frame) {
    _Word(data, offset, id);
    BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(offset + 4), (uint)size);
    _Word(data, offset + 8, frame);
    _Word(data, offset + 10, frame);
  }

  private static void _Word(byte[] data, int offset, int value)
    => BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(offset), checked((ushort)value));
}
