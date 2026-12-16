using System;
using System.Buffers.Binary;
using System.IO;
using FileFormat.Core;
using FileFormat.Fla;

namespace FileFormat.Codecs;

/// <summary>Decodes the indexed picture state of Little Big Adventure V1.3 movies.</summary>
public sealed class FlaVideoDecoder : IVideoCodecDecoder<FlaVideoDecoder> {

  private const int _WIDTH = 320;
  private const int _HEIGHT = 200;
  private readonly byte[] _pixels = new byte[_WIDTH * _HEIGHT];
  private readonly byte[] _palette = new byte[256 * 3];

  private FlaVideoDecoder() { }

  public static string CodecName => "Little Big Adventure FLA";

  public static bool Accepts(MediaStreamInfo stream)
    => stream.Kind == MediaStreamKind.Video && stream.Codec.EqualsIgnoringCase(CodecTag.FromCharacters("fla "));

  public static FlaVideoDecoder Create(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    if (!Accepts(stream) || stream.Width != _WIDTH || stream.Height != _HEIGHT || stream.BitsPerPixel is not (0 or 8))
      throw new NotSupportedException("FLA picture decoding requires a 320x200 indexed V1.3 stream.");
    return new();
  }

  public bool TryDecode(CodedPacket packet, out RawImage frame) {
    if (packet.ContainerPrivateData.Length != 2)
      throw new InvalidDataException("FLA picture packet lacks its opcode count.");
    var count = packet.ContainerPrivateData.Span[0];
    var data = packet.Data.Span;
    for (var i = 0; i < count; ++i) {
      if (data.Length < 4)
        throw new InvalidDataException("Truncated FLA picture opcode.");
      var opcode = data[0];
      var length = BinaryPrimitives.ReadUInt16LittleEndian(data[2..]);
      data = data[4..];
      if (length > data.Length)
        throw new InvalidDataException("Truncated FLA picture opcode body.");

      var body = data[..length];
      data = data[length..];
      switch (opcode) {
        case 1:
          this._UpdatePalette(body);
          break;
        case 2 or 3 or 4 or 5:
          // Game effects and external sample commands do not change the stored picture.
          break;
        case 6:
          if (body.Length < 4)
            throw new InvalidDataException("Truncated FLA delta header.");
          var first = BinaryPrimitives.ReadUInt16LittleEndian(body);
          var rows = BinaryPrimitives.ReadUInt16LittleEndian(body[2..]);
          if (first + rows > _HEIGHT)
            throw new InvalidDataException("FLA delta exceeds the picture height.");
          FlaPictureRows.Process(body[4..], this._pixels, _WIDTH, first, rows, delta: true);
          break;
        case 7:
          this._pixels.AsSpan().Clear();
          break;
        case 8:
          FlaPictureRows.Process(body, this._pixels, _WIDTH, 0, _HEIGHT, delta: false);
          break;
        case 9 or 16:
          if (body.Length < this._pixels.Length)
            throw new InvalidDataException("Truncated FLA raw picture.");
          body[..this._pixels.Length].CopyTo(this._pixels);
          break;
        default:
          throw new NotSupportedException($"FLA picture opcode {opcode} is not supported.");
      }
    }

    frame = new() {
      Width = _WIDTH,
      Height = _HEIGHT,
      Format = PixelFormat.Indexed8,
      PixelData = (byte[])this._pixels.Clone(),
      Palette = (byte[])this._palette.Clone(),
      PaletteCount = 256,
    };
    return true;
  }

  private void _UpdatePalette(ReadOnlySpan<byte> body) {
    if (body.Length < 4)
      throw new InvalidDataException("Truncated FLA palette header.");
    var count = BinaryPrimitives.ReadUInt16LittleEndian(body);
    var first = BinaryPrimitives.ReadUInt16LittleEndian(body[2..]);
    if (first + count > 256 || body.Length < 4 + 3 * count)
      throw new InvalidDataException("Invalid FLA palette range or length.");
    body.Slice(4, 3 * count).CopyTo(this._palette.AsSpan(3 * first));
  }

}
