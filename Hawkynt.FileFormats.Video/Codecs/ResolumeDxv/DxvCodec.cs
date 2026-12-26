using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using FileFormat.Codecs.Lzf;

namespace FileFormat.Codecs.ResolumeDxv;

/// <summary>The texture a DXV frame carries.</summary>
internal enum DxvTexture {
  /// <summary>DXT1/BC1, opaque RGB.</summary>
  Dxt1,
  /// <summary>DXT5/BC3 with premultiplied alpha — what Direct3D calls DXT4.</summary>
  Dxt5,
  /// <summary>High quality without alpha: BC4 luma at full size, BC5 Co/Cg at half size.</summary>
  Ycg6,
  /// <summary>High quality with alpha: BC5 luma and alpha at full size, BC5 Co/Cg at half size.</summary>
  Yg10,
}

/// <summary>
/// A byte cursor with FFmpeg's <c>bytestream2</c> manners: a read past the end yields zero and leaves the
/// cursor at the end, and a seek is clamped into the buffer.
/// </summary>
internal struct DxvBytes(byte[] data) {
  private readonly byte[] _data = data;
  private int _position;

  public readonly byte[] Data => this._data;
  public readonly int Position => this._position;
  public readonly int Left => this._data.Length - this._position;

  public void Seek(long offset) => this._position = (int)Math.Clamp(offset, 0, this._data.Length);
  public void Skip(long count) => this._position = (int)Math.Clamp(this._position + Math.Max(count, 0), 0, this._data.Length);
  public void Back(int count) => this._position = Math.Max(this._position - count, 0);
  public readonly byte Peek() => this.Left > 0 ? this._data[this._position] : (byte)0;

  public byte ReadByte() {
    if (this.Left < 1)
      return 0;
    return this._data[this._position++];
  }

  public ushort ReadUInt16() {
    if (this.Left < 2) {
      this._position = this._data.Length;
      return 0;
    }
    var value = BinaryPrimitives.ReadUInt16LittleEndian(this._data.AsSpan(this._position));
    this._position += 2;
    return value;
  }

  public uint ReadUInt32() {
    if (this.Left < 4) {
      this._position = this._data.Length;
      return 0;
    }
    var value = BinaryPrimitives.ReadUInt32LittleEndian(this._data.AsSpan(this._position));
    this._position += 4;
    return value;
  }

  public int Read(Span<byte> destination) {
    var count = Math.Min(destination.Length, this.Left);
    this._data.AsSpan(this._position, count).CopyTo(destination);
    this._position += count;
    return count;
  }
}

/// <summary>
/// DXT1, DXT4 (DXT5 with premultiplied alpha) and grey RGTC1 block decoding, as FFmpeg's
/// <c>libavcodec/texturedsp.c</c> writes them.
/// </summary>
/// <remarks>
/// Converted from FFmpeg's <c>texturedsp.c</c> (Vittorio Giovara), MIT licence; see
/// <c>THIRD-PARTY-NOTICE.FFmpeg.txt</c>. Its own: endpoint widening by <c>((v*255+16)/32 + ...)/32</c>,
/// interpolation by plain integer division, DXT1's three-colour black left opaque, and the DXT4
/// un-premultiplication <c>min(c*255/a, 255)</c>.
/// </remarks>
internal static class DxvBlocks {

  private static (byte R, byte G, byte B) _Expand(ushort color) {
    var tmp = (color >> 11) * 255 + 16;
    var r = (byte)((tmp / 32 + tmp) / 32);
    tmp = ((color & 0x07E0) >> 5) * 255 + 32;
    var g = (byte)((tmp / 64 + tmp) / 64);
    tmp = (color & 0x001F) * 255 + 16;
    var b = (byte)((tmp / 32 + tmp) / 32);
    return (r, g, b);
  }

  /// <summary>The four colours of a colour block, RGBA, as <c>extract_color</c> builds them.</summary>
  private static void _Colors(ushort color0, ushort color1, bool fourColour, byte alpha, Span<uint> colors) {
    var (r0, g0, b0) = _Expand(color0);
    var (r1, g1, b1) = _Expand(color1);
    colors[0] = _Rgba(r0, g0, b0, alpha);
    colors[1] = _Rgba(r1, g1, b1, alpha);
    if (fourColour || color0 > color1) {
      colors[2] = _Rgba((2 * r0 + r1) / 3, (2 * g0 + g1) / 3, (2 * b0 + b1) / 3, alpha);
      colors[3] = _Rgba((2 * r1 + r0) / 3, (2 * g1 + g0) / 3, (2 * b1 + b0) / 3, alpha);
    } else {
      colors[2] = _Rgba((r0 + r1) / 2, (g0 + g1) / 2, (b0 + b1) / 2, alpha);
      colors[3] = _Rgba(0, 0, 0, alpha);
    }
  }

  private static uint _Rgba(int r, int g, int b, int a) => (uint)(byte)r | ((uint)(byte)g << 8) | ((uint)(byte)b << 16) | ((uint)(byte)a << 24);

  /// <summary>One DXT1 block to sixteen opaque RGBA pixels.</summary>
  internal static void Dxt1(ReadOnlySpan<byte> block, Span<byte> destination, int stride) {
    Span<uint> colors = stackalloc uint[4];
    _Colors(BinaryPrimitives.ReadUInt16LittleEndian(block), BinaryPrimitives.ReadUInt16LittleEndian(block[2..]), false, 255, colors);
    var code = BinaryPrimitives.ReadUInt32LittleEndian(block[4..]);
    for (var y = 0; y < 4; ++y)
      for (var x = 0; x < 4; ++x, code >>= 2)
        BinaryPrimitives.WriteUInt32LittleEndian(destination[(y * stride + x * 4)..], colors[(int)(code & 3)]);
  }

