using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using FileFormat.Codecs.Lzf;

namespace FileFormat.Codecs.NotchLc;

/// <summary>
/// A byte cursor with FFmpeg's <c>bytestream2</c> manners: a read past the end yields zero and leaves the
/// cursor at the end, and a seek is clamped into the buffer.
/// </summary>
internal struct NotchLcBytes(byte[] data, int length) {
  private readonly byte[] _data = data;
  private readonly int _length = length;
  private int _position;

  public readonly int Position => this._position;
  public readonly int Left => this._length - this._position;

  public void Seek(long offset) => this._position = (int)Math.Clamp(offset, 0, this._length);

  public byte ReadByte() {
    if (this.Left < 1) {
      this._position = this._length;
      return 0;
    }
    return this._data[this._position++];
  }

  public ushort ReadUInt16() {
    if (this.Left < 2) {
      this._position = this._length;
      return 0;
    }
    var value = BinaryPrimitives.ReadUInt16LittleEndian(this._data.AsSpan(this._position));
    this._position += 2;
    return value;
  }

  public uint ReadUInt32() {
    if (this.Left < 4) {
      this._position = this._length;
      return 0;
    }
    var value = BinaryPrimitives.ReadUInt32LittleEndian(this._data.AsSpan(this._position));
    this._position += 4;
    return value;
  }

  public ulong ReadUInt64() {
    if (this.Left < 8) {
      this._position = this._length;
      return 0;
    }
    var value = BinaryPrimitives.ReadUInt64LittleEndian(this._data.AsSpan(this._position));
    this._position += 8;
    return value;
  }
}

/// <summary>A least-significant-bit-first reader that reads zeros past its end.</summary>
internal struct NotchLcBitReader(byte[] data, int start, int length) {
  private readonly byte[] _data = data;
  private readonly int _start = start;
  private readonly long _end = (long)Math.Max(length, 0) * 8;
  private long _position;

  public uint ReadBits(int count) {
    uint value = 0;
    for (var i = 0; i < count; ++i, ++this._position)
      if (this._position < this._end)
        value |= (uint)((this._data[this._start + (int)(this._position >> 3)] >> (int)(this._position & 7)) & 1) << i;
    return value;
  }
}

/// <summary>A decoded NotchLC picture: four 12-bit planes padded to whole 16x16 blocks.</summary>
internal sealed record NotchLcPicture(int Width, int Height, int Stride, ushort[] Y, ushort[] U, ushort[] V, ushort[] A, bool Opaque);

/// <summary>
/// NotchLC (<c>nclc</c> in QuickTime, <c>nlc1</c> in AVI): 12-bit YUV with alpha, all 4:4:4, as GPU-friendly
/// block textures — luma as 4x4 blocks of a range and up to four bits a sample, chroma and alpha as 16x16
/// blocks of interpolated endpoint pairs — packed with LZF, LZ4 or not at all.
/// </summary>
/// <remarks>
/// Converted from FFmpeg's <c>libavcodec/notchlc.c</c> (Paul B Mahol), LGPL-2.1-or-later; see
/// <c>THIRD-PARTY-NOTICE.FFmpeg.txt</c>. Followed byte for byte except in one place, the uncompressed form
/// (format 2): FFmpeg measures that form's table offsets from the start of the packet, which puts every
/// table sixteen bytes off; they are measured here from the start of the payload, as the compressed
/// forms' are. SPEC.md gives the evidence.
/// </remarks>
internal sealed class NotchLcDecoder {

  private const uint _MAGIC = 0x4E4C4331; // 'NLC1' read as a little-endian word: the bytes "1CLN".

  /// <summary>
  /// The largest picture area decoded: sixteen megasamples, 4096x4096 or 5120x3200. A frame's tables
  /// can describe far more than its packet holds, so a larger size is taken for damage.
  /// </summary>
  internal const long MaximumArea = 4096L * 4096;

