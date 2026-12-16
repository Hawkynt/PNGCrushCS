using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>Decodes the documented paletted DPEG intra and motion-compensated tile modes.</summary>
public sealed class DpegVideoDecoder : IVideoCodecDecoder<DpegVideoDecoder> {

  private static readonly CodecTag _Tag = CodecTag.FromCharacters("dpeg");
  private const int _PALETTE_SIZE = 768;
  private readonly int _width;
  private readonly int _height;
  private readonly int _pixelCount;
  private byte[]? _previous;
  private byte[]? _palette;

  private DpegVideoDecoder(int width, int height) {
    this._width = width;
    this._height = height;
    this._pixelCount = width * height;
  }

  public static string CodecName => "DPEG";

  public static bool Accepts(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    return stream.Kind == MediaStreamKind.Video && stream.Codec == _Tag;
  }

  public static DpegVideoDecoder Create(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    if (!Accepts(stream))
      throw new NotSupportedException($"Stream {stream.Index} is not a DPEG picture stream.");
    if (stream.Width <= 0 || stream.Height <= 0 || (long)stream.Width * stream.Height > int.MaxValue / 3
        || stream.BitsPerPixel is not (0 or 8))
      throw new NotSupportedException("DPEG requires representable eight-bit paletted picture dimensions.");
    return new(stream.Width, stream.Height);
  }

  public bool TryDecode(CodedPacket packet, out RawImage frame) {
    byte[] indices, palette;
    if (packet.IsKeyFrame) {
      var data = packet.Data.Span;
      if (data.Length < _PALETTE_SIZE)
        throw new InvalidDataException("DPEG intra palette is truncated.");
      var coded = data[_PALETTE_SIZE..];
      if (coded.Length != this._pixelCount && ((this._width & 1) != 0 || coded.Length != this._pixelCount / 2))
        throw new InvalidDataException("DPEG intra indices do not match the picture geometry.");
      palette = new byte[_PALETTE_SIZE];
      for (var i = 0; i < palette.Length; ++i) {
        var component = data[i];
        if (component > 63)
          throw new InvalidDataException("DPEG VGA palette component exceeds six bits.");
        palette[i] = (byte)((component << 2) | (component >> 4));
      }

      indices = new byte[this._pixelCount];
      if (coded.Length == indices.Length)
        coded.CopyTo(indices);
      else
        for (var i = 0; i < coded.Length; ++i)
          indices[2 * i] = indices[2 * i + 1] = coded[i];
    } else {
      var previous = this._previous ?? throw new InvalidDataException("DPEG inter picture precedes its reference intra picture.");
      palette = this._palette!;
      indices = this._Inter(packet.Data.Span, previous);
    }

    var rgb = new byte[this._pixelCount * 3];
    for (var i = 0; i < indices.Length; ++i)
      palette.AsSpan(3 * indices[i], 3).CopyTo(rgb.AsSpan(3 * i, 3));
    frame = new() { Width = this._width, Height = this._height, Format = PixelFormat.Rgb24, PixelData = rgb };
    this._palette = palette;
    this._previous = indices;
    return true;
  }

  public IEnumerable<RawImage> Flush() => [];

  private byte[] _Inter(ReadOnlySpan<byte> coded, byte[] previous) {
    if ((this._width & 7) != 0 || (this._height & 7) != 0)
      throw new NotSupportedException("DPEG inter pictures with partial 8x8 tiles are undocumented.");
    var input = new _TileInput(coded);
    var result = new byte[this._pixelCount];
    for (var y = 0; y < this._height; y += 8)
      for (var x = 0; x < this._width; x += 8) {
        var origin = y * this._width + x;
        var opcode = input.Next();
        if (opcode >= 0xC0) {
          this._SpecialTile(opcode, origin, ref input, previous, result);
          continue;
        }

        var displacement = _Displacement((opcode << 8) | input.Next());
        var mode = opcode >> 6;
        var remaining = mode == 0 ? 64 : input.Next();
        var literalRun = false;
        for (var i = 0; i < 64; ++i) {
          var destination = this._Position(origin, i);
          if (remaining > 0) {
            result[destination] = literalRun ? input.Next() : _Predicted(previous, destination, displacement);
            --remaining;
            continue;
          }

          if (mode == 1) {
            result[destination] = input.Next();
            remaining = input.Next();
          } else {
            // The pixel at a run transition is additional to the count stored for the new run.
            literalRun = !literalRun;
            remaining = input.Next();
            result[destination] = literalRun ? input.Next() : _Predicted(previous, destination, displacement);
          }
        }
      }

    if (!input.AtEnd)
      throw new InvalidDataException("DPEG inter picture contains bytes after its last tile.");
    return result;
  }

  private void _SpecialTile(byte opcode, int origin, ref _TileInput input, byte[] previous, byte[] result) {
    switch (opcode) {
      case 0xFF: {
        for (var i = 0; i < 64; ++i)
          result[this._Position(origin, i)] = input.Next();
        break;
      }
      case 0xCF: {
        for (var i = 0; i < 16; ++i) {
          var value = input.Next();
          var destination = origin + (i / 4) * 2 * this._width + (i % 4) * 2;
          result[destination] = result[destination + 1] =
            result[destination + this._width] = result[destination + this._width + 1] = value;
        }
        break;
      }
      case 0xC1: {
        var displacement = _Displacement(input.NextWord());
        var delta = unchecked((short)input.NextWord());
        for (var i = 0; i < 64; ++i) {
          var destination = this._Position(origin, i);
          result[destination] = (byte)Math.Clamp(_Predicted(previous, destination, displacement) + delta, 0, 255);
        }
        break;
      }
      case 0xC0: {
        var value = input.Next();
        for (var row = 0; row < 8; ++row)
          result.AsSpan(origin + row * this._width, 8).Fill(value);
        break;
      }
      default:
        throw new NotSupportedException($"DPEG tile opcode 0x{opcode:X2} is not sufficiently documented.");
    }
  }

  private int _Position(int origin, int tileIndex) => origin + (tileIndex >> 3) * this._width + (tileIndex & 7);

  private static int _Displacement(int word) {
    var value = word & 0x3FFF;
    return value < 0x2000 ? value : value - 0x4000;
  }

  private static byte _Predicted(byte[] previous, int destination, int displacement) {
    var source = destination + displacement;
    if ((uint)source >= (uint)previous.Length)
      throw new InvalidDataException("DPEG motion compensation points outside the reference picture.");
    return previous[source];
  }

  private ref struct _TileInput(ReadOnlySpan<byte> data) {
    private readonly ReadOnlySpan<byte> _data = data;
    private int _offset;
    public bool AtEnd => this._offset == this._data.Length;

    public byte Next() {
      if (this._offset >= this._data.Length)
        throw new InvalidDataException("DPEG tile data is truncated.");
      return this._data[this._offset++];
    }

    public ushort NextWord() {
      if (this._data.Length - this._offset < 2)
        throw new InvalidDataException("DPEG tile operand is truncated.");
      var value = BinaryPrimitives.ReadUInt16BigEndian(this._data[this._offset..]);
      this._offset += 2;
      return value;
    }
  }
}
