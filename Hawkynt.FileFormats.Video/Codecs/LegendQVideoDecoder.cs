using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;
using FileFormat.LegendQ;

namespace FileFormat.Codecs;

/// <summary>Decodes full-frame Legend Q paletted four-by-four block pictures.</summary>
/// <remarks>Partial-picture and interlaced geometry are not independently verified and are refused.
/// The packet and picture contracts are documented in Formats/LegendQ/SPEC.md.</remarks>
public sealed class LegendQVideoDecoder : IVideoCodecDecoder<LegendQVideoDecoder> {

  private readonly int _width;
  private readonly int _height;
  private readonly int _version;
  private byte[] _pixels;
  private byte[] _palette = new byte[768];
  private ushort[] _patterns = new ushort[128];
  private int _mode;

  public static string CodecName => "Legend Entertainment Q Video";

  public static bool Accepts(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    return stream.Kind == MediaStreamKind.Video && stream.Codec.EqualsIgnoringCase(LegendQContainer.VideoCodec);
  }

  public static LegendQVideoDecoder Create(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    var header = stream.CodecPrivateData.Span;
    if (header.Length < 22 || LegendQContainer.MatchesSignature(header) != true)
      throw new InvalidDataException("Legend Q decoder needs the original picture header.");
    if (header[8] != 4 || header[9] != 4)
      throw new NotSupportedException("Legend Q decoding supports only 4x4 blocks.");

    var scale = header[2] == 3 ? 1 : 4;
    var width = BinaryPrimitives.ReadUInt16LittleEndian(header[4..]) * scale;
    var height = BinaryPrimitives.ReadUInt16LittleEndian(header[6..]) * scale;
    if (width is <= 0 or > 800 || height is <= 0 or > 600 || width % 4 != 0 || height % 4 != 0
        || width != stream.Width || height != stream.Height)
      throw new InvalidDataException("Legend Q picture geometry is inconsistent.");

    return new(width, height, header[2]);
  }

  private LegendQVideoDecoder(int width, int height, int version) {
    this._width = width;
    this._height = height;
    this._version = version;
    this._pixels = new byte[width * height];
    this._mode = version == 4 ? 6 : 7;
  }

  public bool TryDecode(CodedPacket packet, out RawImage frame) {
    // Work on a private candidate, so a failed packet cannot poison the prediction state.
    var pixels = (byte[])this._pixels.Clone();
    var palette = (byte[])this._palette.Clone();
    var patterns = (ushort[])this._patterns.Clone();
    var mode = this._mode;
    var hasPicture = false;
    var data = packet.Data.Span;
    for (var offset = 0; offset < data.Length;) {
      if (!LegendQContainer.TryChunk(data, offset, out var chunk))
        throw new InvalidDataException("Truncated Legend Q video chunk.");

      var payload = data.Slice(offset + LegendQContainer.ChunkHeaderSize, chunk.Length - LegendQContainer.ChunkHeaderSize);
      offset += chunk.Length;
      switch (chunk.Kind) {
        case 1:
          if (payload.Length > palette.Length || payload.Length % 3 != 0)
            throw new InvalidDataException("Invalid Legend Q palette length.");
          for (var i = 0; i < payload.Length; ++i) {
            if (payload[i] > 63)
              throw new InvalidDataException("Legend Q palette entry exceeds VGA precision.");
            palette[i] = ChannelScaling.Expand6(payload[i]);
          }
          break;
        case 5:
          if (payload.Length > 256 || payload.Length % 2 != 0)
            throw new InvalidDataException("Invalid Legend Q pattern table length.");
          for (var i = 0; i < payload.Length / 2; ++i)
            patterns[i] = BinaryPrimitives.ReadUInt16LittleEndian(payload[(i * 2)..]);
          break;
        case 6:
        case 7:
          mode = chunk.Kind;
          break;
        case 2:
          if (hasPicture)
            throw new InvalidDataException("Legend Q packet contains more than one picture.");
          this._DecodePicture(payload, pixels, patterns, this._version is 5 or 7 ? 6 : mode);
          hasPicture = true;
          break;
        case 3:
        case 4:
          throw new NotSupportedException($"Legend Q partial-picture chunk {chunk.Kind} has unverified coordinate semantics.");
        case 9:
        case 11:
          throw new NotSupportedException($"Legend Q interlaced chunk {chunk.Kind} has unverified field geometry.");
        case 0:
        case 0xffff:
          throw new InvalidDataException("Audio or end marker in Legend Q video packet.");
        default:
          // Container-only metadata does not change the picture.
          break;
      }
    }

    this._pixels = pixels;
    this._palette = palette;
    this._patterns = patterns;
    this._mode = mode;
    frame = hasPicture ? new() {
      Width = this._width, Height = this._height, Format = PixelFormat.Indexed8,
      PixelData = (byte[])pixels.Clone(), Palette = (byte[])palette.Clone(), PaletteCount = 256,
    } : null!;
    return hasPicture;
  }