  internal NotchLcPicture Decode(byte[] packet) {
    ArgumentNullException.ThrowIfNull(packet);
    if (packet.Length <= 40)
      throw new InvalidDataException($"A NotchLC packet is longer than forty bytes; this one has {packet.Length}.");
    if (BinaryPrimitives.ReadUInt32LittleEndian(packet) != _MAGIC)
      throw new InvalidDataException("NotchLC packet does not begin with its NLC1 tag.");
    var uncompressed = BinaryPrimitives.ReadUInt32LittleEndian(packet.AsSpan(4));
    var format = BinaryPrimitives.ReadUInt32LittleEndian(packet.AsSpan(12));
    var payload = packet.AsSpan(16);

    byte[] buffer;
    switch (format) {
      case 0: {
        if (uncompressed > (ulong)payload.Length * 132 + LzfDecompressor.MaximumOvershoot)
          throw new InvalidDataException($"NotchLC LZF payload of {payload.Length} bytes cannot expand to {uncompressed}.");
        var produced = LzfDecompressor.Decompress(payload, (int)uncompressed, out _);
        if (produced.Length < uncompressed)
          throw new InvalidDataException($"NotchLC LZF payload expands to {produced.Length} bytes, not {uncompressed}.");
        buffer = produced;
        break;
      }
      case 1:
        if (payload.Length < uncompressed / 255)
          throw new InvalidDataException($"NotchLC LZ4 payload of {payload.Length} bytes cannot expand to {uncompressed}.");
        buffer = _Lz4(payload, (int)uncompressed);
        break;
      case 2:
        buffer = payload.ToArray();
        break;
      default:
        throw new NotSupportedException($"NotchLC compression format {format} is not one FFmpeg or this decoder knows (0 LZF, 1 LZ4, 2 none).");
    }

    return _DecodeBlocks(buffer, format == 2 ? buffer.Length : (int)uncompressed, uncompressed);
  }

  /// <summary>
  /// NotchLC's LZ4: standard sequences, but a zero distance is an error rather than an end, and a
  /// reference before the start reads zeros from the decoder's initially empty history window.
  /// </summary>
  internal static byte[] _Lz4(ReadOnlySpan<byte> source, int expected) {
    var output = new byte[Math.Min(expected, Math.Max(1024, source.Length * 8))];
    var length = 0;
    var at = 0;

    while (at < source.Length) {
      int token = source[at++];
      var literals = token >> 4;
      if (literals == 15) {
        int more;
        do {
          more = at < source.Length ? source[at++] : 0;
          literals += more;
        } while (more == 255);
      }
      if (source.Length - at < literals)
        throw new InvalidDataException("NotchLC LZ4 literal run is cut short.");
      _Append(ref output, ref length, expected, source.Slice(at, literals));
      at += literals;
      if (at >= source.Length)
        break;

      var distance = at + 2 <= source.Length ? BinaryPrimitives.ReadUInt16LittleEndian(source[at..]) : 0;
      at = Math.Min(at + 2, source.Length);
      if (distance == 0)
        throw new InvalidDataException("NotchLC LZ4 match has a distance of zero.");
      var match = 4 + (token & 0x0F);
      if (match == 19) {
        int more;
        do {
          more = at < source.Length ? source[at++] : 0;
          match += more;
        } while (more == 255);
      }
      if (length + match > expected)
        throw new InvalidDataException($"NotchLC LZ4 payload expands past the {expected} bytes its header states.");
      if (length + match > output.Length)
        Array.Resize(ref output, Math.Min(expected, Math.Max(length + match, output.Length * 2)));
      for (var i = 0; i < match; ++i, ++length)
        output[length] = length >= distance ? output[length - distance] : (byte)0;
    }

    if (length != expected)
      throw new InvalidDataException($"NotchLC LZ4 payload expands to {length} bytes, not {expected}.");
    return output;
  }

  private static void _Append(ref byte[] output, ref int length, int expected, ReadOnlySpan<byte> bytes) {
    if (length + bytes.Length > expected)
      throw new InvalidDataException($"NotchLC LZ4 payload expands past the {expected} bytes its header states.");
    if (length + bytes.Length > output.Length)
      Array.Resize(ref output, Math.Min(expected, Math.Max(length + bytes.Length, output.Length * 2)));
    bytes.CopyTo(output.AsSpan(length));
    length += bytes.Length;
  }

