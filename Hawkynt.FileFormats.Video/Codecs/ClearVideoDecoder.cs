using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using FileFormat.Codecs.ClearVideo;
using FileFormat.Codecs.Mpeg;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>Decodes Iterated Systems ClearVideo intra pictures and predictive tile trees to planar YUV 4:2:0.</summary>
/// <remarks>Converted from FFmpeg's LGPL ClearVideo decoder by Konstantin Shishkov; see the notice beside the codebooks.</remarks>
public sealed class ClearVideoDecoder : IVideoCodecDecoder<ClearVideoDecoder> {

  private static readonly CodecTag _Ucod = CodecTag.FromCharacters("UCOD");
  private static readonly CodecTag _Clv1 = CodecTag.FromCharacters("CLV1");
  private static readonly Dictionary<int, int>?[] _Flags = [
    ClearVideoTables.Flags0, ClearVideoTables.Flags1, ClearVideoTables.Flags2, null,
    ClearVideoTables.Flags4, ClearVideoTables.Flags5, null, ClearVideoTables.Flags7, ClearVideoTables.Flags8, null,
  ];
  private static readonly Dictionary<int, int>?[] _Motion = [
    ClearVideoTables.Motion0, ClearVideoTables.Motion1, ClearVideoTables.Motion2, ClearVideoTables.Motion3,
    null, ClearVideoTables.Motion5, ClearVideoTables.Motion6, null, ClearVideoTables.Motion8, ClearVideoTables.Motion9,
  ];
  private static readonly Dictionary<int, int>?[] _Bias = [
    null, ClearVideoTables.Bias1, ClearVideoTables.Bias2, ClearVideoTables.Bias3,
    null, ClearVideoTables.Bias5, ClearVideoTables.Bias6, null, ClearVideoTables.Bias8, ClearVideoTables.Bias9,
  ];

  private readonly int _width;
  private readonly int _height;
  private readonly int _stride;
  private readonly int _paddedHeight;
  private readonly int _tileSize;
  private readonly bool _clv1;
  private byte[][]? _previous;

  private ClearVideoDecoder(MediaStreamInfo stream, int tileSize) {
    this._width = stream.Width;
    this._height = stream.Height;
    this._tileSize = tileSize;
    this._clv1 = stream.Codec.EqualsIgnoringCase(_Clv1);
    var alignment = Math.Max(16, tileSize);
    this._stride = (stream.Width + alignment - 1) & -alignment;
    this._paddedHeight = (stream.Height + alignment - 1) & -alignment;
  }

  /// <summary>The registered codec name.</summary>
  public static string CodecName => "Iterated Systems ClearVideo";

  /// <summary>Recognises the AVI and QuickTime tags and the textual codec identifier.</summary>
  public static bool Accepts(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    return stream.Kind == MediaStreamKind.Video && (stream.Codec.EqualsIgnoringCase(_Ucod)
      || stream.Codec.EqualsIgnoringCase(_Clv1) || string.Equals(stream.CodecId, "clearvideo", StringComparison.OrdinalIgnoreCase));
  }

  /// <summary>Reads the tile geometry from the codec-private header.</summary>
  public static ClearVideoDecoder Create(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    if (stream.Width <= 0 || stream.Height <= 0 || stream.Width > 16384 || stream.Height > 16384
        || (long)stream.Width * stream.Height > 64L * 1024 * 1024)
      throw new InvalidDataException("ClearVideo picture dimensions are outside the supported allocation bounds.");
    if ((stream.Width & 1) != 0 || (stream.Height & 1) != 0)
      throw new NotSupportedException("ClearVideo odd-sized 4:2:0 pictures are not supported.");

    var extra = stream.CodecPrivateData.Span;
    // AVI supplies the entire BITMAPINFOHEADER; MOV supplies the entire visual sample entry.
    // biSize is 40 or, as Iterated's own encoder writes it, the whole header's length.
    var bitmapHeader = extra.Length >= 4 && BinaryPrimitives.ReadUInt32LittleEndian(extra) is var size
      && (size == 40 || size == extra.Length);
    uint tile = 16;
    if (extra.Length == 110)
      tile = BinaryPrimitives.ReadUInt32LittleEndian(extra[94..]);
    else if (extra.Length == 150)
      tile = bitmapHeader
        ? BinaryPrimitives.ReadUInt32LittleEndian(extra[134..])
        : BinaryPrimitives.ReadUInt32BigEndian(extra[134..]);
    else if (extra.Length > 86 && !bitmapHeader)
      // A QuickTime sample entry with other nested atoms: FFmpeg exposes no extradata for it and
      // decodes with the default tile size, as CLV1_tony.mov from samples.mplayerhq.hu shows.
      tile = 16;
    else if (extra.Length != 0 && extra.Length != 40 && extra.Length != 86)
      throw new InvalidDataException("Unsupported ClearVideo codec-private header length.");

    if (!_ValidTile(tile))
      throw new InvalidDataException("ClearVideo tile size must be a power of two between 2 and 256.");
    return new(stream, (int)tile);
  }

