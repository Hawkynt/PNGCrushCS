using System;
using System.Buffers.Binary;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>Decodes Creature Shock's 8-bit palette and fixed-size vector-quantized pictures.</summary>
/// <remarks>Adapted from FFmpeg libavcodec/avs.c, copyright (c) 2006 Aurelien Jacobs,
/// LGPL-2.1-or-later. See THIRD-PARTY-NOTICE.CreatureShockAvs.txt.</remarks>
public sealed class CreatureShockAvsVideoDecoder : IVideoCodecDecoder<CreatureShockAvsVideoDecoder> {
  internal const int Width = 318;
  internal const int Height = 198;
  internal static readonly CodecTag Tag = CodecTag.FromCharacters("avs ");

  private byte[]? _indices;
  private byte[] _palette = new byte[256 * 3];

  public static string CodecName => "Creature Shock AVS";

  public static bool Accepts(MediaStreamInfo stream) =>
    stream.Kind == MediaStreamKind.Video && (stream.Codec.EqualsIgnoringCase(Tag) || stream.CodecId == "avs");

  public static CreatureShockAvsVideoDecoder Create(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    ValidateGeometry(stream);
    return new();
  }

  internal static void ValidateGeometry(MediaStreamInfo stream) {
    if (stream.Width != Width || stream.Height != Height || stream.BitsPerPixel is not (0 or 8))
      throw new NotSupportedException("Creature Shock AVS requires 318x198, eight-bit indexed video.");
  }

  public bool TryDecode(CodedPacket packet, out RawImage frame) {
    frame = null!;
    var data = packet.Data.Span;
    if (data.IsEmpty) {
      if (this._indices is null)
        return false;
      frame = this._Picture(this._indices, this._palette);
      return true;
    }

    var palette = (byte[])this._palette.Clone();
    byte[]? indices = null;
    while (!data.IsEmpty) {
      if (data.Length < 4)
        throw new InvalidDataException("Truncated AVS block header.");
      var length = BinaryPrimitives.ReadUInt16LittleEndian(data[2..]);
      if (length < 4 || length > data.Length)
        throw new InvalidDataException("Invalid AVS block length.");
      var payload = data[4..length];
      switch (data[1]) {
        case 3 when indices is null:
          _ReadPalette(payload, palette);
          break;
        case 1 when indices is null:
          indices = this._DecodeVectors(data[0], payload);
          break;
        default:
          throw new InvalidDataException("AVS packet must contain palette updates followed by exactly one video block.");
      }
      data = data[length..];
    }

    if (indices is null)
      throw new InvalidDataException("AVS packet has no picture.");
    this._indices = indices;
    this._palette = palette;
    frame = this._Picture(indices, palette);
    return true;
  }

  private RawImage _Picture(byte[] indices, byte[] palette) => new() {
    Width = Width, Height = Height, Format = PixelFormat.Indexed8,
    PixelData = (byte[])indices.Clone(), Palette = (byte[])palette.Clone(), PaletteCount = 256,
  };

  private static void _ReadPalette(ReadOnlySpan<byte> payload, Span<byte> palette) {
    if (payload.Length < 4)
      throw new InvalidDataException("Truncated AVS palette header.");
    var first = BinaryPrimitives.ReadUInt16LittleEndian(payload);
    var count = BinaryPrimitives.ReadUInt16LittleEndian(payload[2..]);
    if (first >= 256 || first + count > 256 || payload.Length < 4 + 3 * count)
      throw new InvalidDataException("Invalid AVS palette range or length.");
    for (var i = 0; i < count * 3; ++i) {
      var value = payload[4 + i];
      if (value > 63)
        throw new InvalidDataException("AVS palette component exceeds six bits.");
      palette[first * 3 + i] = ChannelScaling.Expand6(value);
    }
  }

  private byte[] _DecodeVectors(byte subtype, ReadOnlySpan<byte> payload) {
    var (width, height) = subtype switch {
      0 or 1 => (3, 3),
      2 => (2, 2),
      3 => (2, 3),
      _ => throw new NotSupportedException($"Creature Shock AVS video subtype {subtype} is not defined."),
    };
    var vectorSize = width * height;
    var dictionaryLength = 256 * vectorSize;
    var rowBytes = (Width / width + 7) / 8;
    var mapLength = subtype == 0 ? 0 : rowBytes * (Height / height);
    if (payload.Length < dictionaryLength + mapLength)
      throw new InvalidDataException("Truncated AVS vector dictionary or change map.");
    if (subtype != 0 && this._indices is null)
      throw new InvalidDataException("AVS predicted picture has no reference picture.");
    var indices = subtype == 0 ? new byte[Width * Height] : (byte[])this._indices!.Clone();
    var cursor = dictionaryLength + mapLength;
    for (var y = 0; y < Height; y += height)
      for (var x = 0; x < Width; x += width) {
        var column = x / width;
        if (subtype != 0 && (payload[dictionaryLength + y / height * rowBytes + column / 8] & (0x80 >> (column % 8))) == 0)
          continue;
        if (cursor >= payload.Length)
          throw new InvalidDataException("Truncated AVS vector indices.");
        var vector = payload.Slice(payload[cursor++] * vectorSize, vectorSize);
        for (var row = 0; row < height; ++row)
          vector.Slice(row * width, width).CopyTo(indices.AsSpan((y + row) * Width + x, width));
      }
    return indices;
  }
}
