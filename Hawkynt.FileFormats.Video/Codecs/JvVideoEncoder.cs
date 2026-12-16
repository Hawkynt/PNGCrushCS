using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using FileFormat.Codecs.Mpeg;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>Writes independent JV pictures with a complete six-bit RGB palette in each packet.</summary>
[VerifiedBy(ConformanceOracle.None)]
public sealed class JvVideoEncoder : IVideoCodecEncoder<JvVideoEncoder> {
  private readonly MediaStreamInfo _stream;

  public static string CodecName => JvVideoDecoder.CodecName;
  public static CodecTag Codec => JvVideoDecoder.Tag;
  public static bool Accepts(MediaStreamInfo stream) => JvVideoDecoder.Accepts(stream);

  public static JvVideoEncoder Create(MediaStreamInfo stream) {
    JvVideoDecoder.ValidateStream(stream);
    return new(stream);
  }

  private JvVideoEncoder(MediaStreamInfo stream) {
    this._stream = new() {
      Index = stream.Index, Kind = MediaStreamKind.Video, Codec = Codec, Handler = Codec, CodecId = "jv",
      Width = stream.Width, Height = stream.Height, BitsPerPixel = 8, TimeBase = stream.TimeBase,
      FrameRate = stream.FrameRate, DeclaredFrameCount = stream.DeclaredFrameCount,
      Language = stream.Language, Name = stream.Name,
    };
  }

  public MediaStreamInfo DescribeStream() => this._stream;

  public bool TryEncode(RawImage frame, long? presentationTimestamp, out CodedPacket packet) {
    ArgumentNullException.ThrowIfNull(frame);
    var width = this._stream.Width;
    var height = this._stream.Height;
    if (frame.Width != width || frame.Height != height || !frame.HasEnoughPixelData || frame.HasAlpha)
      throw new NotSupportedException("JV requires a complete opaque picture of the stream dimensions.");

    var palette = new byte[JvVideoDecoder.PaletteBytes];
    var indices = this._PrepareIndices(frame, palette);
    byte type;
    byte[] video;
    if (indices.AsSpan().IndexOfAnyExcept(indices[0]) < 0) {
      type = 2;
      video = [indices[0]];
    } else {
      // Native JV demuxers mark type 1 as predictive. Every block and palette here is
      // independent, so use the reference decoder's equivalent type-0 key-frame syntax.
      type = 0;
      var writer = new MpegBitWriter();
      for (var y = 0; y < height; y += 8)
        for (var x = 0; x < width; x += 8) {
          this._WriteBlock(writer, indices, x, y, 8);
          if (writer.BitCount > 0xFFFFFF * 8)
            throw new NotSupportedException("JV coded picture exceeds its 24-bit video size limit.");
        }
      video = writer.ToArray();
    }

    var data = new byte[5 + video.Length + palette.Length];
    BinaryPrimitives.WriteInt32LittleEndian(data, video.Length);
    data[4] = type;
    video.CopyTo(data, 5);
    palette.CopyTo(data, 5 + video.Length);
    packet = new(this._stream.Index, data, PresentationTimestamp: presentationTimestamp,
      DecodeTimestamp: presentationTimestamp, IsKeyFrame: true);
    return true;
  }

  private byte[] _PrepareIndices(RawImage frame, byte[] palette) {
    var count = frame.Width * frame.Height;
    if (frame.Format == PixelFormat.Indexed8) {
      if (frame.PaletteCount is < 1 or > 256 || frame.Palette is not { } colors
        || colors.Length < frame.PaletteCount * 3)
        throw new NotSupportedException("JV indexed input requires a complete RGB palette of at most 256 entries.");
      for (var i = 0; i < frame.PaletteCount * 3; ++i)
        palette[i] = _ReduceComponent(colors[i]);
      var indices = frame.PixelData.AsSpan(0, count).ToArray();
      foreach (var index in indices)
        if (index >= frame.PaletteCount)
          throw new NotSupportedException("JV input contains an index outside its palette.");
      return indices;
    }

    if (frame.Format is not (PixelFormat.Rgb24 or PixelFormat.Bgr24))
      throw new NotSupportedException($"JV cannot encode {frame.Format}; use Indexed8, RGB24 or BGR24.");
    var rgb = frame.ToRgb24();
    var lookup = new Dictionary<int, byte>();
    var result = new byte[count];
    for (var i = 0; i < count; ++i) {
      var offset = i * 3;
      var key = rgb[offset] << 16 | rgb[offset + 1] << 8 | rgb[offset + 2];
      if (!lookup.TryGetValue(key, out var index)) {
        if (lookup.Count == 256)
          throw new NotSupportedException("JV cannot losslessly encode more than 256 colours.");
        index = (byte)lookup.Count;
        for (var component = 0; component < 3; ++component)
          palette[index * 3 + component] = _ReduceComponent(rgb[offset + component]);
        lookup.Add(key, index);
      }
      result[i] = index;
    }
    return result;
  }

  private static byte _ReduceComponent(byte value) {
    var reduced = (byte)(value >> 2);
    if (JvVideoDecoder.ExpandComponent(reduced) != value)
      throw new NotSupportedException("JV cannot losslessly encode a colour outside its six-bit RGB palette.");
    return reduced;
  }

  private void _WriteBlock(MpegBitWriter writer, byte[] indices, int x, int y, int size) {
    var stride = this._stream.Width;
    var first = indices[y * stride + x];
    var solid = true;
    for (var row = 0; row < size && solid; ++row)
      solid = indices.AsSpan((y + row) * stride + x, size).IndexOfAnyExcept(first) < 0;
    if (solid) {
      writer.WriteBits(1, 2);
      writer.WriteBits(first, 8);
      return;
    }

    writer.WriteBits(3, 2);
    if (size == 2) {
      for (var row = 0; row < 2; ++row)
        for (var col = 0; col < 2; ++col)
          writer.WriteBits(indices[(y + row) * stride + x + col], 8);
      return;
    }

    var half = size / 2;
    for (var dy = 0; dy < size; dy += half)
      for (var dx = 0; dx < size; dx += half)
        this._WriteBlock(writer, indices, x + dx, y + dy, half);
  }
}