  /// <summary>One DXT5 block to sixteen RGBA pixels, then un-premultiplied: FFmpeg's <c>dxt4_block</c>.</summary>
  internal static void Dxt4(ReadOnlySpan<byte> block, Span<byte> destination, int stride) {
    Span<uint> colors = stackalloc uint[4];
    _Colors(BinaryPrimitives.ReadUInt16LittleEndian(block[8..]), BinaryPrimitives.ReadUInt16LittleEndian(block[10..]), true, 0, colors);
    var code = BinaryPrimitives.ReadUInt32LittleEndian(block[12..]);
    Span<byte> indices = stackalloc byte[16];
    _Indices(block[2..], indices);
    int alpha0 = block[0], alpha1 = block[1];
    for (var y = 0; y < 4; ++y)
      for (var x = 0; x < 4; ++x, code >>= 2) {
        int index = indices[y * 4 + x];
        int alpha = index switch {
          0 => alpha0,
          1 => alpha1,
          _ when alpha0 > alpha1 => (byte)(((8 - index) * alpha0 + (index - 1) * alpha1) / 7),
          6 => 0,
          7 => 255,
          _ => (byte)(((6 - index) * alpha0 + (index - 1) * alpha1) / 5),
        };
        var pixel = colors[(int)(code & 3)] | ((uint)alpha << 24);
        var at = y * stride + x * 4;
        BinaryPrimitives.WriteUInt32LittleEndian(destination[at..], pixel);
        if (alpha == 0)
          continue;
        for (var c = 0; c < 3; ++c)
          destination[at + c] = (byte)Math.Min(destination[at + c] * 255 / alpha, 255);
      }
  }

  /// <summary>One unsigned RGTC1 block to sixteen single-channel samples: FFmpeg's <c>rgtc1u_gray_block</c>.</summary>
  internal static void Gray(ReadOnlySpan<byte> block, Span<byte> destination, int stride) {
    Span<int> table = stackalloc int[8];
    int r0 = block[0], r1 = block[1];
    table[0] = r0;
    table[1] = r1;
    if (r0 > r1) {
      for (var i = 2; i < 8; ++i)
        table[i] = ((8 - i) * r0 + (i - 1) * r1) / 7;
    } else {
      for (var i = 2; i < 6; ++i)
        table[i] = ((6 - i) * r0 + (i - 1) * r1) / 5;
      table[6] = 0;
      table[7] = 255;
    }
    Span<byte> indices = stackalloc byte[16];
    _Indices(block[2..], indices);
    for (var y = 0; y < 4; ++y)
      for (var x = 0; x < 4; ++x)
        destination[y * stride + x] = (byte)table[indices[y * 4 + x]];
  }

  /// <summary>Sixteen three-bit indices from two groups of three bytes.</summary>
  private static void _Indices(ReadOnlySpan<byte> source, Span<byte> indices) {
    for (var group = 0; group < 2; ++group) {
      var bits = source[group * 3] | (source[group * 3 + 1] << 8) | (source[group * 3 + 2] << 16);
      for (var i = 0; i < 8; ++i)
        indices[group * 8 + i] = (byte)((bits >> (i * 3)) & 7);
    }
  }

  /// <summary>Walks a texture's blocks in raster order, as FFmpeg's <c>exec_func</c> does: whole blocks only.</summary>
  internal static void Walk(byte[] texture, int start, int ratio, int width, int height, byte[] plane, int stride, int bytesPerPixel,
    BlockDecoder decode) {
    var across = width / 4;
    var down = height / 4;
    for (var y = 0; y < down; ++y)
      for (var x = 0; x < across; ++x)
        decode(texture.AsSpan(start + (y * across + x) * ratio), plane.AsSpan(y * 4 * stride + x * 4 * bytesPerPixel), stride);
  }

  internal delegate void BlockDecoder(ReadOnlySpan<byte> block, Span<byte> destination, int stride);
}

/// <summary>A decoded DXV picture at its coded size: RGBA for the DXT textures, planes for the high-quality ones.</summary>
internal sealed record DxvPicture(DxvTexture Texture, int CodedWidth, int CodedHeight, byte[]? Rgba, byte[]? Y, byte[]? Co, byte[]? Cg, byte[]? Alpha);

/// <summary>
/// Resolume DXV (<c>DXDI</c> for DXV 2, <c>DXD3</c> for DXV 3): GPU texture frames — DXT1, DXT5, or the
/// high-quality YCoCg forms YCG6 and YG10 — under a back-reference scheme of their own, LZF, or nothing.
/// </summary>
/// <remarks>
/// Converted from FFmpeg's <c>libavcodec/dxv.c</c> (Vittorio Giovara, Paul B Mahol), LGPL-2.1-or-later;
/// see <c>THIRD-PARTY-NOTICE.FFmpeg.txt</c>. The texture buffer persists from picture to picture, as
/// FFmpeg's does, because an LZF frame that expands short leaves the rest of the previous one in place.
/// </remarks>
internal sealed class DxvDecoder {

  internal const uint TagDxt1 = 0x44585431; // 'DXT1' as FFmpeg's MKBETAG: the bytes "1TXD"
  internal const uint TagDxt5 = 0x44585435;
  internal const uint TagYcg6 = 0x59434736;
  internal const uint TagYg10 = 0x59473130;

  private const int _PADDING = 64;

  private readonly int _codedWidth;
  private readonly int _codedHeight;
  private byte[] _texture = new byte[_PADDING];
  private byte[] _chroma = new byte[_PADDING];

  internal DxvDecoder(int width, int height) {
    this._codedWidth = (width + 15) & ~15;
    this._codedHeight = (height + 3) & ~3;
  }

  internal DxvTexture? LastTexture { get; private set; }

