using System;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>Decodes packed two-bit EVA3 pictures and the byte-oriented EVA4/5 delta RLE.</summary>
/// <remarks>
/// Original implementation of the four commands in Formats/Eva/eva-format.md, which were checked with
/// Yamamoto's own expander. Other EVA5 colour depths are refused.
/// </remarks>
public sealed class EvaVideoDecoder : IVideoCodecDecoder<EvaVideoDecoder> {

  private readonly int _width;
  private readonly int _height;
  private readonly bool _raw;
  private byte[] _picture;

  private EvaVideoDecoder(int width, int height, bool raw) {
    this._width = width;
    this._height = height;
    this._raw = raw;
    this._picture = new byte[width / 4 * height];
  }

  public static string CodecName => "EVA animation (T. Yamamoto)";

  public static bool Accepts(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    return stream.Kind == MediaStreamKind.Video
      && (stream.Codec.EqualsIgnoringCase(CodecTag.FromCharacters("EVA3"))
        || stream.Codec.EqualsIgnoringCase(CodecTag.FromCharacters("EVA4"))
        || stream.Codec.EqualsIgnoringCase(CodecTag.FromCharacters("EVA5")));
  }

  public static EvaVideoDecoder Create(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    if (!Accepts(stream))
      throw new NotSupportedException($"Stream {stream.Index} is not EVA animation.");
    if (stream.BitsPerPixel != 2)
      throw new NotSupportedException($"EVA picture depth {stream.BitsPerPixel} is not supported; only two-bit pixels are documented.");
    if (stream.Width <= 0 || stream.Height <= 0 || stream.Width % 4 != 0 || (long)stream.Width * stream.Height > 16_000_000)
      throw new NotSupportedException($"EVA picture geometry {stream.Width}x{stream.Height} is not supported.");
    return new(stream.Width, stream.Height, stream.Codec.EqualsIgnoringCase(CodecTag.FromCharacters("EVA3")));
  }

  public bool TryDecode(CodedPacket packet, out RawImage frame) {
    var source = packet.Data.Span;
    byte[] next;
    if (this._raw) {
      if (source.Length != this._picture.Length)
        throw new InvalidDataException("EVA3 picture length does not match the declared raster.");
      next = source.ToArray();
    } else {
      // A malformed delta must not corrupt the reference picture used by the next packet.
      next = (byte[])this._picture.Clone();
      _ApplyDelta(source, next);
    }

    var pixels = new byte[this._width * this._height];
    for (var i = 0; i < next.Length; ++i) {
      var value = next[i];
      for (var p = 0; p < 4; ++p)
        pixels[i * 4 + p] = (byte)(((value >> (6 - 2 * p)) & 3) * 85);
    }
    this._picture = next;
    frame = new() { Width = this._width, Height = this._height, Format = PixelFormat.Gray8, PixelData = pixels };
    return true;
  }

  private static void _ApplyDelta(ReadOnlySpan<byte> source, Span<byte> picture) {
    var input = 0;
    var output = 0;
    while (input < source.Length) {
      var command = source[input++];
      var mode = command >> 6;
      var skip = mode switch { 0 or 3 => (command >> 3) & 7, 1 => command & 63, _ => 0 };
      var count = mode switch { 0 or 3 => command & 7, 2 => command & 63, _ => 0 };
      if (skip > picture.Length - output || count > picture.Length - output - skip)
        throw new InvalidDataException("EVA RLE command exceeds the packed picture.");
      output += skip;

      if (mode == 3) {
        // The value is the byte before the cursor, also one the skip passed over; none follows the command.
        if (count != 0) {
          if (output == 0)
            throw new InvalidDataException("EVA RLE repeat command has no byte before it.");
          picture.Slice(output, count).Fill(picture[output - 1]);
        }
      } else {
        if (count > source.Length - input)
          throw new InvalidDataException("EVA RLE literal command is truncated.");
        source.Slice(input, count).CopyTo(picture[output..]);
        input += count;
      }
      output += count;
    }
  }
}