  private static NotchLcPicture _DecodeBlocks(byte[] buffer, int length, uint uncompressed) {
    var gb = new NotchLcBytes(buffer, length);
    var width = gb.ReadUInt32();
    var height = gb.ReadUInt32();
    if (width == 0 || height == 0 || width > 16384 || height > 16384 || (long)width * height > MaximumArea)
      throw new InvalidDataException($"NotchLC texture size {width}x{height} is unusable or larger than {MaximumArea} samples.");

    var uvOffsetData = _Scaled(ref gb, uncompressed, "chroma offset table");
    var yControl = _Scaled(ref gb, uncompressed, "luma control words");
    var aControl = _Scaled(ref gb, uncompressed, "alpha control words");
    var uvData = _Scaled(ref gb, uncompressed, "chroma data");
    var yDataSize = gb.ReadUInt32();
    if (yDataSize >= uint.MaxValue / 4)
      throw new InvalidDataException("NotchLC luma data size is out of range.");
    var aData = _Scaled(ref gb, uncompressed, "alpha data");
    _Scaled(ref gb, uncompressed, "alpha count");
    var dataEnd = gb.ReadUInt32();
    if (dataEnd > uncompressed)
      throw new InvalidDataException($"NotchLC data end {dataEnd} lies past the {uncompressed} bytes of the frame.");
    var rowOffsets = gb.Position;
    if (dataEnd <= yDataSize)
      throw new InvalidDataException("NotchLC luma data is larger than the frame.");
    var yData = dataEnd - yDataSize;
    if (yData <= aData)
      throw new InvalidDataException("NotchLC luma data starts before the alpha data.");
    var uvCountOffset = yData - aData;

    int w = (int)width, h = (int)height;
    var blocksAcross = (w + 3) / 4;
    var strips = (h + 3) / 4;
    gb.Seek(yControl);
    // The luma control words are the one table whose size the picture fixes; it bounds the picture by
    // what the frame holds before any plane is allocated.
    if (gb.Left < (long)strips * blocksAcross * 4)
      throw new InvalidDataException($"NotchLC frame is too short for the luma control words of a {w}x{h} picture.");

    var stride = (w + 15) & ~15;
    var rows = (h + 15) & ~15;
    var y = new ushort[stride * rows];
    var u = new ushort[stride * rows];
    var v = new ushort[stride * rows];
    var a = new ushort[stride * rows];

    var rowTable = new NotchLcBytes(buffer, length);
    rowTable.Seek(rowOffsets);
    for (var top = 0; top < h; top += 4) {
      var rowOffset = rowTable.ReadUInt32();
      var data = new NotchLcBytes(buffer, length);
      data.Seek(unchecked((int)(yData + rowOffset)));
      var bits = new NotchLcBitReader(buffer, data.Position, data.Left);
      for (var x = 0; x < w; x += 4) {
        var item = gb.ReadUInt32();
        var minimum = item & 4095;
        var maximum = (item >> 12) & 4095;
        var difference = unchecked(maximum - minimum);
        for (var i = 0; i < 4; ++i) {
          var count = (int)((item >> (24 + 2 * i)) & 3) + 1;
          var divisor = (1u << count) - 1;
          var add = divisor - 1;
          for (var j = 0; j < 4; ++j)
            y[(top + i) * stride + x + j] = _Clip12(unchecked(minimum + (difference * bits.ReadBits(count) + add) / divisor));
        }
      }
    }

    var opaque = uvCountOffset == aControl;
    var alphaData = new NotchLcBytes(buffer, length);
    gb.Seek(aControl);
    if (opaque) {
      Array.Fill(a, (ushort)4095);
    } else {
      if (gb.Left < (long)((h + 15) / 16) * ((w + 15) / 16) * 8)
        throw new InvalidDataException("NotchLC frame is too short for its alpha control words.");
      for (var top = 0; top < h; top += 16)
      for (var x = 0; x < w; x += 16) {
        var modes = gb.ReadUInt32();
        var offset = gb.ReadUInt32();
        if (offset >= uint.MaxValue / 4)
          throw new InvalidDataException("NotchLC alpha offset is out of range.");
        offset = unchecked(offset * 4 + uvData + aData);
        if (offset >= dataEnd)
          throw new InvalidDataException("NotchLC alpha data lies past the end of the frame.");
        alphaData.Seek(offset);
        for (var by = 0; by < 4; ++by)
        for (var bx = 0; bx < 4; ++bx, modes >>= 2) {
          var at = (top + by * 4) * stride + x + bx * 4;
          switch (modes & 3) {
            case 0:
              for (var i = 0; i < 4; ++i)
                a.AsSpan(at + i * stride, 4).Clear();
              break;
            case 1:
              for (var i = 0; i < 4; ++i)
                a.AsSpan(at + i * stride, 4).Fill(4095);
              break;
            case 2: {
              var control = alphaData.ReadUInt64();
              var first = _Widen((int)(control & 0xFF));
              var second = _Widen((int)((control >> 8) & 0xFF));
              control >>= 16;
              for (var i = 0; i < 4; ++i)
                for (var j = 0; j < 4; ++j, control >>= 3) {
                  var selector = (int)(control & 7);
                  a[at + i * stride + j] = (ushort)((first * (7 - selector) + second * selector + 6) / 7);
                }
              break;
            }
            default:
              throw new InvalidDataException("NotchLC alpha block mode 3 is undefined.");
          }
        }
      }
    }

    rowTable.Seek(uvOffsetData);
    var chroma = new NotchLcBytes(buffer, length);
    var blockU = new int[256];
    var blockV = new int[256];
    for (var top = 0; top < h; top += 16)
    for (var x = 0; x < w; x += 16) {
      var offset = unchecked(rowTable.ReadUInt32() * 4);
      Array.Clear(blockU);
      Array.Clear(blockV);
      chroma.Seek(unchecked((int)(uvData + offset)));
      var is8x8 = chroma.ReadUInt16();
      var escape = chroma.ReadUInt16();
      if (escape == 0 && is8x8 == 0) {
        var (u0, v0, u1, v1, locations) = _Endpoints(ref chroma);
        for (var i = 0; i < 16; i += 4)
        for (var j = 0; j < 16; j += 4, locations >>= 2)
          _Fill(blockU, blockV, i, j, 4, u0, v0, u1, v1, (int)(locations & 3));
      } else {
        for (var i = 0; i < 16; i += 8)
        for (var j = 0; j < 16; j += 8, is8x8 >>= 1) {
          if ((is8x8 & 1) != 0) {
            var (u0, v0, u1, v1, locations) = _Endpoints(ref chroma);
            for (var ii = 0; ii < 8; ii += 2)
            for (var jj = 0; jj < 8; jj += 2, locations >>= 2)
              _Fill(blockU, blockV, i + ii, j + jj, 2, u0, v0, u1, v1, (int)(locations & 3));
          } else if (escape != 0) {
            for (var ii = 0; ii < 8; ii += 4)
            for (var jj = 0; jj < 8; jj += 4) {
              var (u0, v0, u1, v1, locations) = _Endpoints(ref chroma);
              for (var iii = 0; iii < 4; ++iii)
              for (var jjj = 0; jjj < 4; ++jjj, locations >>= 2)
                _Fill(blockU, blockV, i + ii + iii, j + jj + jjj, 1, u0, v0, u1, v1, (int)(locations & 3));
            }
          }
        }
      }

      for (var i = 0; i < 16; ++i)
        for (var j = 0; j < 16; ++j) {
          u[(top + i) * stride + x + j] = (ushort)blockU[i * 16 + j];
          v[(top + i) * stride + x + j] = (ushort)blockV[i * 16 + j];
        }
    }

    return new(w, h, stride, y, u, v, a, opaque);
  }

