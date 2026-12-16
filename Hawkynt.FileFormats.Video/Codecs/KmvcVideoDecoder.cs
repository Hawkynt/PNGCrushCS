using System;
using System.Buffers.Binary;
using System.IO;
using FileFormat.Core;
using FileFormat.Avi;

namespace FileFormat.Codecs;

/// <summary>Decodes Karl Morton's PAL8 video codec (KMVC), including intra and inter block trees.</summary>
/// <remarks>
/// Adapted from FFmpeg libavcodec/kmvc.c, copyright (c) 2006 Konstantin Shishkov,
/// LGPL-2.1-or-later; this adaptation is distributed under LGPL-3.0-or-later.
/// See https://github.com/FFmpeg/FFmpeg/blob/master/libavcodec/kmvc.c.
/// </remarks>
public sealed class KmvcVideoDecoder : IVideoCodecDecoder<KmvcVideoDecoder> {
  private const int _STRIDE = 320;
  private const int _HEIGHT = 200;
  private const int _CANVAS_SIZE = _STRIDE * _HEIGHT;
  private static readonly CodecTag _Tag = CodecTag.FromCharacters("KMVC");
  private readonly int _width;
  private readonly int _height;
  private readonly int _paletteSize;
  private byte[] _palette = new byte[256 * 3];
  private byte[] _previous = new byte[_CANVAS_SIZE];

  public static string CodecName => "Karl Morton's Video Codec";

  public static bool Accepts(MediaStreamInfo stream) =>
    stream.Kind == MediaStreamKind.Video && stream.Codec.EqualsIgnoringCase(_Tag);

  public static KmvcVideoDecoder Create(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    ValidateGeometry(stream);
    return new(stream);
  }

  internal static void ValidateGeometry(MediaStreamInfo stream) {
    if (stream.Kind != MediaStreamKind.Video || stream.Width is < 1 or > _STRIDE || stream.Height is < 1 or > _HEIGHT)
      throw new NotSupportedException("KMVC requires video dimensions within 1x1 to 320x200.");
    if (stream.BitsPerPixel is not (0 or 8))
      throw new NotSupportedException("KMVC supports PAL8 only.");
  }

  private KmvcVideoDecoder(MediaStreamInfo stream) {
    this._width = stream.Width;
    this._height = stream.Height;
    var format = stream.CodecPrivateData.Span;
    // AVI and Matroska VFW carry BITMAPINFOHEADER before the codec's private bytes.
    if (format.Length >= 40 && BinaryPrimitives.ReadUInt32LittleEndian(format) == 40)
      format = format[40..];
    this._paletteSize = format.Length >= 12 ? BinaryPrimitives.ReadUInt16LittleEndian(format[10..]) : 127;
    if (this._paletteSize > 255)
      throw new InvalidDataException("KMVC palette update exceeds 255 entries.");

    for (var i = 0; i < 256; ++i) {
      var index = i * 3;
      this._palette[index] = this._palette[index + 1] = this._palette[index + 2] = (byte)i;
      if (format.Length != 1036)
        continue;
      this._palette[index] = format[12 + i * 4 + 2];
      this._palette[index + 1] = format[12 + i * 4 + 1];
      this._palette[index + 2] = format[12 + i * 4];
    }
  }

  /// <summary>Decodes a packet; malformed packets leave the previous indices and palette intact.</summary>
  public bool TryDecode(CodedPacket packet, out RawImage frame) {
    var data = packet.Data.Span;
    var palette = (byte[])this._palette.Clone();
    AviPaletteChanges.Apply(packet.ContainerPrivateData.Span, palette);
    if (!data.IsEmpty) {
      if (data.Length < 2)
        throw new InvalidDataException("Truncated KMVC header.");
      var header = data[0];
      var method = header & 15;
      var position = 1;
      if ((header & 0x40) == 0 && method is (0 or 1) && data[1] == 127) {
        if (data.Length < 512)
          throw new InvalidDataException("Truncated KMVC palette event.");
        var start = header & 0x81;
        for (var i = 0; i < 127; ++i)
          data.Slice(4 + i * 4, 3).CopyTo(palette.AsSpan((start + i) * 3, 3));
      } else {
        var legacyIntra = method == 1 && (header & 0x80) != 0 && data.Length > 2;
        if (legacyIntra && (header & 0x40) == 0) {
          if (data.Length < 4)
            throw new InvalidDataException("Truncated legacy KMVC palette header.");
          var start = data[position++];
          var count = data[position++];
          if (start + count > 256 || data.Length - position <= count * 3)
            throw new InvalidDataException("Invalid legacy KMVC palette update.");
          data.Slice(position, count * 3).CopyTo(palette.AsSpan(start * 3));
          position += count * 3;
        } else if ((header & 0x40) != 0) {
          var bytes = this._paletteSize * 3;
          if (data.Length - position <= bytes)
            throw new InvalidDataException("Truncated KMVC palette update.");
          data.Slice(position, bytes).CopyTo(palette.AsSpan(3));
          position += bytes;
        }

        var rootSize = data[position++];
        if (rootSize is not (8 or 16))
          throw new NotSupportedException("KMVC supports 8x8 and 16x16 root blocks only.");
        switch (method) {
          case 0:
          case 1 when position == data.Length && !legacyIntra:
            break;
          case 1:
          case 2:
          case 3:
          case 4:
            var current = new byte[_CANVAS_SIZE];
            var reader = new PacketReader(data[position..]);
            for (var y = 0; y < this._height; y += rootSize)
              for (var x = 0; x < this._width; x += rootSize)
                if (method is 1 or 2)
                  _DecodeLegacyBlock(ref reader, current, this._previous, x, y, rootSize, method == 2);
                else
                  _DecodeBlock(ref reader, current, this._previous, x, y, rootSize, rootSize, method == 4);
            this._previous = current;
            break;
          default:
            throw new NotSupportedException($"Unsupported KMVC compression method {method}.");
        }
      }
    }
    this._palette = palette;

    var pixels = new byte[this._width * this._height];
    for (var y = 0; y < this._height; ++y)
      this._previous.AsSpan(y * _STRIDE, this._width).CopyTo(pixels.AsSpan(y * this._width));
    frame = new() {
      Width = this._width, Height = this._height, Format = PixelFormat.Indexed8,
      PixelData = pixels, Palette = (byte[])this._palette.Clone(), PaletteCount = 256,
    };
    return true;
  }

