using System;
using System.Buffers.Binary;
using System.IO;
using FileFormat.Codecs.Escape130;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>Decodes Eidos Escape 122: palettised 2x2 BTC macroblocks grouped into 8x8 superblocks.</summary>
/// <remarks>
/// Independently implemented from <see href="https://wiki.multimedia.cx/index.php/Escape_122"/>
/// (sourcing rung 2), corroborated against NihAV's published bitstream behavior. The packet and refusal contract is recorded in Escape122.md.
/// No real sample or independent decoder has been measured against this implementation.
/// </remarks>
public sealed class Escape122VideoDecoder : IVideoCodecDecoder<Escape122VideoDecoder> {

  private const int _MAX_PIXELS = 16_777_216;
  private readonly int _width;
  private readonly int _height;
  private readonly int _blocksWide;
  private readonly int _blockCount;
  private byte[]? _previous;
  private byte[] _palette = new byte[256 * 3];

  private Escape122VideoDecoder(int width, int height) {
    this._width = width;
    this._height = height;
    this._blocksWide = width / 8;
    this._blockCount = this._blocksWide * (height / 8);
  }

  public static string CodecName => "Eidos Escape 122";

  public static bool Accepts(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    return stream.Kind == MediaStreamKind.Video && stream.Codec.Value == 122;
  }

  public static Escape122VideoDecoder Create(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    if (stream.Width <= 0 || stream.Height <= 0 || (long)stream.Width * stream.Height > _MAX_PIXELS)
      throw new InvalidDataException($"Escape 122 picture {stream.Width}x{stream.Height} is outside the supported raster bounds.");
    if ((stream.Width & 7) != 0 || (stream.Height & 7) != 0)
      throw new NotSupportedException("Escape 122 requires complete 8x8 superblocks; partial edge blocks are not documented.");
    if (stream.BitsPerPixel is not (0 or 8))
      throw new NotSupportedException($"Escape 122 is indexed eight-bit video, not {stream.BitsPerPixel}-bit video.");
    return new(stream.Width, stream.Height);
  }

  public bool TryDecode(CodedPacket packet, out RawImage frame) {
    var data = packet.Data.Span;
    if (data.IsEmpty) {
      if (this._previous is null)
        throw new InvalidDataException("An empty Escape 122 packet cannot repeat a picture before the first frame.");
    } else {
      this._Decode(data);
    }

    frame = new() {
      Width = this._width,
      Height = this._height,
      Format = PixelFormat.Indexed8,
      PixelData = (byte[])this._previous!.Clone(),
      Palette = (byte[])this._palette.Clone(),
      PaletteCount = 256,
    };
    return true;
  }

  private void _Decode(ReadOnlySpan<byte> data) {
    if (data.Length < 10)
      throw new InvalidDataException("Escape 122 packet is missing its frame header or palette length.");
    if (BinaryPrimitives.ReadUInt32LittleEndian(data) != 0x116)
      throw new InvalidDataException("Escape 122 packet does not start with the codec marker 0x116.");
    if (BinaryPrimitives.ReadUInt32LittleEndian(data[4..]) != (uint)data.Length)
      throw new InvalidDataException("Escape 122 frame length does not match the packet.");
    data = data[8..];
    var paletteLength = BinaryPrimitives.ReadUInt16LittleEndian(data);
    if (paletteLength > 770 || paletteLength > data.Length - 2)
      throw new InvalidDataException("Escape 122 palette length exceeds the packet or the 256-entry palette.");

    // Keep the entire update transactional: even a late bitstream error must not change history.
    var palette = (byte[])this._palette.Clone();
    var entries = paletteLength / 3;
    for (var i = 0; i < entries; ++i) {
      var at = i * 3;
      palette[at] = _Expand(data[2 + at]);
      palette[at + 1] = _Expand(data[2 + at + 1]);
      palette[at + 2] = _Expand(data[2 + at + 2]);
    }

    var payload = data[(2 + paletteLength)..];
    if (payload.Length > int.MaxValue / 8)
      throw new InvalidDataException("Escape 122 compressed frame exceeds the bit reader's range.");
    var pixels = this._previous is null ? new byte[this._width * this._height] : (byte[])this._previous.Clone();
    var bits = new Escape130BitReader(payload);
    try {
      for (var block = 0; block < this._blockCount;) {
        var skip = _ReadSkip(ref bits);
        if (skip > this._blockCount - block)
          throw new InvalidDataException("Escape 122 skip extends beyond the picture.");
        block += skip;
        if (block == this._blockCount)
          break;

        var origin = block / this._blocksWide * 8 * this._width + block % this._blocksWide * 8;
        while (bits.ReadBit() == 0) {
          var macroblock = _ReadMacroblock(ref bits);
          var mask = bits.ReadBits(16);
          for (var i = 0; i < 16; ++i)
            if ((mask & (1 << i)) != 0)
              this._Paint(pixels, origin, i, macroblock);
        }

        if (bits.ReadBit() == 0) {
          var mask = bits.ReadBits(16);
          for (var i = 0; i < 16; ++i)
            if ((mask & (1 << i)) != 0)
              this._Paint(pixels, origin, i, _ReadMacroblock(ref bits));
        }

        ++block;
      }
    } catch (InvalidDataException ex) {
      throw new InvalidDataException("Invalid Escape 122 superblock bitstream.", ex);
    }

    this._previous = pixels;
    this._palette = palette;
  }

  private static byte _Expand(byte component) {
    if (component > 63)
      throw new InvalidDataException("Escape 122 VGA palette component exceeds six bits.");
    return (byte)((component << 2) | (component >> 4));
  }

  private static int _ReadSkip(ref Escape130BitReader bits) {
    if (bits.ReadBit() == 0)
      return 0;
    var value = 1 + bits.ReadBits(3);
    if (value != 8)
      return value;
    value += bits.ReadBits(7);
    return value == 135 ? value + bits.ReadBits(12) : value;
  }

  private static uint _ReadMacroblock(ref Escape130BitReader bits) {
    var mask = bits.ReadBits(4);
    if (mask is 0 or 15) {
      var color = (uint)((bits.ReadBits(7) << 1) | (mask & 1));
      return color * 0x01010101u;
    }

    var a = (uint)bits.ReadBits(8);
    var b = (uint)bits.ReadBits(8);
    uint pixels = 0;
    for (var i = 0; i < 4; ++i)
      pixels |= ((mask & (1 << i)) == 0 ? a : b) << (8 * i);
    return pixels;
  }

  private void _Paint(Span<byte> pixels, int origin, int index, uint block) {
    var at = origin + (index / 4) * 2 * this._width + (index % 4) * 2;
    pixels[at] = (byte)block;
    pixels[at + 1] = (byte)(block >> 8);
    pixels[at + this._width] = (byte)(block >> 16);
    pixels[at + this._width + 1] = (byte)(block >> 24);
  }
}
