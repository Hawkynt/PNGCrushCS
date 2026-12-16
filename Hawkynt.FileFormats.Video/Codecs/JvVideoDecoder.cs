using System;
using System.Buffers.Binary;
using System.IO;
using FileFormat.Codecs.Mpeg;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>Decodes Bitmap Brothers JV palette-indexed pictures and their persistent BTC blocks.</summary>
/// <remarks>Adapted from FFmpeg's jvdec.c, copyright (c) 2011 Peter Ross, LGPL-2.1-or-later.
/// See Codecs/Jv/FORMAT.md for the packet contract and traversal order.</remarks>
public sealed class JvVideoDecoder : IVideoCodecDecoder<JvVideoDecoder> {
  internal static readonly CodecTag Tag = CodecTag.FromCharacters("JV  ");
  private static readonly CodecTag _NullPaddedTag = new(0x766A);
  internal const int PaletteBytes = 256 * 3;
  private readonly int _width;
  private readonly int _height;
  private byte[] _canvas;
  private byte[] _palette = new byte[PaletteBytes];

  public static string CodecName => "Bitmap Brothers JV video";

  public static bool Accepts(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    return stream.Kind == MediaStreamKind.Video && (stream.Codec.EqualsIgnoringCase(Tag)
      || stream.Codec.EqualsIgnoringCase(_NullPaddedTag)
      || string.Equals(stream.CodecId, "jv", StringComparison.OrdinalIgnoreCase));
  }

  internal static void ValidateStream(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    if (stream.Kind != MediaStreamKind.Video || stream.BitsPerPixel is not (0 or 8))
      throw new NotSupportedException("JV requires an eight-bit video stream.");
    if (stream.Width <= 0 || stream.Height <= 0 || (stream.Width & 7) != 0 || (stream.Height & 7) != 0
      || (long)stream.Width * stream.Height > 64 * 1024 * 1024)
      throw new NotSupportedException("JV requires positive dimensions divisible by eight and at most 64 Mi pixels.");
  }

  public static JvVideoDecoder Create(MediaStreamInfo stream) {
    ValidateStream(stream);
    return new(stream.Width, stream.Height);
  }

  private JvVideoDecoder(int width, int height) {
    this._width = width;
    this._height = height;
    this._canvas = new byte[width * height];
  }

  internal static byte ExpandComponent(int value) => (byte)((value << 2) | (value >> 4));

  public bool TryDecode(CodedPacket packet, out RawImage frame) {
    frame = null!;
    var data = packet.Data.Span;
    if (data.IsEmpty)
      return false;
    if (data.Length < 5)
      throw new InvalidDataException("A JV packet is missing its five-byte preamble.");
    var length = BinaryPrimitives.ReadInt32LittleEndian(data);
    var type = data[4];
    if (length < 0 || length > 0xFFFFFF || length > data.Length - 5)
      throw new InvalidDataException("A JV packet has an invalid video length.");
    var video = data.Slice(5, length);
    var paletteData = data[(5 + length)..];
    if (paletteData.Length is not (0 or PaletteBytes))
      throw new InvalidDataException("A JV packet has an incomplete or oversized palette.");
    var palette = this._palette;
    if (!paletteData.IsEmpty) {
      palette = new byte[PaletteBytes];
      for (var i = 0; i < palette.Length; ++i) {
        if (paletteData[i] > 63)
          throw new InvalidDataException("A JV palette component exceeds six bits.");
        palette[i] = ExpandComponent(paletteData[i]);
      }
    }

    if (length == 0) {
      this._palette = palette;
      return false;
    }

    var canvas = (byte[])this._canvas.Clone();
    switch (type) {
      case 0:
      case 1:
        var reader = new MpegBitReader(video);
        try {
          for (var y = 0; y < this._height; y += 8)
            for (var x = 0; x < this._width; x += 8)
              this._DecodeBlock(ref reader, canvas, x, y, 8);
        } catch (InvalidDataException ex) {
          throw new InvalidDataException("A JV packet ends inside a BTC block.", ex);
        }
        break;
      case 2:
        if (length != 1)
          throw new InvalidDataException("A JV solid picture requires exactly one index.");
        canvas.AsSpan().Fill(video[0]);
        break;
      default:
        throw new NotSupportedException($"JV video compression type {type} is not supported.");
    }

    this._canvas = canvas;
    this._palette = palette;
    frame = new() {
      Width = this._width, Height = this._height, Format = PixelFormat.Indexed8,
      PixelData = (byte[])canvas.Clone(), Palette = (byte[])palette.Clone(), PaletteCount = 256,
    };
    return true;
  }

  private void _DecodeBlock(ref MpegBitReader reader, byte[] canvas, int x, int y, int size) {
    switch (reader.ReadBits(2)) {
      case 0:
        return;
      case 1:
        var value = (byte)reader.ReadBits(8);
        for (var row = 0; row < size; ++row)
          canvas.AsSpan((y + row) * this._width + x, size).Fill(value);
        return;
      case 2:
        var zero = (byte)reader.ReadBits(8);
        var one = (byte)reader.ReadBits(8);
        for (var row = 0; row < size; ++row) {
          var targetRow = size switch { 8 => 7 - row, 4 => row ^ 2, _ => row };
          for (var col = 0; col < size; ++col)
            canvas[(y + targetRow) * this._width + x + col] = reader.ReadBit() == 0 ? zero : one;
        }
        return;
      case 3:
        if (size == 2) {
          for (var row = 0; row < 2; ++row)
            for (var col = 0; col < 2; ++col)
              canvas[(y + row) * this._width + x + col] = (byte)reader.ReadBits(8);
          return;
        }
        var half = size / 2;
        for (var dy = 0; dy < size; dy += half)
          for (var dx = 0; dx < size; dx += half)
            this._DecodeBlock(ref reader, canvas, x + dx, y + dy, half);
        return;
    }
  }
}
