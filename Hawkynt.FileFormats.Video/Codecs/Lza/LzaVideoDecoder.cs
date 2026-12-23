using System;
using System.Buffers.Binary;
using System.IO;
using FileFormat.Core;
using FileFormat.Lza;

namespace FileFormat.Codecs.Lza;

/// <summary>Decodes the persistent eight-bit LZANIM canvas and its VGA palette.</summary>
public sealed class LzaVideoDecoder : IVideoCodecDecoder<LzaVideoDecoder> {

  private readonly int _width;
  private readonly int _height;
  private readonly byte _version;
  private readonly byte[] _canvas;
  private readonly byte[] _palette = new byte[LzaRecord.PALETTE_SIZE];

  private LzaVideoDecoder(int width, int height, byte version) {
    this._width = width;
    this._height = height;
    this._version = version;
    this._canvas = new byte[width * height];
  }

  public static string CodecName => "LZANIM";

  public static bool Accepts(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    return stream.Kind == MediaStreamKind.Video
           && (stream.Codec.EqualsIgnoringCase(LzaContainer.Codec) || string.Equals(stream.CodecId, CodecName, StringComparison.OrdinalIgnoreCase));
  }

  public static LzaVideoDecoder Create(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    if (!Accepts(stream))
      throw new NotSupportedException("The stream is not LZANIM.");

    if (stream.CodecPrivateData.Length != 1 || stream.CodecPrivateData.Span[0] is not (1 or 2))
      throw new NotSupportedException("LZANIM requires a version 1 or 2 codec configuration.");

    if (stream.Width <= 0 || stream.Height <= 0 || (long)stream.Width * stream.Height > 64 * 1024 * 1024)
      throw new InvalidDataException("LZANIM canvas dimensions are invalid or exceed 64 MiB.");

    return new(stream.Width, stream.Height, stream.CodecPrivateData.Span[0]);
  }

  public bool TryDecode(CodedPacket packet, out RawImage frame) {
    var data = packet.Data.Span;
    if (LzaRecord.Measure(data, this._version) != data.Length)
      throw new InvalidDataException("LZANIM packet contains trailing record data.");

    if (data[0] == 2) {
      var palette = data[3..];
      for (var i = 0; i < palette.Length; ++i) {
        var component = palette[i];
        if (component > 63)
          throw new InvalidDataException("LZANIM VGA palette component exceeds six bits.");
        this._palette[i] = (byte)((component << 2) | (component >> 4));
      }

      // A palette record is not a frame: its colours show with the next pixel record.
      frame = default!;
      return false;
    }

    this._DecodePixels(data);

    frame = new() {
      Width = this._width,
      Height = this._height,
      Format = PixelFormat.Indexed8,
      PixelData = (byte[])this._canvas.Clone(),
      Palette = (byte[])this._palette.Clone(),
      PaletteCount = 256,
    };
    return true;
  }

  private void _DecodePixels(ReadOnlySpan<byte> data) {
    var count = BinaryPrimitives.ReadUInt16LittleEndian(data[1..]);
    var at = 3;
    var pixel = 0;
    for (var block = 0; block < count; ++block) {
      var descriptor = LzaRecord.ReadBlock(data[at..], this._version);
      at += descriptor.HeaderSize;
      var payload = data.Slice(at, descriptor.Size);
      at += descriptor.Size;

      var skip = (long)descriptor.SkipLines * this._width;
      if (skip > this._canvas.Length - pixel)
        throw new InvalidDataException("LZANIM line skip exceeds the canvas.");
      pixel += (int)skip;

      if (payload.IsEmpty)
        continue;

      var destination = this._canvas.AsSpan(pixel);
      switch (descriptor.Method) {
        case 1:
          var written = Lzo1c.Decode(payload, destination);
          if (written % this._width != 0)
            throw new InvalidDataException("LZANIM LZO1C block does not contain whole lines.");
          pixel += written;
          break;
        case 2:
          pixel += _ApplySparse(payload, destination);
          break;
        default:
          throw new NotSupportedException($"LZANIM pixel coding method {descriptor.Method} is not supported.");
      }
    }
  }

  private static int _ApplySparse(ReadOnlySpan<byte> payload, Span<byte> destination) {
    var at = 0;
    var pixel = 0;
    while (at < payload.Length) {
      if (payload.Length - at < 2)
        throw new InvalidDataException("Truncated LZANIM sparse update.");
      var skip = payload[at++];
      var copy = payload[at++];
      if (skip > destination.Length - pixel)
        throw new InvalidDataException("LZANIM sparse skip exceeds the canvas.");
      pixel += skip;
      if (copy > destination.Length - pixel || copy > payload.Length - at)
        throw new InvalidDataException("LZANIM sparse copy exceeds the canvas or packet.");
      payload.Slice(at, copy).CopyTo(destination[pixel..]);
      at += copy;
      pixel += copy;
    }

    return pixel;
  }
}