  internal DxvPicture Decode(byte[] packet) {
    ArgumentNullException.ThrowIfNull(packet);
    var gb = new DxvBytes(packet);
    var tag = gb.ReadUInt32();
    DxvTexture texture;
    var compression = 'D'; // D: this format's own back-references, L: LZF, R: raw
    var size = 0;
    var oldHeader = false;
    switch (tag) {
      case TagDxt1: texture = DxvTexture.Dxt1; break;
      case TagDxt5: texture = DxvTexture.Dxt5; break;
      case TagYcg6: texture = DxvTexture.Ycg6; break;
      case TagYg10: texture = DxvTexture.Yg10; break;
      default: {
        // DXV 2's header is only a size and a type byte.
        size = (int)(tag & 0x00FFFFFF);
        var type = (int)(tag >> 24);
        var major = (type & 0x0F) - 1;
        compression = (type & 0x80) != 0 ? 'R' : 'L';
        if ((type & 0x40) != 0)
          texture = DxvTexture.Dxt5;
        else if ((type & 0x20) != 0 || major == 1)
          texture = DxvTexture.Dxt1;
        else
          throw new InvalidDataException($"DXV header 0x{tag:X8} names no texture this decoder knows.");
        oldHeader = true;
        break;
      }
    }

    if (this._codedHeight / 2 / 4 < 1)
      throw new InvalidDataException("A DXV picture is at least eight rows tall.");

    if (!oldHeader) {
      gb.ReadByte();
      gb.ReadByte();
      if (gb.ReadByte() != 0)
        compression = 'R';
      gb.ReadByte();
      size = (int)gb.ReadUInt32();
    }
    if (size != gb.Left)
      throw new InvalidDataException($"DXV frame states {size} bytes of payload; {gb.Left} follow.");

    var rgba = texture is DxvTexture.Dxt1 or DxvTexture.Dxt5;
    var (ratio, rawRatio) = texture switch {
      DxvTexture.Dxt1 => (8, 16),
      DxvTexture.Dxt5 => (16, 16),
      DxvTexture.Ycg6 => (8, 4),
      _ => (16, 4),
    };
    var textureSize = this._codedWidth / (rawRatio / (rgba ? 4 : 1)) * this._codedHeight / 4 * ratio;
    this._Grow(ref this._texture, textureSize);
    var chromaSize = 0;
    if (!rgba) {
      chromaSize = this._codedWidth / 2 / 4 * this._codedHeight / 2 / 4 * 16;
      this._Grow(ref this._chroma, chromaSize);
    }

    switch (compression) {
      case 'R':
        if (gb.Left < textureSize)
          throw new InvalidDataException("DXV raw texture is cut short.");
        gb.Read(this._texture.AsSpan(0, textureSize));
        break;
      case 'L': {
        var produced = LzfDecompressor.Decompress(packet.AsSpan(gb.Position), textureSize, out _);
        var keep = Math.Min(produced.Length, this._texture.Length);
        produced.AsSpan(0, keep).CopyTo(this._texture);
        // FFmpeg clears the padding after what LZF produced; past that the previous picture's texture stays.
        Array.Clear(this._texture, keep, Math.Min(_PADDING, this._texture.Length - keep));
        break;
      }
      default:
        switch (texture) {
          case DxvTexture.Dxt1: _Dxt1(ref gb, this._texture, textureSize); break;
          case DxvTexture.Dxt5: _Dxt5(ref gb, this._texture, textureSize); break;
          case DxvTexture.Ycg6: {
            var opSize = this._codedWidth * this._codedHeight;
            _LumaOps(ref gb, this._texture, textureSize, opSize / 16);
            _ChromaOps(ref gb, this._chroma, chromaSize, opSize / 32, opSize / 32);
            break;
          }
          default: {
            var opSize = this._codedWidth * this._codedHeight;
            _ChromaOps(ref gb, this._texture, textureSize, opSize / 16, opSize / 16);
            _ChromaOps(ref gb, this._chroma, chromaSize, opSize / 32, opSize / 32);
            break;
          }
        }
        break;
    }

    this.LastTexture = texture;
    int w = this._codedWidth, h = this._codedHeight;
    switch (texture) {
      case DxvTexture.Dxt1: {
        var pixels = new byte[w * h * 4];
        DxvBlocks.Walk(this._texture, 0, 8, w, h, pixels, w * 4, 4, DxvBlocks.Dxt1);
        return new(texture, w, h, pixels, null, null, null, null);
      }
      case DxvTexture.Dxt5: {
        var pixels = new byte[w * h * 4];
        DxvBlocks.Walk(this._texture, 0, 16, w, h, pixels, w * 4, 4, DxvBlocks.Dxt4);
        return new(texture, w, h, pixels, null, null, null, null);
      }
      default: {
        var luma = new byte[w * h];
        var co = new byte[w / 2 * (h / 2)];
        var cg = new byte[w / 2 * (h / 2)];
        byte[]? alpha = null;
        if (texture == DxvTexture.Yg10) {
          alpha = new byte[w * h];
          DxvBlocks.Walk(this._texture, 8, 16, w, h, alpha, w, 1, DxvBlocks.Gray);
        }
        DxvBlocks.Walk(this._chroma, 0, 16, w / 2, h / 2, co, w / 2, 1, DxvBlocks.Gray);
        DxvBlocks.Walk(this._chroma, 8, 16, w / 2, h / 2, cg, w / 2, 1, DxvBlocks.Gray);
        DxvBlocks.Walk(this._texture, 0, ratio, w, h, luma, w, 1, DxvBlocks.Gray);
        return new(texture, w, h, null, luma, co, cg, alpha);
      }
    }
  }

  private void _Grow(ref byte[] buffer, int size) {
    if (buffer.Length < size + _PADDING)
      Array.Resize(ref buffer, size + _PADDING);
  }

  // ==============================================================================================
  // DXT1 and DXT5: two-bit operations on 32-bit words
  // ==============================================================================================

