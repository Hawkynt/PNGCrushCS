using System;
using System.Buffers.Binary;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>Decodes the documented Kalisto CRH RGB555 component-plane and tile modes.</summary>
/// <remarks>Dark Earth uses 16-bit references; Nightmare Creatures uses 17-bit references.
/// Tile mode three is undocumented and refused. Real-file oracle comparison is pending.</remarks>
public sealed class CrhVideoDecoder : IVideoCodecDecoder<CrhVideoDecoder> {

  private const int _WIDTH = 320;
  private readonly int _height;
  private readonly int _offsetBits;
  private byte[][]? _previous;

  private CrhVideoDecoder(int height) {
    this._height = height;
    this._offsetBits = height == 200 ? 16 : 17;
  }

  public static string CodecName => "Kalisto CRH Video";

  public static bool Accepts(MediaStreamInfo stream)
    => stream.Kind == MediaStreamKind.Video && stream.CodecId is "crh-de" or "crh-nc";

  public static CrhVideoDecoder Create(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    if (!Accepts(stream) || stream.Width != _WIDTH || stream.Height != (stream.CodecId == "crh-de" ? 200 : 240))
      throw new NotSupportedException("CRH requires the game-specific 320x200 or 320x240 geometry.");

    return new(stream.Height);
  }

  public bool TryDecode(CodedPacket packet, out RawImage frame) {
    var data = packet.Data.Span;
    var extent = FileFormat.Crh.CrhContainer.ValidateFrame(data);
    if (extent.Size != data.Length || extent.Height != 0 && extent.Height != this._height)
      throw new InvalidDataException("CRH video packet extent or geometry is inconsistent.");

    var planes = new byte[3][];
    var position = 16;
    for (var c = 0; c < planes.Length; ++c) {
      var length = (int)BinaryPrimitives.ReadUInt32LittleEndian(data[(4 + 4 * c)..]);
      planes[c] = this._DecodePlane(data.Slice(position, length), this._previous?[c]);
      position += length;
    }

    var rgb = this._Reconstruct(planes, data[(position + 4)..]);
    this._previous = planes;
    frame = new() { Width = _WIDTH, Height = this._height, Format = PixelFormat.Rgb24, PixelData = rgb };
    return true;
  }

  private byte[] _DecodePlane(ReadOnlySpan<byte> payload, byte[]? previous) {
    var bits = new _Bits(payload);
    var plane = new byte[_WIDTH * this._height];
    var at = 0;
    while (at < plane.Length) {
      var (copy, fromPrevious, value, count) = _ReadCommand(ref bits, this._offsetBits, at, plane.Length);

      if (!copy)
        plane.AsSpan(at, count).Fill((byte)value);
      else if (fromPrevious) {
        if (previous == null || value > previous.Length - count)
          throw new InvalidDataException("CRH previous-plane reference is unavailable or out of bounds.");

        previous.AsSpan(value, count).CopyTo(plane.AsSpan(at));
      } else {
        if (value >= at)
          throw new InvalidDataException("CRH current-plane reference points to unwritten pixels.");

        // Forward copying allows an overlapping LZ reference.
        for (var i = 0; i < count; ++i)
          plane[at + i] = plane[value + i];
      }

      at += count;
    }

    return plane;
  }

  private static (bool Copy, bool Previous, int Value, int Count) _ReadCommand(ref _Bits bits, int offsetBits, int at, int length) {
    var copy = bits.Read(1) != 0;
    var previous = copy && bits.Read(1) != 0;
    var value = bits.Read(copy ? offsetBits : 5);
    var count = bits.Read(8);
    if (count == 0 || count > length - at)
      throw new InvalidDataException("CRH plane command has an invalid run length.");
    if (copy && (previous ? value > length - count : value >= at))
      throw new InvalidDataException("CRH plane reference is out of bounds.");
    return (copy, previous, value, count);
  }

  // Inspect commands without allocating or reconstructing pictures. A malformed or
  // predicted plane is never advertised as a safe restart point.
  internal static bool IsIntra(ReadOnlySpan<byte> data, int height) {
    var position = 16;
    var length = _WIDTH * height;
    try {
      for (var c = 0; c < 3; ++c) {
        var size = (int)BinaryPrimitives.ReadUInt32LittleEndian(data[(4 + 4 * c)..]);
        var bits = new _Bits(data.Slice(position, size));
        position += size;
        for (var at = 0; at < length;) {
          var command = _ReadCommand(ref bits, height == 200 ? 16 : 17, at, length);
          if (command.Previous)
            return false;
          at += command.Count;
        }
      }
      return true;
    } catch (InvalidDataException) {
      return false;
    }
  }

  private byte[] _Reconstruct(byte[][] planes, ReadOnlySpan<byte> payload) {
    var bits = new _Bits(payload);
    if (bits.Read(8, true) != 20 || bits.Read(8, true) != 20)
      throw new NotSupportedException("CRH tile geometry other than 20x20 is not documented.");

    var rgb = new byte[_WIDTH * this._height * 3];
    for (var ty = 0; ty < this._height; ty += 20)
      for (var tx = 0; tx < _WIDTH; tx += 20) {
        var mode = bits.Read(2, true);
        if (mode == 3)
          throw new NotSupportedException("CRH tile mode 3 is undocumented.");

        var step1 = bits.Read(4, true) * 4;
        var step2 = bits.Read(4, true) * 4;
        var offset1 = bits.Read(4, true) * 2 - 16;
        var offset2 = bits.Read(4, true) * 2 - 16;
        for (var y = ty; y < ty + 20; ++y)
          for (var x = tx; x < tx + 20; ++x) {
            var source = (y / 2) * (_WIDTH * 2) + x * 2 + (y & 1);
            var c2 = planes[2][source];
            var a = _Expand(planes[0][source] + c2 * step2 / 32 + offset2);
            var b = _Expand(planes[1][source] + c2 * step1 / 32 + offset1);
            var c = _Expand(c2);
            var destination = (y * _WIDTH + x) * 3;
            (rgb[destination], rgb[destination + 1], rgb[destination + 2]) = mode switch {
              0 => (a, b, c),
              1 => (b, c, a),
              _ => (c, a, b),
            };
          }
      }

    return rgb;
  }

  private static byte _Expand(int value) {
    value = Math.Clamp(value, 0, 31);
    return (byte)((value << 3) | (value >> 2));
  }

  private ref struct _Bits {
    private readonly ReadOnlySpan<byte> _bytes;
    private int _byte;
    private int _bit;

    internal _Bits(ReadOnlySpan<byte> bytes) => this._bytes = bytes;

    internal int Read(int count, bool msb = false) {
      var result = 0;
      for (var i = 0; i < count; ++i) {
        if (this._byte >= this._bytes.Length)
          throw new InvalidDataException("Truncated CRH bitstream.");

        var bit = this._bytes[this._byte] >> this._bit & 1;
        result |= bit << (msb ? count - 1 - i : i);
        if (++this._bit == 8) {
          this._bit = 0;
          ++this._byte;
        }
      }

      return result;
    }
  }
}