  private static uint _Scaled(ref NotchLcBytes gb, uint uncompressed, string what) {
    var value = gb.ReadUInt32();
    if (value >= uint.MaxValue / 4)
      throw new InvalidDataException($"NotchLC {what} offset is out of range.");
    value *= 4;
    if (value >= uncompressed)
      throw new InvalidDataException($"NotchLC {what} offset {value} lies past the {uncompressed} bytes of the frame.");
    return value;
  }

  private static ushort _Clip12(uint value) {
    var signed = unchecked((int)value);
    return signed < 0 ? (ushort)0 : signed > 4095 ? (ushort)4095 : (ushort)signed;
  }

  /// <summary>An eight-bit endpoint widened to twelve bits by repeating its high nibble.</summary>
  internal static int _Widen(int value) => (value << 4) | (value >> 4);

  private static (int U0, int V0, int U1, int V1, uint Locations) _Endpoints(ref NotchLcBytes data) {
    var u0 = _Widen(data.ReadByte());
    var v0 = _Widen(data.ReadByte());
    var u1 = _Widen(data.ReadByte());
    var v1 = _Widen(data.ReadByte());
    return (u0, v0, u1, v1, data.ReadUInt32());
  }

  private static void _Fill(int[] u, int[] v, int row, int column, int size, int u0, int v0, int u1, int v1, int selector) {
    var uValue = (u0 * (3 - selector) + u1 * selector + 2) / 3;
    var vValue = (v0 * (3 - selector) + v1 * selector + 2) / 3;
    for (var i = 0; i < size; ++i)
      for (var j = 0; j < size; ++j) {
        u[(row + i) * 16 + column + j] = uValue;
        v[(row + i) * 16 + column + j] = vValue;
      }
  }
}