  /// <summary>
  /// The operation codes of FFmpeg's <c>CHECKPOINT</c>: 0 a new word from the input, 1 the word
  /// <paramref name="unit"/> back, 2 and 3 a word a byte's or a 16-bit word's worth of units further back.
  /// </summary>
  private static int _Checkpoint(ref DxvBytes gb, ref uint value, ref int state, ref int index, int unit, int position) {
    if (state == 0) {
      if (gb.Left < 4)
        throw new InvalidDataException("DXV operation word is cut short.");
      value = gb.ReadUInt32();
      state = 16;
    }
    var op = (int)(value & 3);
    value >>= 2;
    --state;
    switch (op) {
      case 1:
        index = unit;
        break;
      case 2:
        index = (gb.ReadByte() + 2) * unit;
        if (index > position)
          throw new InvalidDataException($"DXV reference {index} words back lies before the texture.");
        break;
      case 3:
        index = (gb.ReadUInt16() + 0x102) * unit;
        if (index > position)
          throw new InvalidDataException($"DXV reference {index} words back lies before the texture.");
        break;
    }
    return op;
  }

  private static uint _Word(byte[] texture, int position) => BinaryPrimitives.ReadUInt32LittleEndian(texture.AsSpan(position * 4));
  private static void _Word(byte[] texture, int position, uint value) => BinaryPrimitives.WriteUInt32LittleEndian(texture.AsSpan(position * 4), value);

  private static void _Dxt1(ref DxvBytes gb, byte[] texture, int size) {
    uint value = 0;
    int state = 0, index = 0, position = 2;
    _Word(texture, 0, gb.ReadUInt32());
    _Word(texture, 1, gb.ReadUInt32());
    while (position + 2 <= size / 4) {
      var op = _Checkpoint(ref gb, ref value, ref state, ref index, 2, position);
      if (op != 0) {
        _Word(texture, position, _Word(texture, position - index));
        ++position;
        _Word(texture, position, _Word(texture, position - index));
        ++position;
        continue;
      }
      for (var half = 0; half < 2; ++half) {
        op = _Checkpoint(ref gb, ref value, ref state, ref index, 2, position);
        _Word(texture, position, op != 0 ? _Word(texture, position - index) : gb.ReadUInt32());
        ++position;
      }
    }
  }

  private static void _Dxt5(ref DxvBytes gb, byte[] texture, int size) {
    uint value = 0;
    int state = 0, index = 0, position = 4, run = 0;
    for (var i = 0; i < 4; ++i)
      _Word(texture, i, gb.ReadUInt32());

    while (position + 2 <= size / 4) {
      if (run != 0) {
        --run;
        _Word(texture, position, _Word(texture, position - 4));
        ++position;
        _Word(texture, position, _Word(texture, position - 4));
        ++position;
      } else {
        if (gb.Left < 1)
          throw new InvalidDataException("DXV DXT5 operations are cut short.");
        if (state == 0) {
          value = gb.ReadUInt32();
          state = 16;
        }
        var code = (int)(value & 3);
        value >>= 2;
        --state;
        switch (code) {
          case 0: {
            // A long copy of whole blocks from the block before.
            var check = gb.ReadByte() + 1;
            if (check == 256) {
              int probe;
              do {
                probe = gb.ReadUInt16();
                check += probe;
              } while (probe == 0xFFFF);
            }
            while (check != 0 && position + 4 <= size / 4) {
              for (var i = 0; i < 4; ++i, ++position)
                _Word(texture, position, _Word(texture, position - 4));
              --check;
            }
            continue;
          }
          case 1: {
            run = gb.ReadByte();
            if (run == 255) {
              int probe;
              do {
                probe = gb.ReadUInt16();
                run += probe;
              } while (probe == 0xFFFF);
            }
            _Word(texture, position, _Word(texture, position - 4));
            ++position;
            _Word(texture, position, _Word(texture, position - 4));
            ++position;
            break;
          }
          case 2: {
            index = 8 + 4 * gb.ReadUInt16();
            if (index > position || (uint)(position - index) + 2 > size / 4)
              throw new InvalidDataException("DXV DXT5 reference lies outside the texture.");
            _Word(texture, position, _Word(texture, position - index));
            ++position;
            _Word(texture, position, _Word(texture, position - index));
            ++position;
            break;
          }
          default:
            _Word(texture, position, gb.ReadUInt32());
            ++position;
            _Word(texture, position, gb.ReadUInt32());
            ++position;
            break;
        }
      }

      var op = _Checkpoint(ref gb, ref value, ref state, ref index, 4, position);
      if (position + 2 > size / 4)
        throw new InvalidDataException("DXV DXT5 operations run past the texture.");
      if (op != 0) {
        if (index > position || (uint)(position - index) + 2 > size / 4)
          throw new InvalidDataException("DXV DXT5 reference lies outside the texture.");
        _Word(texture, position, _Word(texture, position - index));
        ++position;
        _Word(texture, position, _Word(texture, position - index));
        ++position;
      } else {
        op = _Checkpoint(ref gb, ref value, ref state, ref index, 4, position);
        if (op != 0 && (index > position || (uint)(position - index) + 2 > size / 4))
          throw new InvalidDataException("DXV DXT5 reference lies outside the texture.");
        _Word(texture, position, op != 0 ? _Word(texture, position - index) : gb.ReadUInt32());
        ++position;
        op = _Checkpoint(ref gb, ref value, ref state, ref index, 4, position);
        _Word(texture, position, op != 0 ? _Word(texture, position - index) : gb.ReadUInt32());
        ++position;
      }
    }
  }

  // ==============================================================================================
  // YCG6 and YG10: eight-byte BC4 blocks under prefix-coded operations
  // ==============================================================================================

  private static int _Hash16(int value) => (int)((0x9E3779B1u * (uint)(ushort)value) >> 24);
  private static int _Hash24(byte[] texture, int at) => (int)((0x9E3779B1u * (BinaryPrimitives.ReadUInt32LittleEndian(texture.AsSpan(at)) & 0xFFFFFF)) >> 24);
  private static ushort _Read16(byte[] texture, int at) => BinaryPrimitives.ReadUInt16LittleEndian(texture.AsSpan(at));
  private static void _Write16(byte[] texture, int at, int value) => BinaryPrimitives.WriteUInt16LittleEndian(texture.AsSpan(at), (ushort)value);
  private static uint _Read32(byte[] texture, int at) => BinaryPrimitives.ReadUInt32LittleEndian(texture.AsSpan(at));
  private static void _Write32(byte[] texture, int at, uint value) => BinaryPrimitives.WriteUInt32LittleEndian(texture.AsSpan(at), value);

