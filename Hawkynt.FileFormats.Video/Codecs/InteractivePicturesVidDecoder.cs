using System;
using System.Buffers.Binary;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>Decodes the documented raw and solid 8x8 tile subset of Interactive Pictures VID.</summary>
/// <remarks>Mask and scan-order opcodes are refused pending independent format evidence.</remarks>
public sealed class InteractivePicturesVidDecoder : IVideoCodecDecoder<InteractivePicturesVidDecoder> {

  private readonly int _width;
  private readonly int _height;
  private byte[] _palette = new byte[768];

  private InteractivePicturesVidDecoder(MediaStreamInfo stream) {
    this._width = stream.Width;
    this._height = stream.Height;
    _ExpandPalette(stream.CodecPrivateData.Span, this._palette);
  }

  public static string CodecName => "Interactive Pictures VID";

  public static bool Accepts(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    return stream.Kind == MediaStreamKind.Video && stream.Codec.EqualsIgnoringCase(CodecTag.FromCharacters("IVD "));
  }

  public static InteractivePicturesVidDecoder Create(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    if (!Accepts(stream))
      throw new NotSupportedException("Interactive Pictures VID decoder requires an IVD video stream.");
    if (stream.Width is < 8 or > 320 || stream.Height is < 8 or > 240 || stream.Width % 8 != 0 || stream.Height % 8 != 0)
      throw new NotSupportedException("Interactive Pictures VID picture decoding requires complete 8x8 tiles.");
    if (stream.CodecPrivateData.Length > 768 || stream.CodecPrivateData.Length % 3 != 0)
      throw new InvalidDataException("Interactive Pictures VID initial palette is invalid.");
    return new(stream);
  }

  public bool TryDecode(CodedPacket packet, out RawImage frame) {
    var data = packet.Data.Span;
    if (data.Length < 2)
      throw new InvalidDataException("Interactive Pictures VID packet has no palette length.");
    var paletteLength = BinaryPrimitives.ReadUInt16LittleEndian(data);
    if (paletteLength > 768 || paletteLength % 3 != 0 || paletteLength > data.Length - 2)
      throw new InvalidDataException("Interactive Pictures VID palette update is invalid.");
    var palette = (byte[])this._palette.Clone();
    _ExpandPalette(data.Slice(2, paletteLength), palette.AsSpan(768 - paletteLength));
    var coded = data[(2 + paletteLength)..];
    var pixels = new byte[this._width * this._height];
    var at = 0;
    for (var y = 0; y < this._height; y += 8)
      for (var x = 0; x < this._width; x += 8) {
        if (at >= coded.Length)
          throw new InvalidDataException("Interactive Pictures VID tile opcode is truncated.");
        var opcode = coded[at++];
        switch (opcode) {
          case 0x00:
            if (coded.Length - at < 64)
              throw new InvalidDataException("Interactive Pictures VID raw tile is truncated.");
            for (var row = 0; row < 8; ++row)
              coded.Slice(at + row * 8, 8).CopyTo(pixels.AsSpan((y + row) * this._width + x, 8));
            at += 64;
            break;
          case 0xff:
            if (at >= coded.Length)
              throw new InvalidDataException("Interactive Pictures VID solid tile is truncated.");
            var color = coded[at++];
            for (var row = 0; row < 8; ++row)
              pixels.AsSpan((y + row) * this._width + x, 8).Fill(color);
            break;
          default:
            throw new NotSupportedException($"Interactive Pictures VID tile opcode 0x{opcode:X2} is not implemented.");
        }
      }
    if (at != coded.Length)
      throw new InvalidDataException("Interactive Pictures VID has trailing coded tile bytes.");
    this._palette = palette;
    frame = new() {
      Width = this._width, Height = this._height, Format = PixelFormat.Indexed8,
      PixelData = pixels, Palette = (byte[])palette.Clone(), PaletteCount = 256,
    };
    return true;
  }

  private static void _ExpandPalette(ReadOnlySpan<byte> source, Span<byte> destination) {
    for (var i = 0; i < source.Length; ++i) {
      var value = source[i];
      if (value > 63)
        throw new InvalidDataException("Interactive Pictures VID VGA palette component exceeds six bits.");
      destination[i] = (byte)((value << 2) | (value >> 4));
    }
  }
}
