using System;
using System.Buffers.Binary;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>Decodes Interplay C93's alternating 320x192 indexed pictures and RGB palettes.</summary>
public sealed class C93VideoDecoder : IVideoCodecDecoder<C93VideoDecoder> {
  internal const int Width = 320;
  internal const int Height = 192;
  internal static readonly CodecTag Tag = CodecTag.FromCharacters("C93 ");
  private byte[] _previous = new byte[Width * Height];
  private byte[] _older = new byte[Width * Height];
  private byte[] _palette = new byte[768];
  private bool _hasFrame;

  public static string CodecName => "Interplay C93 (Cyberia)";

  public static bool Accepts(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    return stream.Kind == MediaStreamKind.Video &&
      (stream.Codec.EqualsIgnoringCase(Tag) || stream.Codec.EqualsIgnoringCase(CodecTag.FromCharacters("C93\0"))
       || string.Equals(stream.CodecId, "c93", StringComparison.OrdinalIgnoreCase));
  }

  internal static void Validate(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    if (stream.Kind != MediaStreamKind.Video || stream.Width != Width || stream.Height != Height ||
        stream.BitsPerPixel is not (0 or 8))
      throw new NotSupportedException("C93 requires 320x192 PAL8 video.");
  }

  public static C93VideoDecoder Create(MediaStreamInfo stream) {
    Validate(stream);
    return new();
  }

  public bool TryDecode(CodedPacket packet, out RawImage frame) {
    var data = packet.Data.Span;
    if (data.IsEmpty) {
      if (!this._hasFrame)
        throw new InvalidDataException("C93 repeat packet has no previous picture.");
      frame = this._Picture();
      return true;
    }

    var flags = data[0];
    if ((flags & ~3) != 0)
      throw new InvalidDataException("Unknown C93 packet flags.");
    data = data[1..];
    var palette = this._palette;
    if ((flags & 1) != 0) {
      if (data.Length < 768)
        throw new InvalidDataException("Truncated C93 palette.");
      palette = data[^768..].ToArray();
      data = data[..^768];
    }
    var reset = (flags & 2) != 0;
    var hasReference = this._hasFrame && !reset;
    var current = reset ? new byte[Width * Height] : (byte[])this._older.Clone();
    var reader = new BlockReader(data);
    var control = 0;
    for (var block = 0; block < 960; ++block) {
      if ((block & 1) == 0)
        control = reader.Byte();
      var opcode = control & 15;
      control >>= 4;
      var x = (block % 40) * 8;
      var y = (block / 40) * 8;
      switch (opcode) {
        case 2:
          _Copy(current, hasReference ? this._previous : null, x, y, 8, reader.Word(), false);
          break;
        case 6:
        case 7:
          for (var q = 0; q < 4; ++q)
            _Copy(current, opcode == 7 ? current : hasReference ? this._previous : null,
              x + (q & 1) * 4, y + (q >> 1) * 4, 4, reader.Word(), opcode == 7);
          break;
        case 8:
          _Pattern(current, x, y, 8, reader.Take(2), reader.Mask(8), 1, false);
          break;
        case 10:
        case 11:
        case 13:
          for (var q = 0; q < 4; ++q) {
            var colors = reader.Take(opcode == 10 ? 2 : 4);
            var bits = opcode == 13 ? 2 : 1;
            _Pattern(current, x + (q & 1) * 4, y + (q >> 1) * 4, 4, colors,
              reader.Mask(bits * 2), bits, opcode == 11);
          }
          break;
        case 14:
          break;
        case 15:
          for (var row = 0; row < 8; ++row)
            reader.Take(8).CopyTo(current.AsSpan((y + row) * Width + x, 8));
          break;
        default:
          throw new InvalidDataException($"Undefined C93 block opcode {opcode:X} at {x},{y}.");
      }
    }
    this._older = reset ? new byte[Width * Height] : this._previous;
    this._previous = current;
    this._palette = palette;
    this._hasFrame = true;
    frame = this._Picture();
    return true;
  }

  private RawImage _Picture() => new() {
    Width = Width, Height = Height, Format = PixelFormat.Indexed8,
    PixelData = (byte[])this._previous.Clone(), Palette = (byte[])this._palette.Clone(), PaletteCount = 256,
  };

  private static void _Copy(byte[] target, byte[]? source, int x, int y, int size, int offset, bool same) {
    if (source == null)
      return;
    var sx = offset % Width;
    var sy = offset / Width;
    if (sy + size > Height)
      throw new InvalidDataException("C93 copy offset exceeds the picture.");
    if (same && sy == y && (Math.Abs(sx - x) < size || Math.Abs(sx - x) > Width - size))
      throw new InvalidDataException("Overlapping same-row C93 current-picture copy.");
    // The reference decoder copies the wrapped portion of every row before the main portion.
    // The order matters for current-picture copies that overlap vertically.
    var main = Math.Min(size, Width - sx);
    var wrap = size - main;
    if (wrap > 0)
      for (var j = 0; j < size; ++j)
        source.AsSpan((sy + j) * Width, wrap).CopyTo(target.AsSpan((y + j) * Width + x + main, wrap));

    for (var j = 0; j < size; ++j)
      source.AsSpan((sy + j) * Width + sx, main).CopyTo(target.AsSpan((y + j) * Width + x, main));
  }

  private static void _Pattern(byte[] target, int x, int y, int size, ReadOnlySpan<byte> colors,
    ulong mask, int bits, bool grouped) {
    for (var j = 0; j < size; ++j)
      for (var i = 0; i < size; ++i) {
        var index = (int)(mask & (uint)((1 << bits) - 1));
        mask >>= bits;
        if (grouped)
          index = index == 0 ? 3 * (j >> 1) : 1 + (i >> 1);
        target[(y + j) * Width + x + i] = colors[index];
      }
  }

  private ref struct BlockReader(ReadOnlySpan<byte> data) {
    private ReadOnlySpan<byte> _remaining = data;

    public ReadOnlySpan<byte> Take(int length) {
      if (this._remaining.Length < length)
        throw new InvalidDataException("Truncated C93 block payload.");
      var result = this._remaining[..length];
      this._remaining = this._remaining[length..];
      return result;
    }

    public byte Byte() => this.Take(1)[0];
    public ushort Word() => BinaryPrimitives.ReadUInt16LittleEndian(this.Take(2));
    public ulong Mask(int count) {
      ulong value = 0;
      var bytes = this.Take(count);
      for (var i = 0; i < count; ++i)
        value |= (ulong)bytes[i] << (8 * i);
      return value;
    }
  }
}
