using System;
using System.Buffers.Binary;
using System.IO;
using System.Text;
using FileFormat.Core;
using FileFormat.Cup;

namespace FileFormat.Codecs;

/// <summary>Decodes CUP indexed pictures and palette changes over a persistent canvas.</summary>
public sealed class CupVideoDecoder : IVideoCodecDecoder<CupVideoDecoder> {

  private readonly int _width;
  private readonly int _height;
  private readonly byte[] _pixels;
  private readonly byte[] _palette = new byte[768];

  private CupVideoDecoder(MediaStreamInfo stream) {
    this._width = stream.Width;
    this._height = stream.Height;
    this._pixels = new byte[stream.Width * stream.Height];
    stream.CodecPrivateData.Span.CopyTo(this._palette);
  }

  public static string CodecName => "CUP";

  public static bool Accepts(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    return stream.Kind == MediaStreamKind.Video && stream.Codec.EqualsIgnoringCase(CupContainer.VideoCodec);
  }

  public static CupVideoDecoder Create(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    if (!Accepts(stream) || stream.Width <= 0 || stream.Height <= 0
        || (long)stream.Width * stream.Height > 64 * 1024 * 1024
        || stream.BitsPerPixel is not (0 or 8) || stream.CodecPrivateData.Length is not (0 or 768))
      throw new NotSupportedException("CUP requires bounded 8-bit indexed geometry and an optional full RGB palette.");
    return new(stream);
  }

  public bool TryDecode(CodedPacket packet, out RawImage frame) {
    this._Apply(packet.Data.Span, true);
    frame = new() {
      Width = this._width,
      Height = this._height,
      Format = PixelFormat.Indexed8,
      PixelData = (byte[])this._pixels.Clone(),
      Palette = (byte[])this._palette.Clone(),
      PaletteCount = 256,
    };
    return true;
  }

  private void _Apply(ReadOnlySpan<byte> commands, bool allowCompressed) {
    while (!commands.IsEmpty) {
      var body = CupTriLz.TakeChunk(ref commands, out var tag);
      if (tag.SequenceEqual("RGBS"u8)) {
        if (body.Length != 768)
          throw new InvalidDataException("CUP RGBS has an invalid palette length.");
        body.CopyTo(this._palette);
      } else if (tag.SequenceEqual("FRAM"u8))
        this._DrawRows(body);
      else if (tag.SequenceEqual("SRLE"u8))
        this._DrawLinear(body);
      else if (tag.SequenceEqual("LZSS"u8) && allowCompressed)
        this._Apply(CupTriLz.Expand(body), false);
      else if (tag.SequenceEqual("RATE"u8) || tag.SequenceEqual("SNDE"u8)) {
        // Timing and sound commands do not change the indexed canvas.
      } else if (tag.SequenceEqual("TOIL"u8))
        _CheckOfflineCommands(body);
      else
        throw new NotSupportedException($"Unsupported CUP playback command {Encoding.ASCII.GetString(tag)}.");
    }
  }

  private static void _CheckOfflineCommands(ReadOnlySpan<byte> data) {
    var count = _U16(ref data);
    for (var i = 0; i < count; ++i) {
      var size = _Byte(ref data);
      if (size == 0 && _U16(ref data) == 0)
        throw new InvalidDataException("CUP TOIL has an empty command.");
      var code = (int)_Byte(ref data);
      if (code == 0)
        code = _U16(ref data);
      // A stop or sound-channel wait does not modify the picture in offline extraction.
      if (code == 7) {
        var channel = BinaryPrimitives.ReadUInt32LittleEndian(_Take(ref data, 4));
        if (channel >= 8)
          throw new InvalidDataException("CUP TOIL references an invalid sound channel.");
      } else if (code != 1)
        throw new NotSupportedException($"Unsupported CUP TOIL opcode {code}.");
    }
    if (!data.IsEmpty)
      throw new InvalidDataException("Unexpected bytes after CUP TOIL commands.");
  }

  private void _DrawRows(ReadOnlySpan<byte> data) {
    var flags = _Byte(ref data);
    if ((flags & 0x80) == 0)
      return;
    if ((flags & 1) != 0)
      throw new NotSupportedException("CUP explicit FRAM format is not supported.");
    if ((flags & 2) == 0)
      throw new NotSupportedException("CUP FRAM without an explicit rectangle is not supported.");
    var (left, top, width, height) = this._Rectangle(ref data);

    for (var y = top; y < top + height; ++y) {
      var encodedLength = _U16(ref data);
      var row = _Take(ref data, encodedLength);
      if (row.IsEmpty)
        continue;
      var destination = this._pixels.AsSpan(y * this._width + left, width);
      while (!destination.IsEmpty) {
        var control = _Byte(ref row);
        var skip = (control & 1) != 0;
        var count = skip ? control / 2 : control / 4 + 1;
        if (count == 0 || count > destination.Length)
          throw new InvalidDataException("CUP TRLE run exceeds its row or cannot advance.");
        if (!skip) {
          if ((control & 2) != 0)
            destination[..count].Fill(_Byte(ref row));
          else
            _Take(ref row, count).CopyTo(destination);
        }
        destination = destination[count..];
      }
    }
  }

  private void _DrawLinear(ReadOnlySpan<byte> data) {
    this._Rectangle(ref data);
    var colors = _Take(ref data, 32);
    var count = BinaryPrimitives.ReadUInt32LittleEndian(_Take(ref data, 4));
    if (count > this._pixels.Length)
      throw new InvalidDataException("CUP SRLE extent exceeds the canvas.");
    var destination = this._pixels.AsSpan(0, (int)count);
    while (!destination.IsEmpty) {
      var control = _Byte(ref data);
      int run;
      byte color = 0;
      var draw = false;
      if ((control & 1) != 0)
        run = control == 1 ? 1 + _U16(ref data) : control / 2;
      else if ((control & 3) == 0)
        run = control / 4 + 1;
      else if ((control & 4) == 0) {
        run = 1;
        draw = true;
        color = colors[control / 8];
      } else {
        run = control / 8;
        if (run == 0)
          run = 1 + _Byte(ref data);
        color = _Byte(ref data);
        draw = true;
      }
      if (run > destination.Length)
        throw new InvalidDataException("CUP SRLE run exceeds its declared extent.");
      if (draw)
        destination[..run].Fill(color);
      destination = destination[run..];
    }
  }

  private (int Left, int Top, int Width, int Height) _Rectangle(ref ReadOnlySpan<byte> data) {
    var left = _U16(ref data);
    var top = _U16(ref data);
    var right = _U16(ref data);
    var bottom = _U16(ref data);
    if (right < left || bottom < top || right >= this._width || bottom >= this._height)
      throw new InvalidDataException("CUP rectangle lies outside the canvas.");
    return (left, top, right - left + 1, bottom - top + 1);
  }

  private static ReadOnlySpan<byte> _Take(ref ReadOnlySpan<byte> data, int length) {
    if (length > data.Length)
      throw new InvalidDataException("Truncated CUP picture command.");
    var result = data[..length];
    data = data[length..];
    return result;
  }

  private static byte _Byte(ref ReadOnlySpan<byte> data) => _Take(ref data, 1)[0];

  private static int _U16(ref ReadOnlySpan<byte> data) => BinaryPrimitives.ReadUInt16LittleEndian(_Take(ref data, 2));
}