  private static bool _ValidTile(uint size) => size is >= 2 and <= 256 && (size & (size - 1)) == 0;

  /// <summary>Decodes one picture; empty and no-picture packets leave the reference intact.</summary>
  public bool TryDecode(CodedPacket packet, out RawImage frame) {
    frame = null!;
    var data = packet.Data.Span;
    if (data.IsEmpty)
      return false;
    if (this._clv1) {
      var skip = 1 + (data[0] + 1) * 8;
      if (skip >= data.Length)
        throw new InvalidDataException("Truncated CLV1 packet prefix.");
      data = data[skip..];
    }

    var type = data[0];
    if ((type & 0x7f) == 0x30)
      return false;
    var intra = (type & 2) != 0;
    if (intra && data.Length < 6)
      throw new InvalidDataException("Truncated ClearVideo intra header.");
    if (!intra && this._previous == null)
      throw new InvalidDataException("ClearVideo predictive picture has no reference.");

    var unit = intra ? 16 : this._tileSize;
    var units = (long)((this._width + unit - 1) / unit) * ((this._height + unit - 1) / unit);
    if ((long)(data.Length - (intra ? 6 : 1)) * 8 < units * (intra ? 12 : 1))
      throw new InvalidDataException("ClearVideo packet is too short for its picture geometry.");

    var pixels = this._stride * this._paddedHeight;
    byte[][] planes = [new byte[pixels], new byte[pixels / 4], new byte[pixels / 4]];
    foreach (var plane in planes)
      Array.Fill(plane, (byte)128);

    if (intra) {
      var bits = new Bits(data[6..]);
      this._Intra(ref bits, planes, data[5]);
    } else {
      var bits = new Bits(data[1..]);
      this._Inter(ref bits, planes, this._previous!);
    }

    // Only the visible area survives as a reference; padding is neutral.
    var packed = new byte[this._width * this._height * 3 / 2];
    var offset = 0;
    for (var p = 0; p < 3; ++p) {
      var shift = p == 0 ? 0 : 1;
      var width = this._width >> shift;
      var height = this._height >> shift;
      var stride = this._stride >> shift;
      for (var y = 0; y < height; ++y) {
        planes[p].AsSpan(y * stride, width).CopyTo(packed.AsSpan(offset));
        offset += width;
        planes[p].AsSpan(y * stride + width, stride - width).Fill(128);
      }
      planes[p].AsSpan(height * stride).Fill(128);
    }

    this._previous = planes;
    frame = new() { Width = this._width, Height = this._height, Format = PixelFormat.Yuv420P8, PixelData = packed };
    return true;
  }

  private void _Intra(ref Bits bits, byte[][] planes, int quant) {
    Span<int> top = stackalloc int[3];
    Span<int> left = stackalloc int[4];
    top.Fill(32);
    left.Fill(32);
    Span<short> block = stackalloc short[64];
    for (var y = 0; y < (this._height + 15) / 16; ++y)
      for (var x = 0; x < (this._width + 15) / 16; ++x) {
        var flags = bits.Read(6);
        for (var i = 0; i < 6; ++i) {
          _ReadBlock(ref bits, block, (flags & (32 >> i)) != 0, quant);
          var p = i < 4 ? 0 : i - 3;
          var predictor = i < 4 ? i / 2 : i - 2;
          var fromTop = x == 0 && (i >= 4 || (i & 1) == 0);
          var dc = unchecked((short)(block[0] + (fromTop ? top[p] : left[predictor])));
          if (fromTop)
            top[p] = dc;
          left[predictor] = dc;
          block[0] = unchecked((short)(dc * 32));
          _Transform(block);
          var stride = this._stride >> (p == 0 ? 0 : 1);
          var bx = i < 4 ? x * 16 + (i & 1) * 8 : x * 8;
          var by = i < 4 ? y * 16 + (i >> 1) * 8 : y * 8;
          for (var row = 0; row < 8; ++row)
            for (var col = 0; col < 8; ++col)
              planes[p][(by + row) * stride + bx + col] = (byte)Math.Clamp((int)block[row * 8 + col], 0, 255);
        }
      }
  }