/// <summary>
/// Writes NotchLC frames as LZ4-packed textures: every luma block at the fewest bits a row that reproduce
/// it best, every chroma block as sixteen 4x4 cells with their own endpoint pairs, and alpha — where
/// the picture has any — as opaque, transparent or interpolated 4x4 cells.
/// </summary>
/// <remarks>
/// This package's own encoder: FFmpeg has none. The table order inside a frame is the one the
/// uncompressed vendor sample shows — header, luma row offsets, chroma offsets, luma control words,
/// alpha control words, chroma data, alpha data, luma data — and the LZ4 packing is a plain greedy
/// matcher. Lossy: chroma and alpha endpoints are eight-bit and luma is at most sixteen levels between a
/// block's extremes, so a block whose samples span fifteen levels or fewer is the only kind kept exactly.
/// </remarks>
internal sealed class NotchLcEncoder(int width, int height) {

  internal byte[] Encode(ushort[] y, ushort[] u, ushort[] v, ushort[]? alpha) {
    var blocksAcross = (width + 3) / 4;
    var strips = (height + 3) / 4;
    var bigAcross = (width + 15) / 16;
    var bigDown = (height + 15) / 16;
    var bigCount = bigAcross * bigDown;

    // Luma: control words and one bitstream per strip of four rows.
    var controls = new uint[strips * blocksAcross];
    var yData = new MemoryStream();
    var rowOffsets = new uint[strips];
    for (var strip = 0; strip < strips; ++strip) {
      rowOffsets[strip] = (uint)yData.Length;
      var bits = new NotchLcBitWriter(yData);
      for (var bx = 0; bx < blocksAcross; ++bx)
        controls[strip * blocksAcross + bx] = _LumaBlock(y, bx * 4, strip * 4, bits);
      bits.Flush();
    }

    // Chroma: every 16x16 block in its finest form, sixteen cells of per-sample selectors.
    var uvData = new MemoryStream();
    var uvOffsets = new uint[bigCount];
    for (var by = 0; by < bigDown; ++by)
    for (var bx = 0; bx < bigAcross; ++bx) {
      uvOffsets[by * bigAcross + bx] = (uint)(uvData.Length / 4);
      _ChromaBlock(u, v, bx * 16, by * 16, uvData);
    }

    // Alpha, when the picture is not opaque everywhere.
    var hasAlpha = alpha != null && Array.Exists(alpha, static value => value != 4095);
    var alphaControls = new MemoryStream();
    var alphaData = new MemoryStream();
    if (hasAlpha)
      for (var by = 0; by < bigDown; ++by)
      for (var bx = 0; bx < bigAcross; ++bx)
        _AlphaBlock(alpha!, bx * 16, by * 16, alphaControls, alphaData);

    var headerSize = 40;
    var rowOffsetsAt = headerSize;
    var uvOffsetsAt = rowOffsetsAt + strips * 4;
    var yControlAt = uvOffsetsAt + bigCount * 4;
    var aControlAt = yControlAt + controls.Length * 4;
    var uvDataAt = aControlAt + (int)alphaControls.Length;
    var aDataAt = uvDataAt + (int)uvData.Length;
    var yDataAt = aDataAt + (int)alphaData.Length;
    var end = yDataAt + (int)yData.Length;

    var frame = new byte[end];
    var span = frame.AsSpan();
    BinaryPrimitives.WriteUInt32LittleEndian(span, (uint)width);
    BinaryPrimitives.WriteUInt32LittleEndian(span[4..], (uint)height);
    BinaryPrimitives.WriteUInt32LittleEndian(span[8..], (uint)uvOffsetsAt / 4);
    BinaryPrimitives.WriteUInt32LittleEndian(span[12..], (uint)yControlAt / 4);
    BinaryPrimitives.WriteUInt32LittleEndian(span[16..], (uint)aControlAt / 4);
    BinaryPrimitives.WriteUInt32LittleEndian(span[20..], (uint)uvDataAt / 4);
    BinaryPrimitives.WriteUInt32LittleEndian(span[24..], (uint)yData.Length);
    BinaryPrimitives.WriteUInt32LittleEndian(span[28..], (uint)uvData.Length / 4);
    BinaryPrimitives.WriteUInt32LittleEndian(span[32..], (uint)alphaData.Length / 4);
    BinaryPrimitives.WriteUInt32LittleEndian(span[36..], (uint)end);
    for (var i = 0; i < strips; ++i)
      BinaryPrimitives.WriteUInt32LittleEndian(span[(rowOffsetsAt + i * 4)..], rowOffsets[i]);
    for (var i = 0; i < bigCount; ++i)
      BinaryPrimitives.WriteUInt32LittleEndian(span[(uvOffsetsAt + i * 4)..], uvOffsets[i]);
    for (var i = 0; i < controls.Length; ++i)
      BinaryPrimitives.WriteUInt32LittleEndian(span[(yControlAt + i * 4)..], controls[i]);
    alphaControls.ToArray().CopyTo(frame, aControlAt);
    uvData.ToArray().CopyTo(frame, uvDataAt);
    alphaData.ToArray().CopyTo(frame, aDataAt);
    yData.ToArray().CopyTo(frame, yDataAt);

    var packed = Lz4Packer.Pack(frame);
    var packet = new byte[16 + packed.Length];
    "1CLN"u8.CopyTo(packet);
    BinaryPrimitives.WriteUInt32LittleEndian(packet.AsSpan(4), (uint)frame.Length);
    BinaryPrimitives.WriteUInt32LittleEndian(packet.AsSpan(8), (uint)packed.Length);
    BinaryPrimitives.WriteUInt32LittleEndian(packet.AsSpan(12), 1);
    packed.CopyTo(packet, 16);
    return packet;
  }

