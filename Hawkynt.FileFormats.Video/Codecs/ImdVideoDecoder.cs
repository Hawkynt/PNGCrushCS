using System;
using System.Buffers.Binary;
using System.IO;
using FileFormat.Codecs.Vmd;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>Reconstructs Coktel Vision IMD pictures on an indexed persistent canvas.</summary>
public sealed class ImdVideoDecoder : IVideoCodecDecoder<ImdVideoDecoder> {
  private const int _MAX_PIXELS = 16 * 1024 * 1024;
  private static readonly CodecTag _TAG = CodecTag.FromCharacters("IMD ");
  private readonly int _width;
  private readonly int _height;
  private readonly int _x;
  private readonly int _y;
  private readonly byte[] _palette = new byte[768];
  private readonly byte[] _canvas;

  public static string CodecName => "Coktel Vision IMD Video";

  public static bool Accepts(MediaStreamInfo stream)
    => stream.Kind == MediaStreamKind.Video && stream.Codec.EqualsIgnoringCase(_TAG);

  public static ImdVideoDecoder Create(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    return new(stream);
  }

  private ImdVideoDecoder(MediaStreamInfo stream) {
    var header = stream.CodecPrivateData.Span;
    if (header.Length < 786 || stream.Width <= 0 || stream.Height <= 0
        || (long)stream.Width * stream.Height > _MAX_PIXELS)
      throw new InvalidDataException("Invalid IMD video header or canvas size.");
    this._width = stream.Width;
    this._height = stream.Height;
    this._x = BinaryPrimitives.ReadInt16LittleEndian(header[6..]);
    this._y = BinaryPrimitives.ReadInt16LittleEndian(header[8..]);
    this._canvas = new byte[this._width * this._height];
    this._UpdatePalette(header.Slice(18, 768), 0);
  }

  public bool TryDecode(CodedPacket packet, out RawImage frame) {
    var metadata = packet.ContainerPrivateData.Span;
    if (metadata.Length is not (16 or 784))
      throw new InvalidDataException("IMD picture lacks its rectangle or has an invalid palette record.");
    if (metadata.Length == 784)
      this._UpdatePalette(metadata[16..], 0);
    var payload = packet.Data.Span;
    if (!payload.IsEmpty) {
      var left = (long)BinaryPrimitives.ReadInt32LittleEndian(metadata) - this._x;
      var top = (long)BinaryPrimitives.ReadInt32LittleEndian(metadata[4..]) - this._y;
      var width = BinaryPrimitives.ReadInt32LittleEndian(metadata[8..]);
      var height = BinaryPrimitives.ReadInt32LittleEndian(metadata[12..]);
      if (width <= 0 || height <= 0 || (long)width * height > _MAX_PIXELS)
        throw new InvalidDataException("Invalid IMD picture rectangle size.");

      var type = payload[0];
      payload = payload[1..];
      if ((type & 0x10) != 0) {
        if (payload.Length < 49)
          throw new InvalidDataException("Truncated IMD partial palette.");
        var start = payload[0];
        this._UpdatePalette(payload.Slice(1, Math.Min(16, 256 - start) * 3), start);
        payload = payload[49..];
        type &= 0xEF;
      }
      if ((type & 0x80) != 0) {
        payload = VmdLzDecoder.Decode(payload, checked(width * height * 2 + 1024));
        type &= 0x7F;
      }

      var horizontal = type == 0x42 ? 4 : 1;
      var vertical = type is 1 or 2 or 0x42 ? 1 : 2;
      var raw = (type & 0x0F) == 2;
      var cursor = 0;
      for (var row = 0; row < height; row += vertical) {
        if (raw) {
          for (var column = 0; column < width; column += horizontal)
            this._Paint(left, top, width, height, column, row, horizontal, vertical, _Next(payload, ref cursor));
          continue;
        }

        for (var column = 0; column < width;) {
          var run = _Next(payload, ref cursor);
          var count = Math.Min((run & 0x7F) + 1, width - column);
          if ((run & 0x80) != 0)
            for (var i = 0; i < count; ++i)
              this._Paint(left, top, width, height, column + i, row, 1, vertical, _Next(payload, ref cursor));
          column += count;
        }
      }
    }

    frame = new() {
      Width = this._width, Height = this._height, Format = PixelFormat.Indexed8,
      PixelData = (byte[])this._canvas.Clone(), Palette = (byte[])this._palette.Clone(), PaletteCount = 256,
    };
    return true;
  }

  private void _Paint(long left, long top, int width, int height, int column, int row, int repeatX, int repeatY, byte value) {
    for (var dy = 0; dy < repeatY && row + dy < height; ++dy) {
      var y = top + row + dy;
      if (y < 0 || y >= this._height)
        continue;
      for (var dx = 0; dx < repeatX && column + dx < width; ++dx) {
        var x = left + column + dx;
        if (x >= 0 && x < this._width)
          this._canvas[(int)y * this._width + (int)x] = value;
      }
    }
  }

  private void _UpdatePalette(ReadOnlySpan<byte> source, int start) {
    for (var i = 0; i < source.Length; ++i) {
      if (source[i] > 63)
        throw new InvalidDataException("IMD VGA palette channel exceeds 63.");
      this._palette[start * 3 + i] = (byte)(source[i] << 2);
    }
  }

  private static byte _Next(ReadOnlySpan<byte> data, ref int cursor) {
    if (cursor >= data.Length)
      throw new InvalidDataException("Truncated IMD picture data.");
    return data[cursor++];
  }
}
