using System;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>Encodes opaque indexed pictures as Beam VBV1 video packets.</summary>
/// <remarks>Writes a complete palette per packet, periodic independent key frames and unchanged,
/// solid or literal blocks. No quantization is performed. Independent verification is pending.</remarks>
public sealed class BeamVbVideoEncoder : IVideoCodecEncoder<BeamVbVideoEncoder> {
  private readonly MediaStreamInfo _stream;
  private byte[]? _previous;
  private int _framesSinceKey;

  public static string CodecName => BeamVbVideoDecoder.CodecName;
  public static CodecTag Codec => BeamVbVideoDecoder.Tag;
  public static bool Accepts(MediaStreamInfo stream) => BeamVbVideoDecoder.Accepts(stream);

  public static BeamVbVideoEncoder Create(MediaStreamInfo stream) {
    BeamVbVideoDecoder.Validate(stream);
    return new(stream);
  }

  private BeamVbVideoEncoder(MediaStreamInfo stream) {
    this._stream = new() {
      Index = stream.Index, Kind = MediaStreamKind.Video, Codec = Codec, Handler = Codec,
      CodecId = "vb", Width = stream.Width, Height = stream.Height, BitsPerPixel = 8,
      FrameRate = stream.FrameRate, TimeBase = stream.TimeBase, DeclaredFrameCount = stream.DeclaredFrameCount,
      Language = stream.Language, Name = stream.Name,
    };
  }

  public MediaStreamInfo DescribeStream() => this._stream;

  public bool TryEncode(RawImage frame, long? presentationTimestamp, out CodedPacket packet) {
    ArgumentNullException.ThrowIfNull(frame);
    var width = this._stream.Width;
    var height = this._stream.Height;
    if (frame.Width != width || frame.Height != height || frame.Format != PixelFormat.Indexed8 ||
        frame.PaletteCount is < 1 or > 256 || frame.Palette is not { } palette ||
        palette.Length < frame.PaletteCount * 3 || frame.PixelData.Length < width * height || frame.HasAlpha)
      throw new NotSupportedException("Beam VB encoding requires matching opaque Indexed8 pixels and a valid RGB palette.");

    var pixels = frame.PixelData.AsSpan(0, width * height);
    foreach (var index in pixels)
      if (index >= frame.PaletteCount)
        throw new ArgumentException("Beam VB picture contains an index outside its palette.", nameof(frame));

    var forceKey = this._previous == null || this._framesSinceKey >= 11;
    var key = true;
    using var output = new MemoryStream();
    using var writer = new BinaryWriter(output);
    writer.Write((ushort)24);
    writer.Write(0u); // video size, filled after the final block
    Span<byte> operands = stackalloc byte[68];
    Span<byte> literal = stackalloc byte[16];
    var code = 0;
    var length = 0;
    var group = 0;
    for (var y = 0; y < height; y += 4)
      for (var x = 0; x < width; x += 4) {
        var offset = y * width + x;
        var unchanged = !forceKey;
        for (var row = 0; row < 4; ++row) {
          var line = pixels.Slice(offset + row * width, 4);
          line.CopyTo(literal.Slice(row * 4, 4));
          if (unchanged && !line.SequenceEqual(this._previous!.AsSpan(offset + row * width, 4)))
            unchanged = false;
        }
        var mode = 0;
        if (unchanged)
          key = false;
        else {
          var solid = true;
          for (var i = 1; i < 16; ++i)
            solid &= literal[i] == literal[0];
          if (solid) {
            mode = 2;
            operands[length++] = literal[0];
          } else {
            mode = 1;
            operands[length++] = 0;
            literal.CopyTo(operands[length..]);
            length += 16;
          }
        }
        code |= mode << (6 - group * 2);
        if (++group != 4)
          continue;
        writer.Write((byte)code);
        writer.Write(operands[..length]);
        code = length = group = 0;
      }
    if (group != 0) {
      writer.Write((byte)code);
      writer.Write(operands[..length]);
    }
    var end = output.Position;
    output.Position = 2;
    writer.Write((uint)(end - 2));
    output.Position = end;
    writer.Write(774u); // 4-byte size + start/count + 256 RGB triples
    writer.Write((ushort)0); // start 0, count 0 means 256
    writer.Write(palette.AsSpan(0, frame.PaletteCount * 3));
    for (var i = frame.PaletteCount * 3; i < 768; ++i)
      writer.Write((byte)0);

    this._previous = pixels.ToArray();
    this._framesSinceKey = key ? 0 : this._framesSinceKey + 1;
    packet = new(this._stream.Index, output.ToArray(), presentationTimestamp, presentationTimestamp, IsKeyFrame: key);
    return true;
  }
}