  private ushort _Sample(ushort[] plane, int x, int y) => plane[Math.Min(y, height - 1) * width + Math.Min(x, width - 1)];

  /// <summary>Codes one 4x4 luma block; each row gets the fewest bits that reproduce it as well as four bits would.</summary>
  private uint _LumaBlock(ushort[] plane, int x0, int y0, NotchLcBitWriter bits) {
    Span<int> samples = stackalloc int[16];
    int minimum = 4095, maximum = 0;
    for (var i = 0; i < 16; ++i) {
      samples[i] = this._Sample(plane, x0 + (i & 3), y0 + (i >> 2));
      minimum = Math.Min(minimum, samples[i]);
      maximum = Math.Max(maximum, samples[i]);
    }

    var difference = maximum - minimum;
    var item = (uint)minimum | ((uint)maximum << 12);
    Span<int> codes = stackalloc int[4];
    for (var row = 0; row < 4; ++row) {
      var bestCount = 1;
      var bestError = long.MaxValue;
      for (var count = 1; count <= 4; ++count) {
        long error = 0;
        for (var j = 0; j < 4; ++j)
          error += Math.Abs(_Nearest(samples[row * 4 + j], minimum, difference, count, out _) - samples[row * 4 + j]);
        if (error < bestError) {
          bestError = error;
          bestCount = count;
        }
      }
      item |= (uint)(bestCount - 1) << (24 + row * 2);
      for (var j = 0; j < 4; ++j) {
        _Nearest(samples[row * 4 + j], minimum, difference, bestCount, out var code);
        bits.Write((uint)code, bestCount);
      }
    }
    return item;
  }

  /// <summary>The code of <paramref name="count"/> bits whose reconstruction lies nearest a sample, and that reconstruction.</summary>
  private static int _Nearest(int sample, int minimum, int difference, int count, out int code) {
    var divisor = (1 << count) - 1;
    code = 0;
    var best = minimum;
    for (var candidate = 0; candidate <= divisor; ++candidate) {
      var value = minimum + (difference * candidate + divisor - 1) / divisor;
      if (Math.Abs(value - sample) < Math.Abs(best - sample)) {
        best = value;
        code = candidate;
      }
    }
    return best;
  }