  private enum Operation { None, Fill, IndexedMask, LiteralMask, Absolute, Vector, Relative, Skip, Run }
  private readonly record struct Command(Operation Kind, byte First = 0, byte Second = 0, int Delta = 0);

  private ref struct Input {
    private readonly ReadOnlySpan<byte> _data;
    private int _position;

    internal Input(ReadOnlySpan<byte> data) => this._data = data;

    internal bool Empty => this._position == this._data.Length;
    internal byte Peek() => this.Empty ? throw new InvalidDataException("Truncated Legend Q opcode.") : this._data[this._position];
    internal byte Byte() {
      var value = this.Peek();
      ++this._position;
      return value;
    }
    internal int LittleEndian(int count) {
      var value = 0;
      for (var i = 0; i < count; ++i)
        value |= this.Byte() << (8 * i);
      return value;
    }
  }

  private void _DecodePicture(ReadOnlySpan<byte> data, byte[] pixels, ushort[] patterns, int mode) {
    var source = new Input(data);
    var columns = this._width / 4;
    var count = columns * (this._height / 4);
    var prior = new Command(Operation.None);
    var colourTables = new List<byte[]>();
    byte[]? compact = null;
    var tile = 0;
    while (tile < count) {
      if (tile % columns == 0)
        compact = null;
      if (this._version == 7) {
        while (!source.Empty && source.Peek() == 0xf8) {
          source.Byte();
          if (compact != null) {
            compact = null;
            continue;
          }

          var index = source.Byte();
          if (index < 16) {
            compact = new byte[index];
            for (var i = 0; i < index; ++i)
              compact[i] = source.Byte();
          } else {
            var reference = index - 16;
            if (reference >= colourTables.Count)
              throw new InvalidDataException("Undefined Legend Q compact colour table.");
            compact = colourTables[reference];
          }

          if (colourTables.Count >= 256)
            throw new InvalidDataException("Too many Legend Q compact colour tables.");
          colourTables.Add(compact);
        }
      }

      var opcode = source.Byte();
      if (opcode < 0xf8) {
        byte first;
        byte second;
        bool solid;
        if (compact != null) {
          var low = opcode & 15;
          var high = opcode >> 4;
          if (low >= compact.Length || high >= compact.Length)
            throw new InvalidDataException("Undefined Legend Q compact colour index.");
          first = compact[low];
          second = compact[high];
          solid = low == high;
        } else {
          first = opcode;
          second = this._version == 7 && (source.Empty || source.Peek() >= 0xf8) ? first : source.Byte();
          solid = first == second;
        }

        if (solid) {
          this._Paint(pixels, tile, first, first, 0);
          prior = new(Operation.Fill);
        } else {
          var mask = _Mask(ref source, patterns, this._version == 3, out var literal);
          this._Paint(pixels, tile, first, second, mask);
          prior = new(literal ? Operation.LiteralMask : Operation.IndexedMask, first, second);
        }
        ++tile;
        continue;
      }

      switch (opcode) {
        case 0xf8:
          throw new NotSupportedException($"Legend Q opcode F8 is not documented for version {this._version}.");
        case 0xf9: {
          var run = source.Byte();
          _ValidateRun(tile, count, run);
          if (tile == 0 || prior.Kind == Operation.None)
            throw new InvalidDataException("Legend Q repeat has no preceding block.");
          for (var end = tile + run; tile < end; ++tile) {
            if (prior.Kind == Operation.Skip)
              continue;
            var reference = this._version != 3 && prior.Kind == Operation.Relative ? tile + prior.Delta : tile - 1;
            this._Copy(pixels, tile, reference, count);
          }
          prior = new(Operation.Run);
          break;
        }
        case 0xfa:
          this._Copy(pixels, tile, source.LittleEndian(2) + (this._version == 3 ? tile : 0), count);
          prior = new(Operation.Absolute);
          ++tile;
          break;
        case 0xfb:
          if (this._version == 3) {
            this._Copy(pixels, tile, tile - source.LittleEndian(2), count);
            prior = new(Operation.Absolute);
            ++tile;
            break;
          }

          var repeat = source.Byte();
          _ValidateRun(tile, count, repeat);
          if (mode == 6 && repeat < 2)
            throw new InvalidDataException("Legend Q mode 6 requires at least two blocks.");
          for (var end = tile + repeat; tile < end; ++tile) {
            if (mode == 7)
              this._RawTile(ref source, pixels, tile);
            else
              this._RepeatType(ref source, pixels, patterns, tile, count, prior);
          }
          prior = new(Operation.Run);
          break;
        case 0xfc:
          this._Motion(pixels, tile, source.Byte(), count);
          prior = new(Operation.Vector);
          ++tile;
          break;
        case 0xfd:
        case 0xfe:
          var delta = (source.Byte() + 1) * (opcode == 0xfd ? 1 : -1);
          this._Copy(pixels, tile, tile + delta, count);
          prior = new(Operation.Relative, Delta: delta);
          ++tile;
          break;
        case 0xff:
          prior = new(Operation.Skip);
          ++tile;
          break;
      }
    }
  }