  /// <summary>The luma texture of YCG6: one stream of operations over eight-byte blocks.</summary>
  private static void _LumaOps(ref DxvBytes gb, byte[] texture, int size, int maximumOps) {
    var opOffset = (int)gb.ReadUInt32();
    var opSize = gb.ReadUInt32();
    var dataStart = gb.Position;
    if (opOffset < 8 || opOffset - 8 > gb.Left)
      throw new InvalidDataException("DXV operation table offset is out of range.");
    gb.Skip(opOffset - 8);
    if (opSize > maximumOps)
      throw new InvalidDataException("DXV operation table is larger than the picture.");
    var ops = new byte[opSize];
    var skip = _Opcodes(ref gb, ops);
    gb.Seek(dataStart);

    var tab0 = new int[256];
    var tab1 = new int[256];
    Array.Fill(tab0, -1);
    Array.Fill(tab1, -1);
    var v = gb.ReadUInt32();
    _Write32(texture, 0, v);
    var vv = gb.ReadUInt32();
    tab0[_Hash16((int)v)] = 0;
    _Write32(texture, 4, vv);
    tab1[_Hash24(texture, 2)] = 2;

    var cursor = new _Cursor { Destination = 8 };
    while (cursor.Destination < size)
      _Operation(ref gb, texture, size, ops, ref cursor, tab0, tab1, 0);

    gb.Seek(dataStart + opOffset + skip - 8);
  }

  /// <summary>Two interleaved streams of operations over the two halves of sixteen-byte BC5 blocks.</summary>
  private static void _ChromaOps(ref DxvBytes gb, byte[] texture, int size, int maximumOps0, int maximumOps1) {
    var opOffset = (int)gb.ReadUInt32();
    var opSize0 = gb.ReadUInt32();
    var opSize1 = gb.ReadUInt32();
    var dataStart = gb.Position;
    if (opOffset < 12 || opOffset - 12 > gb.Left)
      throw new InvalidDataException("DXV operation table offset is out of range.");
    gb.Skip(opOffset - 12);
    if (opSize0 > maximumOps0)
      throw new InvalidDataException("DXV operation table is larger than the picture.");
    var ops0 = new byte[opSize0];
    var skip0 = _Opcodes(ref gb, ops0);
    if (opSize1 > maximumOps1)
      throw new InvalidDataException("DXV operation table is larger than the picture.");
    var ops1 = new byte[opSize1];
    var skip1 = _Opcodes(ref gb, ops1);
    gb.Seek(dataStart);

    for (var i = 0; i < 4; ++i)
      _Write32(texture, i * 4, gb.ReadUInt32());
    int[] tab0 = new int[256], tab1 = new int[256], tab2 = new int[256], tab3 = new int[256];
    Array.Fill(tab0, -1);
    Array.Fill(tab1, -1);
    Array.Fill(tab2, -1);
    Array.Fill(tab3, -1);
    tab0[_Hash16(_Read16(texture, 0))] = 0;
    tab1[_Hash24(texture, 2)] = 2;
    tab2[_Hash16(_Read16(texture, 8))] = 8;
    tab3[_Hash24(texture, 10)] = 10;

    var first = new _Cursor { Destination = 16 };
    var second = new _Cursor();
    while (first.Destination + 10 < size) {
      _Operation(ref gb, texture, size, ops0, ref first, tab0, tab1, 8);
      second.Destination = first.Destination;
      _Operation(ref gb, texture, size, ops1, ref second, tab2, tab3, 8);
      first.Destination = second.Destination;
    }

    gb.Seek(dataStart - 12 + opOffset + skip0 + skip1);
  }

  /// <summary>Where a stream of operations stands: its write position, its next operation and its repeat count.</summary>
  private struct _Cursor {
    public int Destination;
    public int Index;
    public int State;
  }

  /// <summary>One operation of FFmpeg's <c>dxv_decompress_cgo</c>: eight bytes of BC4 block from copies, hashes and the input.</summary>
  private static void _Operation(ref DxvBytes gb, byte[] texture, int size, byte[] ops, ref _Cursor cursor, int[] tab0, int[] tab1, int offset) {
    var dst = cursor.Destination;
    var back = 8 + offset;
    if (cursor.State <= 0) {
      if (cursor.Index >= ops.Length)
        throw new InvalidDataException("DXV operations run out before the texture is complete.");
      int opcode = ops[cursor.Index++];
      if (opcode == 0) {
        int v = gb.ReadByte();
        if (v == 255) {
          int more;
          do {
            if (gb.Left <= 0)
              throw new InvalidDataException("DXV repeat count is cut short.");
            more = gb.ReadUInt16();
            v += more;
          } while (more == 0xFFFF);
        }
        cursor.State = v + 4;
        _Write32(texture, dst, _Read32(texture, dst - back));
        _Write32(texture, dst + 4, _Read32(texture, dst - (4 + offset)));
        --cursor.State;
      } else {
        _Opcode(ref gb, texture, opcode, dst, back, tab0, tab1);
      }
    } else {
      _Write32(texture, dst, _Read32(texture, dst - back));
      _Write32(texture, dst + 4, _Read32(texture, dst - (4 + offset)));
      --cursor.State;
    }

    if (dst + 8 > size)
      throw new InvalidDataException("DXV operations run past the texture.");
    cursor.Destination = dst + 8;
  }

  private static int _Pointer(int[] table, int slot) {
    var at = table[slot];
    if (at < 0)
      throw new InvalidDataException("DXV operation names an empty hash slot.");
    return at;
  }

  private static int _Distance(ref DxvBytes gb, int back, int dst) {
    var distance = back * (gb.ReadUInt16() + 1);
    if (distance > dst)
      throw new InvalidDataException("DXV reference lies before the texture.");
    return dst - distance;
  }