  private void _ChromaBlock(ushort[] u, ushort[] v, int x0, int y0, MemoryStream output) {
    Span<byte> header = [0, 0, 1, 0];
    output.Write(header);
    Span<int> cellU = stackalloc int[16];
    Span<int> cellV = stackalloc int[16];
    Span<byte> cell = stackalloc byte[8];
    for (var i = 0; i < 16; i += 8)
    for (var j = 0; j < 16; j += 8)
    for (var ii = 0; ii < 8; ii += 4)
    for (var jj = 0; jj < 8; jj += 4) {
      for (var k = 0; k < 16; ++k) {
        cellU[k] = this._Sample(u, x0 + j + jj + (k & 3), y0 + i + ii + (k >> 2));
        cellV[k] = this._Sample(v, x0 + j + jj + (k & 3), y0 + i + ii + (k >> 2));
      }
      _ChromaCell(cellU, cellV, cell);
      output.Write(cell);
    }
  }

  /// <summary>
  /// One 4x4 chroma cell: the two samples farthest apart as the endpoint pair, each sample taking the
  /// nearest of the four colours the pair spans.
  /// </summary>
  private static void _ChromaCell(Span<int> u, Span<int> v, Span<byte> destination) {
    int first = 0, second = 0;
    long widest = -1;
    for (var a = 0; a < 16; ++a)
      for (var b = a; b < 16; ++b) {
        var du = (long)u[a] - u[b];
        var dv = (long)v[a] - v[b];
        if (du * du + dv * dv > widest) {
          widest = du * du + dv * dv;
          first = a;
          second = b;
        }
      }

    var u0 = _Narrow(u[first]);
    var v0 = _Narrow(v[first]);
    var u1 = _Narrow(u[second]);
    var v1 = _Narrow(v[second]);
    var wu0 = NotchLcDecoder._Widen(u0);
    var wv0 = NotchLcDecoder._Widen(v0);
    var wu1 = NotchLcDecoder._Widen(u1);
    var wv1 = NotchLcDecoder._Widen(v1);
    uint locations = 0;
    for (var k = 0; k < 16; ++k) {
      var best = 0;
      var bestError = long.MaxValue;
      for (var selector = 0; selector < 4; ++selector) {
        long du = (wu0 * (3 - selector) + wu1 * selector + 2) / 3 - u[k];
        long dv = (wv0 * (3 - selector) + wv1 * selector + 2) / 3 - v[k];
        if (du * du + dv * dv < bestError) {
          bestError = du * du + dv * dv;
          best = selector;
        }
      }
      locations |= (uint)best << (k * 2);
    }
    destination[0] = (byte)u0;
    destination[1] = (byte)v0;
    destination[2] = (byte)u1;
    destination[3] = (byte)v1;
    BinaryPrimitives.WriteUInt32LittleEndian(destination[4..], locations);
  }

  /// <summary>The eight-bit endpoint whose widening lies nearest a twelve-bit sample.</summary>
  private static int _Narrow(int sample) {
    var best = 0;
    for (var candidate = 1; candidate < 256; ++candidate)
      if (Math.Abs(NotchLcDecoder._Widen(candidate) - sample) < Math.Abs(NotchLcDecoder._Widen(best) - sample))
        best = candidate;
    return best;
  }

