using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>Writes independent 3x3-vector AVS pictures with a complete six-bit RGB palette.</summary>
/// <remarks>Only exactly representable RGB pictures are accepted. Alpha is not stored.
/// Independent FFmpeg verification has not yet been performed.</remarks>
[VerifiedBy(ConformanceOracle.None)]
public sealed class CreatureShockAvsVideoEncoder : IVideoCodecEncoder<CreatureShockAvsVideoEncoder> {
  private readonly MediaStreamInfo _stream;

  private CreatureShockAvsVideoEncoder(MediaStreamInfo stream) => this._stream = new() {
    Index = stream.Index, Kind = MediaStreamKind.Video, Codec = Codec, CodecId = "avs",
    Width = CreatureShockAvsVideoDecoder.Width, Height = CreatureShockAvsVideoDecoder.Height,
    BitsPerPixel = 8, TimeBase = stream.TimeBase, FrameRate = stream.FrameRate,
  };

  public static string CodecName => CreatureShockAvsVideoDecoder.CodecName;
  public static CodecTag Codec => CreatureShockAvsVideoDecoder.Tag;
  public static bool Accepts(MediaStreamInfo stream) => CreatureShockAvsVideoDecoder.Accepts(stream);

  public static CreatureShockAvsVideoEncoder Create(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    // The encoder's input may be RGB24; the output is always indexed eight-bit.
    if (stream.Width != CreatureShockAvsVideoDecoder.Width || stream.Height != CreatureShockAvsVideoDecoder.Height)
      throw new NotSupportedException("Creature Shock AVS requires 318x198 pictures.");
    return new(stream);
  }

  public MediaStreamInfo DescribeStream() => this._stream;

  public bool TryEncode(RawImage frame, long? presentationTimestamp, out CodedPacket packet) {
    const int width = CreatureShockAvsVideoDecoder.Width;
    const int height = CreatureShockAvsVideoDecoder.Height;
    const int paletteLength = 8 + 256 * 3;
    const int videoLength = 4 + 256 * 9 + 106 * 66;
    var picture = LosslessEncoderInput.Prepare(frame, PixelFormat.Rgb24, width, height, CodecName);
    var data = new byte[paletteLength + videoLength];
    data[1] = 3;
    BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(2), paletteLength);
    BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(6), 256);
    data[paletteLength + 1] = 1;
    BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(paletteLength + 2), videoLength);

    var colours = new Dictionary<int, byte>();
    var indices = new byte[width * height];
    for (var i = 0; i < indices.Length; ++i) {
      var rgb = picture.PixelData.AsSpan(i * 3, 3);
      var key = rgb[0] << 16 | rgb[1] << 8 | rgb[2];
      if (!colours.TryGetValue(key, out var index)) {
        if (colours.Count == 256)
          throw new NotSupportedException("Creature Shock AVS cannot encode more than 256 colours in a picture.");
        index = (byte)colours.Count;
        for (var channel = 0; channel < 3; ++channel) {
          var value = (byte)(rgb[channel] >> 2);
          if (ChannelScaling.Expand6(value) != rgb[channel])
            throw new NotSupportedException("Creature Shock AVS cannot exactly encode colours outside its six-bit RGB palette.");
          data[8 + index * 3 + channel] = value;
        }
        colours.Add(key, index);
      }
      indices[i] = index;
    }

    var vectors = new Dictionary<(ulong, byte), byte>();
    var dictionaryOffset = paletteLength + 4;
    var cursor = dictionaryOffset + 256 * 9;
    Span<byte> vector = stackalloc byte[9];
    for (var y = 0; y < height; y += 3)
      for (var x = 0; x < width; x += 3) {
        for (var row = 0; row < 3; ++row)
          indices.AsSpan((y + row) * width + x, 3).CopyTo(vector[(row * 3)..]);
        var key = (BinaryPrimitives.ReadUInt64LittleEndian(vector), vector[8]);
        if (!vectors.TryGetValue(key, out var index)) {
          if (vectors.Count == 256)
            throw new NotSupportedException("Creature Shock AVS intra encoding requires at most 256 distinct 3x3 vectors.");
          index = (byte)vectors.Count;
          vector.CopyTo(data.AsSpan(dictionaryOffset + index * 9));
          vectors.Add(key, index);
        }
        data[cursor++] = index;
      }

    packet = new(this._stream.Index, data, PresentationTimestamp: presentationTimestamp,
      DecodeTimestamp: presentationTimestamp, Duration: 1, IsKeyFrame: true);
    return true;
  }
}