  private static void _Opcode(ref DxvBytes gb, byte[] texture, int opcode, int dst, int back, int[] tab0, int[] tab1) {
    switch (opcode) {
      case 1:
        _Write32(texture, dst, _Read32(texture, dst - back));
        _Write32(texture, dst + 4, _Read32(texture, dst - back + 4));
        break;
      case 2: {
        var from = _Distance(ref gb, back, dst);
        var v = _Read32(texture, from);
        _Write32(texture, dst, v);
        _Write32(texture, dst + 4, _Read32(texture, from + 4));
        tab0[_Hash16((int)v)] = dst;
        tab1[_Hash24(texture, dst + 2)] = dst + 2;
        break;
      }
      case 3:
        _Write32(texture, dst, gb.ReadUInt32());
        _Write32(texture, dst + 4, gb.ReadUInt32());
        tab0[_Hash16(_Read16(texture, dst))] = dst;
        tab1[_Hash24(texture, dst + 2)] = dst + 2;
        break;
      case 4: {
        var t3 = _Pointer(tab1, gb.ReadByte());
        _Write16(texture, dst, gb.ReadUInt16());
        _Write16(texture, dst + 2, _Read16(texture, t3));
        texture[dst + 4] = texture[t3 + 2];
        _Write16(texture, dst + 5, gb.ReadUInt16());
        texture[dst + 7] = gb.ReadByte();
        tab0[_Hash16(_Read16(texture, dst))] = dst;
        break;
      }
      case 5: {
        var t3 = _Pointer(tab1, gb.ReadByte());
        _Write16(texture, dst, gb.ReadUInt16());
        _Write16(texture, dst + 2, gb.ReadUInt16());
        texture[dst + 4] = gb.ReadByte();
        _Write16(texture, dst + 5, _Read16(texture, t3));
        texture[dst + 7] = texture[t3 + 2];
        tab0[_Hash16(_Read16(texture, dst))] = dst;
        tab1[_Hash24(texture, dst + 2)] = dst + 2;
        break;
      }
      case 6: {
        var t0 = _Pointer(tab1, gb.ReadByte());
        var t1 = _Pointer(tab1, gb.ReadByte());
        _Write16(texture, dst, gb.ReadUInt16());
        _Write16(texture, dst + 2, _Read16(texture, t0));
        texture[dst + 4] = texture[t0 + 2];
        _Write16(texture, dst + 5, _Read16(texture, t1));
        texture[dst + 7] = texture[t1 + 2];
        tab0[_Hash16(_Read16(texture, dst))] = dst;
        break;
      }
      case 7: {
        var from = _Distance(ref gb, back, dst);
        _Write16(texture, dst, gb.ReadUInt16());
        _Write16(texture, dst + 2, _Read16(texture, from + 2));
        _Write32(texture, dst + 4, _Read32(texture, from + 4));
        tab0[_Hash16(_Read16(texture, dst))] = dst;
        tab1[_Hash24(texture, dst + 2)] = dst + 2;
        break;
      }
      case 8: {
        var t1 = _Pointer(tab0, gb.ReadByte());
        _Write16(texture, dst, _Read16(texture, t1));
        _Write16(texture, dst + 2, gb.ReadUInt16());
        _Write32(texture, dst + 4, gb.ReadUInt32());
        tab1[_Hash24(texture, dst + 2)] = dst + 2;
        break;
      }
      case 9: {
        var t1 = _Pointer(tab0, gb.ReadByte());
        var t3 = _Pointer(tab1, gb.ReadByte());
        _Write16(texture, dst, _Read16(texture, t1));
        _Write16(texture, dst + 2, _Read16(texture, t3));
        texture[dst + 4] = texture[t3 + 2];
        _Write16(texture, dst + 5, gb.ReadUInt16());
        texture[dst + 7] = gb.ReadByte();
        tab1[_Hash24(texture, dst + 2)] = dst + 2;
        break;
      }
      case 10: {
        var t1 = _Pointer(tab0, gb.ReadByte());
        var t3 = _Pointer(tab1, gb.ReadByte());
        _Write16(texture, dst, _Read16(texture, t1));
        _Write16(texture, dst + 2, gb.ReadUInt16());
        texture[dst + 4] = gb.ReadByte();
        _Write16(texture, dst + 5, _Read16(texture, t3));
        texture[dst + 7] = texture[t3 + 2];
        tab1[_Hash24(texture, dst + 2)] = dst + 2;
        break;
      }
      case 11: {
        var t0 = _Pointer(tab0, gb.ReadByte());
        var t3 = _Pointer(tab1, gb.ReadByte());
        var t1 = _Pointer(tab1, gb.ReadByte());
        _Write16(texture, dst, _Read16(texture, t0));
        _Write16(texture, dst + 2, _Read16(texture, t3));
        texture[dst + 4] = texture[t3 + 2];
        _Write16(texture, dst + 5, _Read16(texture, t1));
        texture[dst + 7] = texture[t1 + 2];
        break;
      }
      case 12: {
        var t1 = _Pointer(tab0, gb.ReadByte());
        var from = _Distance(ref gb, back, dst);
        _Write16(texture, dst, _Read16(texture, t1));
        _Write16(texture, dst + 2, _Read16(texture, from + 2));
        _Write32(texture, dst + 4, _Read32(texture, from + 4));
        tab1[_Hash24(texture, dst + 2)] = dst + 2;
        break;
      }
      case 13:
        _Write16(texture, dst, _Read16(texture, dst - back));
        _Write16(texture, dst + 2, gb.ReadUInt16());
        _Write32(texture, dst + 4, gb.ReadUInt32());
        tab1[_Hash24(texture, dst + 2)] = dst + 2;
        break;
      case 14: {
        var t3 = _Pointer(tab1, gb.ReadByte());
        _Write16(texture, dst, _Read16(texture, dst - back));
        _Write16(texture, dst + 2, _Read16(texture, t3));
        texture[dst + 4] = texture[t3 + 2];
        _Write16(texture, dst + 5, gb.ReadUInt16());
        texture[dst + 7] = gb.ReadByte();
        tab1[_Hash24(texture, dst + 2)] = dst + 2;
        break;
      }
      case 15: {
        var t3 = _Pointer(tab1, gb.ReadByte());
        _Write16(texture, dst, _Read16(texture, dst - back));
        _Write16(texture, dst + 2, gb.ReadUInt16());
        texture[dst + 4] = gb.ReadByte();
        _Write16(texture, dst + 5, _Read16(texture, t3));
        texture[dst + 7] = texture[t3 + 2];
        tab1[_Hash24(texture, dst + 2)] = dst + 2;
        break;
      }
      case 16: {
        var t3 = _Pointer(tab1, gb.ReadByte());
        var t1 = _Pointer(tab1, gb.ReadByte());
        _Write16(texture, dst, _Read16(texture, dst - back));
        _Write16(texture, dst + 2, _Read16(texture, t3));
        texture[dst + 4] = texture[t3 + 2];
        _Write16(texture, dst + 5, _Read16(texture, t1));
        texture[dst + 7] = texture[t1 + 2];
        break;
      }
      case 17: {
        var from = _Distance(ref gb, back, dst);
        _Write16(texture, dst, _Read16(texture, dst - back));
        _Write16(texture, dst + 2, _Read16(texture, from + 2));
        _Write32(texture, dst + 4, _Read32(texture, from + 4));
        tab1[_Hash24(texture, dst + 2)] = dst + 2;
        break;
      }
      default:
        // Codes above 17 write nothing; the block keeps what the buffer held.
        break;
    }
  }