  private static void _ReadBlock(ref Bits bits, scoped Span<short> block, bool hasAc, int quant) {
    block.Clear();
    block[0] = (short)bits.Vlc(ClearVideoTables.Dc);
    if (!hasAc)
      return;
    var index = 1;
    while (index < 64) {
      var symbol = bits.Vlc(ClearVideoTables.Ac);
      int last, run, value;
      if (symbol == 0x1bff) {
        last = bits.Read(1);
        run = bits.Read(6);
        value = bits.Signed(8);
      } else {
        last = symbol >> 12;
        run = (symbol >> 4) & 255;
        value = symbol & 15;
        if (bits.Read(1) != 0)
          value = -value;
      }
      index += run;
      if (index >= 64)
        throw new InvalidDataException("ClearVideo AC run exceeds its block.");
      if (value != 0) {
        var magnitude = quant * (2 * Math.Abs(value) + 1) - (1 - (quant & 1));
        value = value < 0 ? -magnitude : magnitude;
      }
      block[MpegQuantisation.ZigZagScan[index++]] = unchecked((short)value);
      if (last != 0)
        return;
    }
    throw new InvalidDataException("ClearVideo AC block has no final coefficient.");
  }

  // The reference integer inverse transform rounds and narrows after each pass.
  private static void _Transform(Span<short> block) {
    for (var i = 0; i < 8; ++i)
      _Pass(block[(i * 8)..], 1, false);
    for (var i = 0; i < 8; ++i)
      _Pass(block[i..], 8, true);
  }

  private static void _Pass(Span<short> b, int s, bool column) {
    int Op(int value) => column ? (value + 4) >> 3 : value;
    var bias = column ? 8192 : 128;
    var shift = column ? 14 : 8;
    var dshift = column ? 8 : 11;
    var t0 = Op(2841 * b[s] + 565 * b[7 * s]);
    var t1 = Op(565 * b[s] - 2841 * b[7 * s]);
    var t2 = Op(1609 * b[5 * s] + 2408 * b[3 * s]);
    var t3 = Op(2408 * b[5 * s] - 1609 * b[3 * s]);
    var t4 = Op(1108 * b[2 * s] - 2676 * b[6 * s]);
    var t5 = Op(2676 * b[2 * s] + 1108 * b[6 * s]);
    var t6 = ((b[0] + b[4 * s]) << dshift) + bias;
    var t7 = ((b[0] - b[4 * s]) << dshift) + bias;
    var t8 = t0 + t2;
    var t9 = t0 - t2;
    var a = unchecked(181 * (t9 + t1 - t3) + 128) >> 8;
    var c = unchecked(181 * (t9 - t1 + t3) + 128) >> 8;
    var d = t1 + t3;
    b[0] = unchecked((short)((t6 + t5 + t8) >> shift));
    b[s] = unchecked((short)((t7 + t4 + a) >> shift));
    b[2 * s] = unchecked((short)((t7 - t4 + c) >> shift));
    b[3 * s] = unchecked((short)((t6 - t5 + d) >> shift));
    b[4 * s] = unchecked((short)((t6 - t5 - d) >> shift));
    b[5 * s] = unchecked((short)((t7 - t4 - c) >> shift));
    b[6 * s] = unchecked((short)((t7 + t4 - a) >> shift));
    b[7 * s] = unchecked((short)((t6 + t5 - t8) >> shift));
  }

  private readonly record struct Motion(int X, int Y) {
    public Motion Add(Motion other) => new(X + other.X, Y + other.Y);
    public Motion Half() => new(X / 2, Y / 2);
  }

  private void _Inter(ref Bits bits, byte[][] dst, byte[][] src) {
    var columns = (this._width + this._tileSize - 1) / this._tileSize;
    var rows = (this._height + this._tileSize - 1) / this._tileSize;
    var top = new Motion[columns];
    var current = new Motion[columns];
    for (var y = 0; y < rows; ++y) {
      for (var x = 0; x < columns; ++x) {
        var predicted = y == 0 ? (x == 0 ? default : current[x - 1])
          : x == 0 || x == columns - 1 ? top[x]
          : new Motion(_Median(current[x - 1].X, top[x].X, top[x + 1].X),
            _Median(current[x - 1].Y, top[x].Y, top[x + 1].Y));
        predicted = new(Math.Clamp(predicted.X, -x * this._tileSize, (columns - x - 1) * this._tileSize),
          Math.Clamp(predicted.Y, -y * this._tileSize, (rows - y - 1) * this._tileSize));
        var px = x * this._tileSize;
        var py = y * this._tileSize;
        if (bits.Read(1) != 0) {
          current[x] = predicted;
          for (var p = 0; p < 3; ++p) {
            var shift = p == 0 ? 0 : 1;
            this._Copy(dst, src, p, px >> shift, py >> shift, this._tileSize >> shift,
              p == 0 ? predicted : predicted.Half(), 0);
          }
        } else {
          current[x] = this._Tile(ref bits, dst, src, 0, 0, px, py, this._tileSize, predicted);
          var chroma = current[x].Half();
          this._Tile(ref bits, dst, src, 1, 4, px / 2, py / 2, this._tileSize / 2, chroma);
          this._Tile(ref bits, dst, src, 2, 7, px / 2, py / 2, this._tileSize / 2, chroma);
        }
      }
      (top, current) = (current, top);
    }
  }