  private void _AlphaBlock(ushort[] alpha, int x0, int y0, MemoryStream controls, MemoryStream data) {
    uint modes = 0;
    var offset = (uint)(data.Length / 4);
    Span<int> cell = stackalloc int[16];
    Span<byte> coded = stackalloc byte[8];
    for (var by = 0; by < 4; ++by)
    for (var bx = 0; bx < 4; ++bx) {
      bool allClear = true, allOpaque = true;
      for (var k = 0; k < 16; ++k) {
        cell[k] = this._Sample(alpha, x0 + bx * 4 + (k & 3), y0 + by * 4 + (k >> 2));
        allClear &= cell[k] == 0;
        allOpaque &= cell[k] == 4095;
      }
      var mode = allClear ? 0u : allOpaque ? 1u : 2u;
      modes |= mode << ((by * 4 + bx) * 2);
      if (mode != 2)
        continue;

      int minimum = 4095, maximum = 0;
      foreach (var sample in cell) {
        minimum = Math.Min(minimum, sample);
        maximum = Math.Max(maximum, sample);
      }
      var first = _Narrow(minimum);
      var second = _Narrow(maximum);
      var wide0 = NotchLcDecoder._Widen(first);
      var wide1 = NotchLcDecoder._Widen(second);
      ulong control = (uint)first | ((uint)second << 8);
      for (var k = 0; k < 16; ++k) {
        var best = 0;
        var bestError = int.MaxValue;
        for (var selector = 0; selector < 8; ++selector) {
          var error = Math.Abs((wide0 * (7 - selector) + wide1 * selector + 6) / 7 - cell[k]);
          if (error < bestError) {
            bestError = error;
            best = selector;
          }
        }
        control |= (ulong)best << (16 + k * 3);
      }
      BinaryPrimitives.WriteUInt64LittleEndian(coded, control);
      data.Write(coded);
    }

    Span<byte> word = stackalloc byte[8];
    BinaryPrimitives.WriteUInt32LittleEndian(word, modes);
    BinaryPrimitives.WriteUInt32LittleEndian(word[4..], offset);
    controls.Write(word);
  }
}

/// <summary>A least-significant-bit-first writer appending whole bytes to a stream.</summary>
internal sealed class NotchLcBitWriter(MemoryStream output) {
  private uint _accumulator;
  private int _count;

  public void Write(uint value, int count) {
    for (var i = 0; i < count; ++i) {
      this._accumulator |= ((value >> i) & 1) << this._count;
      if (++this._count == 8) {
        output.WriteByte((byte)this._accumulator);
        this._accumulator = 0;
        this._count = 0;
      }
    }
  }

  public void Flush() {
    if (this._count == 0)
      return;
    output.WriteByte((byte)this._accumulator);
    this._accumulator = 0;
    this._count = 0;
  }
}

/// <summary>A greedy single-probe LZ4 block packer: matches of four bytes or more found through a hash of the next four.</summary>
internal static class Lz4Packer {

  private const int _HASH_BITS = 16;
  private const int _MIN_MATCH = 4;
  private const int _MAX_DISTANCE = 65535;

  internal static byte[] Pack(ReadOnlySpan<byte> input) {
    var output = new List<byte>(input.Length / 2 + 16);
    var table = new int[1 << _HASH_BITS];
    Array.Fill(table, -1);
    var anchor = 0;
    var at = 0;
    // The last five bytes stay literals, as the LZ4 block format asks of an encoder.
    var limit = input.Length - 12;

    while (at < limit) {
      var hash = _Hash(input[at..]);
      var candidate = table[hash];
      table[hash] = at;
      if (candidate < 0 || at - candidate > _MAX_DISTANCE || !input.Slice(candidate, _MIN_MATCH).SequenceEqual(input.Slice(at, _MIN_MATCH))) {
        ++at;
        continue;
      }

      var length = _MIN_MATCH;
      while (at + length < input.Length - 5 && input[candidate + length] == input[at + length])
        ++length;
      _Sequence(output, input[anchor..at], at - candidate, length);
      at += length;
      anchor = at;
    }

    _Sequence(output, input[anchor..], 0, 0);
    return [.. output];
  }

  private static int _Hash(ReadOnlySpan<byte> bytes)
    => (int)((BinaryPrimitives.ReadUInt32LittleEndian(bytes) * 2654435761u) >> (32 - _HASH_BITS));

  private static void _Sequence(List<byte> output, ReadOnlySpan<byte> literals, int distance, int match) {
    var literalNibble = Math.Min(literals.Length, 15);
    var matchNibble = match == 0 ? 0 : Math.Min(match - _MIN_MATCH, 15);
    output.Add((byte)((literalNibble << 4) | matchNibble));
    if (literals.Length >= 15)
      _Length(output, literals.Length - 15);
    foreach (var value in literals)
      output.Add(value);
    if (match == 0)
      return;
    output.Add((byte)distance);
    output.Add((byte)(distance >> 8));
    if (match - _MIN_MATCH >= 15)
      _Length(output, match - _MIN_MATCH - 15);
  }

  private static void _Length(List<byte> output, int remaining) {
    while (remaining >= 255) {
      output.Add(255);
      remaining -= 255;
    }
    output.Add((byte)remaining);
  }
}