  private static void _DecodeBlock(ref PacketReader reader, byte[] current, byte[] previous, int x, int y, int size, int rootSize, bool inter) {
    if (reader.Bit()) {
      if (size == 2) {
        for (var dy = 0; dy < 2; ++dy)
          for (var dx = 0; dx < 2; ++dx)
            current[_Address(x + dx, y + dy)] = reader.Byte();
      } else {
        var half = size / 2;
        for (var child = 0; child < 4; ++child)
          _DecodeBlock(ref reader, current, previous, x + (child & 1) * half, y + (child >> 1) * half, half, rootSize, inter);
      }
      return;
    }

    if ((inter || size != rootSize) && reader.Bit()) {
      var mx = 0;
      var my = 0;
      if (size != rootSize) {
        var vector = reader.Byte();
        mx = inter ? (vector & 15) - 8 : -(vector & 15);
        my = inter ? (vector >> 4) - 8 : -(vector >> 4);
        var source = x + mx + (y + my) * _STRIDE;
        if (source < 0 || source > _CANVAS_SIZE - (size - 1) * _STRIDE - size)
          throw new InvalidDataException("Invalid KMVC motion vector.");
      }
      var reference = inter ? previous : current;
      for (var dy = 0; dy < size; ++dy)
        for (var dx = 0; dx < size; ++dx)
          current[_Address(x + dx, y + dy)] = reference[_Address(x + dx + mx, y + dy + my)];
      return;
    }

    var color = reader.Byte();
    for (var dy = 0; dy < size; ++dy)
      for (var dx = 0; dx < size; ++dx)
        current[_Address(x + dx, y + dy)] = color;
  }

  // Historical method 1/2 grammar from MultimediaWiki; unlike modern coding, it descends to
  // individual pixels and has no offset vectors. The previous picture is used only by method 2.
  private static void _DecodeLegacyBlock(ref PacketReader reader, byte[] current, byte[] previous,
    int x, int y, int size, bool inter) {
    if (size > 1 && reader.Bit()) {
      var half = size / 2;
      for (var child = 0; child < 4; ++child)
        _DecodeLegacyBlock(ref reader, current, previous, x + (child & 1) * half, y + (child >> 1) * half, half, inter);
      return;
    }

    var copy = inter && size > 1 && !reader.Bit();
    var color = copy ? (byte)0 : reader.Byte();
    for (var dy = 0; dy < size; ++dy)
      for (var dx = 0; dx < size; ++dx) {
        var address = _Address(x + dx, y + dy);
        current[address] = copy ? previous[address] : color;
      }
  }

  private static int _Address(int x, int y) => Math.Clamp(x + y * _STRIDE, 0, _CANVAS_SIZE - 1);

  private ref struct PacketReader {
    private readonly ReadOnlySpan<byte> _data;
    private int _position;
    private int _flags;
    private int _remaining;

    public PacketReader(ReadOnlySpan<byte> data) {
      this._data = data;
      this._flags = this.Byte();
      this._remaining = 8;
    }

    public byte Byte() {
      if (this._position >= this._data.Length)
        throw new InvalidDataException("Truncated KMVC block tree.");
      return this._data[this._position++];
    }

    public bool Bit() {
      if (this._remaining == 0)
        throw new InvalidDataException("Truncated KMVC flag stream.");
      var result = (this._flags & (1 << --this._remaining)) != 0;
      if (this._remaining == 0 && this._position < this._data.Length) {
        this._flags = this.Byte();
        this._remaining = 8;
      }
      return result;
    }
  }
}