  // ==============================================================================================
  // The operation tables: stored, one repeated byte, or prefix-coded
  // ==============================================================================================

  private static int _Opcodes(ref DxvBytes gb, byte[] destination) {
    var start = gb.Position;
    var flag = gb.Peek();
    switch (flag & 3) {
      case 0:
        gb.Skip(1);
        if (gb.Read(destination) != destination.Length)
          throw new InvalidDataException("DXV stored operation table is cut short.");
        break;
      case 1:
        gb.Skip(1);
        Array.Fill(destination, gb.ReadByte());
        break;
      default: {
        var table = new uint[256];
        var elements = _LengthTable(ref gb, table);
        _PrefixCoded(ref gb, table, destination, elements);
        break;
      }
    }
    return gb.Position - start;
  }

  /// <summary>FFmpeg's <c>fill_ltable</c>: how many of the 1024 table slots each operation code owns.</summary>
  private static int _LengthTable(ref DxvBytes gb, uint[] table) {
    uint half = 512, bits = 1023, left = 1024;
    int counter = 0, rightShift = 10, leftShift = 30;
    var mask = gb.ReadUInt32() >> 2;
    while (left != 0) {
      if (counter >= 256)
        throw new InvalidDataException("DXV operation length table has more than 256 entries.");
      var value = bits & mask;
      left = unchecked(left - (bits & mask));
      mask >>= rightShift;
      leftShift -= rightShift;
      table[counter++] = value;
      if (leftShift < 16) {
        if (gb.Left <= 0)
          throw new InvalidDataException("DXV operation length table is cut short.");
        uint input = gb.ReadUInt16();
        mask += input << leftShift;
        leftShift += 16;
      }
      if (left < half) {
        half >>= 1;
        bits >>= 1;
        --rightShift;
      }
    }

    while (counter > 0 && table[counter - 1] == 0)
      --counter;
    if (counter <= 0)
      throw new InvalidDataException("DXV operation length table is empty.");
    Array.Clear(table, counter, 256 - counter);
    if (leftShift >= 16)
      gb.Back(2);
    return counter;
  }

  /// <summary>FFmpeg's <c>fill_optable</c> and <c>get_opcodes</c>: the slot table built, then the codes read from the end backwards.</summary>
  private static void _PrefixCoded(ref DxvBytes gb, uint[] lengths, byte[] destination, int elements) {
    var symbols = new byte[1024];
    var shifts = new byte[1024];
    var nexts = new short[1024];

    var cumulative = new uint[256];
    cumulative[0] = lengths[0];
    for (var i = 0; i < elements - 1; ++i)
      cumulative[i + 1] = lengths[i + 1] + cumulative[i];

    var k = 0;
    if (cumulative[0] == 0)
      do {
        ++k;
      } while (k < 256 && cumulative[k] == 0);

    uint x = 0;
    uint j = 2;
    for (var i = 1024; i > 0; --i) {
      symbols[x] = (byte)k;
      while (k < 256 && j > cumulative[k])
        ++k;
      x = (x - 383) & 0x3FF;
      ++j;
    }

    Array.Copy(lengths, cumulative, elements);
    for (var i = 0; i < 1024; ++i) {
      int symbol = symbols[i];
      var count = cumulative[symbol]++;
      if (count == 0)
        throw new InvalidDataException("DXV operation code owns no slots.");
      var log = 31 - System.Numerics.BitOperations.LeadingZeroCount(count);
      if (log > 10)
        throw new InvalidDataException("DXV operation code owns too many slots.");
      shifts[i] = (byte)(10 - log);
      nexts[i] = unchecked((short)((count << shifts[i]) - 1024));
    }

    var source = gb.Data;
    var origin = gb.Position;
    var sizeInBits = (long)gb.ReadUInt32();
    var endOffset = (uint)(((sizeInBits + 7) >> 3) - 4);
    if ((int)endOffset <= 0 || gb.Left < endOffset)
      throw new InvalidDataException("DXV prefix-coded operations are cut short.");

    var offset = endOffset;
    var next = BinaryPrimitives.ReadUInt32LittleEndian(source.AsSpan(origin + (int)offset));
    var rightShift = (int)((((sizeInBits & 0xFF) - 1) & 7) + 15);
    var leftShift = 32 - rightShift;
    var index = (int)((next >> rightShift) & 0x3FF);
    for (var i = 0; i < destination.Length; ++i) {
      destination[i] = symbols[index];
      int shift = shifts[index];
      var sum = shift + leftShift;
      var bits = (int)(((next << leftShift) >> 1) >> (31 - shift));
      var newOffset = unchecked(offset - (uint)(sum >> 3));
      leftShift = sum & 7;
      index = bits + nexts[index];
      offset = newOffset;
      if (offset > endOffset)
        throw new InvalidDataException("DXV prefix-coded operations read before their start.");
      if ((uint)index >= 1024)
        throw new InvalidDataException("DXV prefix code leads outside its table.");
      next = BinaryPrimitives.ReadUInt32LittleEndian(source.AsSpan(origin + (int)offset));
    }

    gb.Skip(((sizeInBits + 7) >> 3) - 4);
  }
}

