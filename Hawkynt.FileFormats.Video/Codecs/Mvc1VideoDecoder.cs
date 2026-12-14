using System;
using System.Buffers.Binary;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>Decodes Silicon Graphics Motion Video Compressor 1 (mvc1), both RGB555 block modes.</summary>
/// <remarks>
/// Adapted from FFmpeg libavcodec/mvcdec.c, copyright (c) 2012 Peter Ross, LGPL-2.1-or-later.
/// This conversion is distributed under LGPL-3.0-or-later. See Codecs/Mvc1 for the syntax and notice.
/// The padded picture is returned as BGR24 with each five-bit channel expanded exactly.
/// Empty packets yield no picture; incomplete nonempty pictures are refused.
/// </remarks>
public sealed class Mvc1VideoDecoder : IVideoCodecDecoder<Mvc1VideoDecoder> {

  private static readonly CodecTag _Tag = CodecTag.FromCharacters("mvc1");
  private readonly int _width;
  private readonly int _height;

  private Mvc1VideoDecoder(int width, int height) {
    this._width = width;
    this._height = height;
  }

  public static string CodecName => "Silicon Graphics Motion Video Compressor 1";

  public static bool Accepts(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    return stream.Kind == MediaStreamKind.Video && (stream.Codec.EqualsIgnoringCase(_Tag)
      || string.Equals(stream.CodecId, "mvc1", StringComparison.OrdinalIgnoreCase));
  }

  public static Mvc1VideoDecoder Create(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    if (!Accepts(stream))
      throw new NotSupportedException("The stream is not MVC1 video.");
    var (width, height) = Mvc1Block.Geometry(stream.Width, stream.Height);
    return new(width, height);
  }

  public bool TryDecode(CodedPacket packet, out RawImage frame) {
    var data = packet.Data.Span;
    if (data.IsEmpty) {
      frame = null!;
      return false;
    }

    var blocks = this._width / 4 * (this._height / 4);
    // Validate the entire packet before allocating its picture.
    var offset = 0;
    for (var block = 0; block < blocks; ++block) {
      if (data.Length - offset < 6)
        throw new InvalidDataException("MVC1 packet ends before a complete block.");
      var length = (data[offset + 2] & 0x80) != 0 ? 18 : 6;
      if (data.Length - offset < length)
        throw new InvalidDataException("MVC1 packet ends inside an extended block.");
      offset += length;
    }

    var pixels = new byte[this._width * this._height * 3];
    Span<ushort> colours = stackalloc ushort[8];
    for (var y = 0; y < this._height; y += 4)
      for (var x = 0; x < this._width; x += 4) {
        var mask = BinaryPrimitives.ReadUInt16BigEndian(data);
        var extended = (data[2] & 0x80) != 0;
        var count = extended ? 8 : 2;
        for (var i = 0; i < count; ++i)
          colours[i] = BinaryPrimitives.ReadUInt16BigEndian(data[(2 + 2 * i)..]);
        data = data[(2 + 2 * count)..];

        for (var row = 0; row < 4; ++row)
          for (var column = 0; column < 4; ++column) {
            var pair = extended ? Mvc1Block.Pair(column, row) : 0;
            var index = pair + ((mask & (1 << (row * 4 + column))) != 0 ? 0 : 1);
            Mvc1Block.Expand(colours[index], pixels.AsSpan(((y + row) * this._width + x + column) * 3, 3));
          }
      }

    frame = new() { Width = this._width, Height = this._height, Format = PixelFormat.Bgr24, PixelData = pixels };
    return true;
  }
}
