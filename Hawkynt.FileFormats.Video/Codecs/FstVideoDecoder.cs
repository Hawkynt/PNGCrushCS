using System;
using System.Buffers.Binary;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>Decodes Harvester's palette updates, unchanged blocks, literal blocks and two-color BTC blocks.</summary>
public sealed class FstVideoDecoder : IVideoCodecDecoder<FstVideoDecoder> {

  private static readonly CodecTag _Tag = CodecTag.FromCharacters("FSTV");
  private readonly int _width;
  private readonly int _height;
  private byte[] _pixels;
  private byte[] _palette = new byte[768];

  public static string CodecName => "FutureVision FST Video";

  public static bool Accepts(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    return stream.Kind == MediaStreamKind.Video && stream.Codec.EqualsIgnoringCase(_Tag);
  }

  public static FstVideoDecoder Create(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    if (!Accepts(stream))
      throw new NotSupportedException($"FST decoder does not accept '{stream.Codec}'.");
    if (stream.Width is < 4 or > 4096 || stream.Height is < 8 or > 4096
        || (stream.Width & 3) != 0 || (stream.Height & 3) != 0)
      throw new NotSupportedException("FST decoding requires 4x4 block-aligned dimensions within the managed decoder limit.");
    return new(stream.Width, stream.Height);
  }

  private FstVideoDecoder(int width, int height) {
    this._width = width;
    this._height = height;
    this._pixels = new byte[width * height];
  }

  public bool TryDecode(CodedPacket packet, out RawImage frame) {
    var data = packet.Data.Span;
    if (data.Length < 3)
      throw new InvalidDataException("FST video control header is truncated.");
    var bitCount = BinaryPrimitives.ReadUInt16LittleEndian(data);
    var controlLength = bitCount / 8 + 1;
    if (controlLength > data.Length - 2)
      throw new InvalidDataException("FST video control bitmap is truncated.");
    var control = data.Slice(2, controlLength);
    var payload = data[(2 + controlLength)..];
    var bit = 0;
    var pixels = (byte[])this._pixels.Clone();
    var palette = this._palette;
    if (_ReadBit(control, bitCount, ref bit)) {
      if (payload.Length < 768)
        throw new InvalidDataException("FST palette is truncated.");
      palette = new byte[768];
      for (var i = 0; i < palette.Length; ++i) {
        if (payload[i] > 63)
          throw new InvalidDataException("FST palette component exceeds six bits.");
        palette[i] = ChannelScaling.Expand6(payload[i]);
      }
      payload = payload[768..];
    }

    // The native-player behavior documented by the NihAV author leaves the bottom block row untouched.
    for (var y = 0; y < this._height - 4; y += 4)
      for (var x = 0; x < this._width; x += 4) {
        if (!_ReadBit(control, bitCount, ref bit))
          continue;
        var btc = _ReadBit(control, bitCount, ref bit);
        var needed = btc ? 4 : 16;
        if (payload.Length < needed)
          throw new InvalidDataException("FST block payload is truncated.");
        if (btc) {
          var mask = BinaryPrimitives.ReadUInt16LittleEndian(payload[2..]);
          for (var i = 0; i < 16; ++i)
            pixels[(y + i / 4) * this._width + x + i % 4] = payload[(mask >> (15 - i)) & 1];
        } else {
          for (var row = 0; row < 4; ++row)
            payload.Slice(row * 4, 4).CopyTo(pixels.AsSpan((y + row) * this._width + x, 4));
        }
        payload = payload[needed..];
      }

    this._pixels = pixels;
    this._palette = palette;
    frame = new() {
      Width = this._width, Height = this._height, Format = PixelFormat.Indexed8,
      PixelData = (byte[])pixels.Clone(), Palette = (byte[])palette.Clone(), PaletteCount = 256,
    };
    return true;
  }

  private static bool _ReadBit(ReadOnlySpan<byte> control, int bitCount, ref int bit) {
    if (bit >= bitCount)
      throw new InvalidDataException("FST video control bits are exhausted.");
    var value = (control[bit / 8] & (0x80 >> (bit & 7))) != 0;
    ++bit;
    return value;
  }
}