  private static void _ValidateRun(int tile, int count, int run) {
    if (run <= 0 || run > count - tile)
      throw new InvalidDataException("Legend Q block run exceeds its picture.");
  }

  private static ushort _Mask(ref Input source, ushort[] patterns, bool forceLiteral, out bool literal) {
    if (forceLiteral) {
      literal = true;
      return (ushort)source.LittleEndian(2);
    }
    var low = source.Byte();
    literal = low >= 128;
    return literal ? (ushort)(low | source.Byte() << 8) : patterns[low];
  }

  private void _RepeatType(ref Input source, byte[] pixels, ushort[] patterns, int tile, int count, Command prior) {
    switch (prior.Kind) {
      case Operation.Fill:
        var value = source.Byte();
        this._Paint(pixels, tile, value, value, 0);
        break;
      case Operation.IndexedMask:
      case Operation.LiteralMask:
        this._Paint(pixels, tile, prior.First, prior.Second,
          _Mask(ref source, patterns, prior.Kind == Operation.LiteralMask, out _));
        break;
      case Operation.Absolute:
        this._Copy(pixels, tile, source.LittleEndian(2), count);
        break;
      case Operation.Vector:
        this._Motion(pixels, tile, source.Byte(), count);
        break;
      case Operation.Relative:
        var offset = (source.Byte() + 1) * Math.Sign(prior.Delta);
        this._Copy(pixels, tile, tile + offset, count);
        break;
      default:
        throw new NotSupportedException($"Legend Q mode 6 cannot repeat operation {prior.Kind}.");
    }
  }

  private int _Offset(int tile) => tile / (this._width / 4) * this._width * 4 + tile % (this._width / 4) * 4;

  private void _Paint(byte[] pixels, int tile, byte first, byte second, ushort mask) {
    var offset = this._Offset(tile);
    for (var i = 0; i < 16; ++i)
      pixels[offset + i / 4 * this._width + i % 4] = (mask & (0x8000 >> i)) == 0 ? first : second;
  }

  private void _Copy(byte[] pixels, int destination, int reference, int count) {
    if ((uint)reference >= (uint)count)
      throw new InvalidDataException("Legend Q block reference lies outside its picture.");
    var to = this._Offset(destination);
    var from = this._Offset(reference);
    for (var y = 0; y < 4; ++y)
      pixels.AsSpan(from + y * this._width, 4).CopyTo(pixels.AsSpan(to + y * this._width, 4));
  }

  private static int _SignedNibble(int value) => value < 8 ? value : value == 8 ? -8 : 8 - value;

  private void _Motion(byte[] pixels, int tile, byte vector, int count) {
    var columns = this._width / 4;
    var x = _SignedNibble(vector & 15);
    var yCode = vector >> 4;
    var y = this._version == 3 ? _SignedNibble(yCode)
      : yCode switch { 0 => 8, 1 => 9, 8 => -8, 9 => -9, _ => _SignedNibble(yCode) };
    var targetX = tile % columns + x;
    var targetY = tile / columns + y;
    if ((uint)targetX >= (uint)columns || (uint)targetY >= (uint)(this._height / 4))
      throw new InvalidDataException("Legend Q motion vector lies outside its picture.");
    this._Copy(pixels, tile, targetY * columns + targetX, count);
  }

  private void _RawTile(ref Input source, byte[] pixels, int tile) {
    var marker = source.Peek();
    var offset = this._Offset(tile);
    if (marker < 0xf8) {
      for (var i = 0; i < 16; ++i)
        pixels[offset + i / 4 * this._width + i % 4] = source.Byte();
      return;
    }
    source.Byte();
    if (marker is 0xf8 or 0xff)
      return;

    var colours = marker - 0xf6;
    var bits = colours <= 4 ? 2 : 3;
    ulong packed = bits == 2 ? (uint)source.LittleEndian(4)
      : (uint)source.LittleEndian(3) | ((ulong)(uint)source.LittleEndian(3) << 24);
    Span<byte> values = stackalloc byte[8];
    for (var i = 0; i < colours; ++i)
      values[i] = source.Byte();
    for (var i = 0; i < 16; ++i) {
      var index = (int)(packed & ((1u << bits) - 1));
      if (index >= colours)
        throw new InvalidDataException("Legend Q packed colour index exceeds its table.");
      pixels[offset + i / 4 * this._width + i % 4] = values[index];
      packed >>= bits;
    }
  }
}
