using System;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>Decodes SGI movie RLE (rle1), preserving the native BGR8 bytes as fixed-palette indices.</summary>
/// <remarks>
/// Adapted from FFmpeg libavcodec/sgirledec.c, copyright (c) 2012 Peter Ross,
/// LGPL-2.1-or-later; distributed here under LGPL-3.0-or-later.
/// </remarks>
public sealed class SgiRleVideoDecoder : IVideoCodecDecoder<SgiRleVideoDecoder> {
  private static readonly CodecTag _Tag = CodecTag.FromCharacters("rle1");
  private readonly int _width;
  private readonly int _height;

  private SgiRleVideoDecoder(int width, int height) {
    this._width = width;
    this._height = height;
  }

  public static string CodecName => "SGI RLE 8-bit (rle1)";

  public static bool Accepts(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    return stream.Kind == MediaStreamKind.Video
      && (stream.Codec.EqualsIgnoringCase(_Tag) || string.Equals(stream.CodecId, "sgirle", StringComparison.OrdinalIgnoreCase));
  }

  public static SgiRleVideoDecoder Create(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    SgiRlePixels.Validate(stream);
    return new(stream.Width, stream.Height);
  }

  public bool TryDecode(CodedPacket packet, out RawImage frame) {
    var data = packet.Data.Span;
    frame = null!;
    if (data.IsEmpty)
      return false;

    var count = this._width * this._height;
    // Even the longest repeat needs two bytes; reject impossible sizes before allocation.
    if ((long)(data.Length / 2) * 191 < count)
      throw new InvalidDataException("SGI RLE packet cannot fill the declared picture.");

    // Validate the entire raster before allocating, including packets made of invalid commands.
    _Walk(data, count, default);
    var pixels = new byte[count];
    _Walk(data, count, pixels);
    frame = new() {
      Width = this._width, Height = this._height, Format = PixelFormat.Indexed8,
      PixelData = pixels, Palette = SgiRlePixels.CreatePalette(), PaletteCount = 256,
    };
    return true;
  }

  private static void _Walk(ReadOnlySpan<byte> data, int count, Span<byte> pixels) {
    var written = 0;
    while (written < count) {
      if (data.IsEmpty)
        throw new InvalidDataException("SGI RLE packet ends before the picture is complete.");
      var opcode = data[0];
      data = data[1..];
      if (opcode is 0 or 192)
        throw new InvalidDataException($"SGI RLE opcode {opcode} is undefined.");

      var literal = opcode > 192;
      var length = Math.Min(literal ? opcode - 192 : opcode, count - written);
      var operands = literal ? length : 1;
      if (data.Length < operands)
        throw new InvalidDataException("SGI RLE run has truncated operands.");

      if (!pixels.IsEmpty) {
        var target = pixels.Slice(written, length);
        if (literal)
          for (var i = 0; i < length; ++i)
            target[i] = SgiRlePixels.ToBgr8(data[i]);
        else
          target.Fill(SgiRlePixels.ToBgr8(data[0]));
      }

      data = data[operands..];
      written += length;
    }
  }
}

internal static class SgiRlePixels {
  internal static void Validate(MediaStreamInfo stream) {
    if (stream.Kind != MediaStreamKind.Video)
      throw new NotSupportedException("SGI RLE requires a video stream.");
    if (stream.Width <= 0 || stream.Height <= 0 || stream.Width > ushort.MaxValue || stream.Height > ushort.MaxValue
        || (long)stream.Width * stream.Height > int.MaxValue / 3)
      throw new NotSupportedException($"SGI RLE picture size {stream.Width}x{stream.Height} is unsupported.");
    if (stream.BitsPerPixel is not (0 or 8))
      throw new NotSupportedException($"SGI RLE requires eight bits per pixel, not {stream.BitsPerPixel}.");
  }

  internal static byte ToBgr8(byte value)
    => (byte)(((value & 0x18) << 3) | ((value & 7) << 3) | (value >> 5));

  internal static byte[] CreatePalette() {
    var palette = new byte[256 * 3];
    for (var i = 0; i < 256; ++i) {
      palette[3 * i] = (byte)(((i & 7) * 255 + 3) / 7);
      palette[3 * i + 1] = (byte)((((i >> 3) & 7) * 255 + 3) / 7);
      palette[3 * i + 2] = (byte)((i >> 6) * 85);
    }
    return palette;
  }
}