  private static int _Median(int a, int b, int c) => a + b + c - Math.Min(a, Math.Min(b, c)) - Math.Max(a, Math.Max(b, c));

  private Motion _Tile(ref Bits bits, byte[][] dst, byte[][] src, int plane, int level, int x, int y, int size, Motion root) {
    var flags = _Flags[level] is { } flagTable ? bits.Vlc(flagTable) : 0;
    var mv = root;
    if (_Motion[level] is { } motionTable) {
      var symbol = bits.Vlc(motionTable);
      var diff = symbol == 0x13 ? new Motion(bits.Signed(8), bits.Signed(8))
        : new Motion(unchecked((sbyte)symbol), unchecked((sbyte)(symbol >> 8)));
      mv = root.Add(diff);
    }
    var bias = 0;
    if (_Bias[level] is { } biasTable) {
      var symbol = bits.Vlc(biasTable);
      bias = symbol == 1 ? bits.Signed(16) : unchecked((short)symbol);
    }

    if (flags == 0)
      this._Copy(dst, src, plane, x, y, size, mv, bias);
    else {
      if (size < 2)
        throw new InvalidDataException("ClearVideo tile subdivides below one sample.");
      var half = size / 2;
      for (var i = 0; i < 4; ++i) {
        var bx = x + ((i & 2) == 0 ? 0 : half);
        var by = y + ((i & 1) == 0 ? 0 : half);
        if ((flags & (1 << i)) != 0)
          this._Tile(ref bits, dst, src, plane, level + 1, bx, by, half, root);
        else
          this._Copy(dst, src, plane, bx, by, half, mv, bias);
      }
    }
    return mv;
  }

  private void _Copy(byte[][] dst, byte[][] src, int plane, int x, int y, int size, Motion motion, int bias) {
    var shift = plane == 0 ? 0 : 1;
    var stride = this._stride >> shift;
    var width = ((this._width + this._tileSize - 1) / this._tileSize * this._tileSize) >> shift;
    var height = ((this._height + this._tileSize - 1) / this._tileSize * this._tileSize) >> shift;
    var sx = x + motion.X;
    var sy = y + motion.Y;
    if (sx < 0 || sy < 0 || sx + size > width || sy + size > height || x + size > width || y + size > height)
      throw new InvalidDataException("ClearVideo motion vector is outside its reference picture.");
    for (var row = 0; row < size; ++row) {
      var source = src[plane].AsSpan((sy + row) * stride + sx, size);
      var target = dst[plane].AsSpan((y + row) * stride + x, size);
      if (bias == 0)
        source.CopyTo(target);
      else
        for (var col = 0; col < size; ++col)
          target[col] = (byte)Math.Clamp(source[col] + bias, 0, 255);
    }
  }

  private ref struct Bits {
    private readonly ReadOnlySpan<byte> _data;
    private long _position;

    public Bits(ReadOnlySpan<byte> data) {
      this._data = data;
      this._position = 0;
    }

    public int Read(int count) {
      if ((long)this._position + count > (long)this._data.Length * 8)
        throw new InvalidDataException("Truncated ClearVideo entropy data.");
      var value = 0;
      for (var i = 0; i < count; ++i, ++this._position)
        value = (value << 1) | ((this._data[(int)(this._position >> 3)] >> (7 - (int)(this._position & 7))) & 1);
      return value;
    }

    public int Signed(int count) {
      var value = this.Read(count);
      var sign = 1 << (count - 1);
      return (value ^ sign) - sign;
    }

    public int Vlc(Dictionary<int, int> table) {
      var code = 1;
      for (var length = 1; length <= 22; ++length) {
        code = (code << 1) | this.Read(1);
        if (table.TryGetValue(code, out var value))
          return value;
      }
      throw new InvalidDataException("Invalid ClearVideo VLC.");
    }
  }
}