/// <summary>
/// Writes DXV 3 DXT1 frames as FFmpeg's <c>dxvenc</c> does: the texture padded to whole 16x16 blocks,
/// then each pair of words coded as a copy of an earlier pair, or each word as a copy of an earlier
/// colour or index word, or itself.
/// </summary>
/// <remarks>
/// The operation coding is converted from FFmpeg's <c>libavcodec/dxvenc.c</c> (Emma Worley),
/// LGPL-2.1-or-later. FFmpeg's three hash tables hold the latest position of each word or pair and forget
/// anything more than <c>0x20202</c> words back, the farthest a 16-bit distance reaches; dictionaries do
/// the same here. Blocks are compressed with this package's Hap DXT1 compressor, itself converted from
/// FFmpeg's <c>texturedspenc.c</c>.
/// </remarks>
internal sealed class DxvEncoder(int width, int height) {

  private const int _LOOKBACK = 0x20202;

  private readonly int _paddedWidth = (width + 15) & ~15;
  private readonly int _paddedHeight = (height + 15) & ~15;

  internal byte[] Encode(byte[] rgba) {
    var padded = new byte[this._paddedWidth * this._paddedHeight * 4];
    for (var y = 0; y < height; ++y)
      rgba.AsSpan(y * width * 4, width * 4).CopyTo(padded.AsSpan(y * this._paddedWidth * 4));

    var across = this._paddedWidth / 4;
    var down = this._paddedHeight / 4;
    var texture = new byte[across * down * 8];
    for (var by = 0; by < down; ++by)
      for (var bx = 0; bx < across; ++bx)
        Hap.HapBlockEncoding.CompressDxt1(padded.AsSpan((by * 4 * this._paddedWidth + bx * 4) * 4), this._paddedWidth * 4,
          texture.AsSpan((by * across + bx) * 8, 8));

    var output = new List<byte>(12 + texture.Length + 64);
    output.AddRange("1TXD"u8.ToArray());
    output.AddRange([4, 0, 0, 0, 0, 0, 0, 0]);
    this._Compress(texture, output);
    var payload = output.Count - 12;
    output[8] = (byte)payload;
    output[9] = (byte)(payload >> 8);
    output[10] = (byte)(payload >> 16);
    output[11] = (byte)(payload >> 24);
    return [.. output];
  }

  private void _Compress(byte[] texture, List<byte> output) {
    var words = texture.Length / 4;
    uint Word(int position) => BinaryPrimitives.ReadUInt32LittleEndian(texture.AsSpan(position * 4));
    ulong Pair(int position) => BinaryPrimitives.ReadUInt64LittleEndian(texture.AsSpan(position * 4));

    var combos = new Dictionary<ulong, int>();
    var colors = new Dictionary<uint, int>();
    var indices = new Dictionary<uint, int>();
    var opWordAt = -1;
    var state = 16;

    void Push(int distance) {
      if (state == 16) {
        opWordAt = output.Count;
        output.AddRange([0, 0, 0, 0]);
        state = 0;
      }
      int op;
      if (distance >= 0x102 * 2) {
        op = 3;
        var value = distance / 2 - 0x102;
        output.Add((byte)value);
        output.Add((byte)(value >> 8));
      } else if (distance >= 2 * 2) {
        op = 2;
        output.Add((byte)(distance / 2 - 2));
      } else if (distance == 2) {
        op = 1;
      } else {
        op = 0;
      }
      output[opWordAt + state / 4] |= (byte)(op << (state % 4 * 2));
      ++state;
    }

    void Forget<TKey>(Dictionary<TKey, int> table, TKey key, int position) where TKey : notnull {
      if (table.TryGetValue(key, out var previous) && previous <= position)
        table.Remove(key);
    }

    var pos = 0;
    combos[Pair(0)] = 0;
    output.AddRange(texture.AsSpan(0, 4).ToArray());
    colors[Word(0)] = 0;
    ++pos;
    output.AddRange(texture.AsSpan(4, 4).ToArray());
    indices[Word(1)] = 1;
    ++pos;

    while (pos + 2 <= words) {
      var combo = combos.TryGetValue(Pair(pos), out var previousPair) ? pos - previousPair : 0;
      Push(combo);
      if (pos >= _LOOKBACK)
        Forget(combos, Pair(pos - _LOOKBACK), pos - _LOOKBACK);
      combos[Pair(pos)] = pos;

      if (combo == 0) {
        var distance = colors.TryGetValue(Word(pos), out var previous) ? pos - previous : 0;
        Push(distance);
        if (distance == 0)
          output.AddRange(texture.AsSpan(pos * 4, 4).ToArray());
      }
      if (pos >= _LOOKBACK)
        Forget(colors, Word(pos - _LOOKBACK), pos - _LOOKBACK);
      colors[Word(pos)] = pos;
      ++pos;

      if (combo == 0) {
        var distance = indices.TryGetValue(Word(pos), out var previous) ? pos - previous : 0;
        Push(distance);
        if (distance == 0)
          output.AddRange(texture.AsSpan(pos * 4, 4).ToArray());
      }
      if (pos >= _LOOKBACK)
        Forget(indices, Word(pos - _LOOKBACK), pos - _LOOKBACK);
      indices[Word(pos)] = pos;
      ++pos;
    }
  }
}
