using System;
using System.IO;
using FileFormat.Core;
using static FileFormat.Codecs.MotionPixelsCoding;

namespace FileFormat.Codecs;

/// <summary>Decodes native Motion Pixels RGB555 packets and the Video for Windows fill-only subset.</summary>
/// <remarks>Rectangle maps, frame-local Huffman codes and adaptive vertical/horizontal prediction.
/// Adapted from FFmpeg motionpixels.c, copyright (c) 2008 Gregory Montoir, LGPL-2.1-or-later.</remarks>
public sealed class MotionPixelsVideoDecoder : IVideoCodecDecoder<MotionPixelsVideoDecoder> {
  private static readonly CodecTag _Mvi1 = CodecTag.FromCharacters("MVI1");
  private static readonly CodecTag _Mvi2 = CodecTag.FromCharacters("MVI2");
  private readonly int _width;
  private readonly int _height;
  private readonly byte _version;
  private readonly byte _flags;
  private readonly bool _avi;
  private readonly bool _bottomUp;
  private ushort[] _canvas;

  public static string CodecName => "Motion Pixels Video";
  internal static bool IsTag(CodecTag tag) => tag.EqualsIgnoringCase(_Mvi1) || tag.EqualsIgnoringCase(_Mvi2);

  public static bool Accepts(MediaStreamInfo stream)
    => stream.Kind == MediaStreamKind.Video && (IsTag(stream.Codec) || IsTag(stream.Handler)
      || string.Equals(stream.CodecId, "motionpixels", StringComparison.OrdinalIgnoreCase));

  public static MotionPixelsVideoDecoder Create(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    ValidateSize(stream.Width, stream.Height);
    var data = stream.CodecPrivateData.Span;
    if (data.Length >= 40) {
      var compression = System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(data[16..]);
      if (!IsAviCompression(compression))
        throw new NotSupportedException("Motion Pixels AVI requires the flags-plus-i1/i2 compression field.");
      var tag = IsTag(stream.Handler) ? stream.Handler : stream.Codec;
      if (IsTag(tag) && ((compression >> 16) == 0x3169) != tag.EqualsIgnoringCase(_Mvi1))
        throw new InvalidDataException("Motion Pixels AVI handler and compression suffix disagree.");
      var flags = (ushort)compression;
      if ((flags & 0xDFF0) != 0 || (flags & 15) > 4)
        throw new NotSupportedException($"Motion Pixels AVI flags 0x{flags:X4}: golden-frame, cropping, low-resolution, dynamic/smooth delta, alternative output, trial watermark and single-field modes are not supported.");
      return new(stream.Width, stream.Height, 0, 0, true, (flags & 0x2000) == 0);
    }
    if (data.Length != 2)
      throw new InvalidDataException("Native Motion Pixels requires exactly two codec configuration bytes.");
    return new(stream.Width, stream.Height, data[0], data[1], false, false);
  }

  private MotionPixelsVideoDecoder(int width, int height, byte version, byte flags, bool avi, bool bottomUp) {
    this._width = width;
    this._height = height;
    this._version = version;
    this._flags = flags;
    this._avi = avi;
    this._bottomUp = bottomUp;
    this._canvas = new ushort[width * height];
  }

  public bool TryDecode(CodedPacket packet, out RawImage frame) {
    if (!packet.Data.IsEmpty) {
      var next = (ushort[])this._canvas.Clone();
      this._Decode(packet.Data.Span, next);
      this._canvas = next;
    }

    var rgb = new byte[this._canvas.Length * 3];
    for (var i = 0; i < this._canvas.Length; ++i) {
      var source = this._bottomUp ? (this._height - 1 - i / this._width) * this._width + i % this._width : i;
      var c = this._canvas[source];
      rgb[i * 3] = Expand((c >> 10) & 31);
      rgb[i * 3 + 1] = Expand((c >> 5) & 31);
      rgb[i * 3 + 2] = Expand(c & 31);
    }

    frame = new() { Width = this._width, Height = this._height, Format = PixelFormat.Rgb24, PixelData = rgb };
    return true;
  }

  private void _Decode(ReadOnlySpan<byte> data, ushort[] canvas) {
    var reader = new Reader(data);
    var map = new byte[canvas.Length];
    if (this._avi) {
      var intra = reader.Read(1) != 0;
      if (intra)
        Array.Clear(canvas);
      else
        this._ReadMap(ref reader, map, canvas, false);
    } else if ((this._flags & 2) != 0)
      this._ReadMap(ref reader, map, canvas, false);
    this._ReadMap(ref reader, map, canvas, true);

    var count = reader.Read(4);
    if (count == 0)
      return;
    if (this._avi)
      throw new NotSupportedException("Motion Pixels Video for Windows Huffman delta coding is not implemented; only fill-only pictures are supported.");
    if (map[0] == 0) {
      canvas[0] = (ushort)reader.Read(15);
      map[0] = 1;
    }

    var symbols = new int[count];
    var lengths = new int[count];
    var max = count == 1 ? 0 : reader.Read(4);
    for (var i = 0; i < count; ++i)
      symbols[i] = reader.Read(4);
    if (count > 1) {
      var index = 0;
      _ReadLengths(ref reader, lengths, ref index, 0, max);
      if (index != count)
        throw new InvalidDataException("Motion Pixels Huffman leaf count disagrees with its header.");
    }

    var size = reader.Read(18);
    if (this._version != 5)
      size += reader.Read(18);
    if (size == 0)
      return;

    var codes = new int[count];
    var canonical = 0;
    for (var i = count - 1; i >= 0; --i) {
      codes[i] = canonical >> (max - lengths[i]);
      canonical += 1 << (max - lengths[i]);
    }
    if (canonical != 1 << max)
      throw new InvalidDataException("Incomplete Motion Pixels Huffman tree.");

    var vertical = new Yuv[this._height];
    var horizontal = new Yuv[((this._width + 3) / 4) * ((this._height + 3) / 4)];
    var p = default(Yuv);
    var sy = 1;
    var sv = 1;
    var su = 1;
    for (var y = 0; y < this._height; ++y) {
      var offset = y * this._width;
      if (map[offset] != 0) {
        sy = sv = su = 1;
        p = Inverse[canvas[offset]];
      } else {
        p.Y = Gradient(p.Y, _Symbol(ref reader, symbols, lengths, codes, max), ref sy, 0, 31);
        if ((y & 3) == 0) {
          p.V = Gradient(p.V, _Symbol(ref reader, symbols, lengths, codes, max), ref sv, -32, 31);
          p.U = Gradient(p.U, _Symbol(ref reader, symbols, lengths, codes, max), ref su, -32, 31);
        }
        vertical[y] = p;
        canvas[offset] = (ushort)Pack(p);
      }
    }

    for (var parity = 0; parity < 2; ++parity)
      for (var y = parity; y < this._height; y += 2) {
        var offset = y * this._width;
        p = vertical[y];
        var x = 0;
        if (map[offset] == 0) {
          sy = sv = su = 1;
          ++x;
        }
        while (x < this._width) {
          var run = map[offset + x];
          if (run != 0) {
            if ((y & 3) == 0) {
              var complete = true;
              for (var dy = 1; dy <= 3; ++dy)
                if (y + dy >= this._height || map[offset + x + dy * this._width] < run)
                  complete = false;
              if (!complete)
                for (var i = (x + 3) & ~3; i < x + run; i += 4)
                  horizontal[((y / 4) * this._width + i) / 4] = Inverse[canvas[offset + i]];
            }
            x += run;
            sy = sv = su = 1;
            p = Inverse[canvas[offset + x - 1]];
            continue;
          }
          p.Y = Gradient(p.Y, _Symbol(ref reader, symbols, lengths, codes, max), ref sy, 0, 31);
          if ((x & 3) == 0) {
            var index = ((y / 4) * this._width + x) / 4;
            if ((y & 3) == 0) {
              p.V = Gradient(p.V, _Symbol(ref reader, symbols, lengths, codes, max), ref sv, -32, 31);
              p.U = Gradient(p.U, _Symbol(ref reader, symbols, lengths, codes, max), ref su, -32, 31);
              horizontal[index] = p;
            } else {
              p.V = horizontal[index].V;
              p.U = horizontal[index].U;
            }
          }
          canvas[offset + x++] = (ushort)Pack(p);
        }
      }
  }

  private void _ReadMap(ref Reader reader, byte[] map, ushort[] canvas, bool fill) {
    var large = reader.Read(12);
    var small = reader.Read(12);
    for (var i = 0; i < large + small; ++i) {
      var bits = i < large ? 8 : 4;
      var offset = reader.Read(OffsetBits(this._width, this._height, this._avi));
      var w = reader.Read(bits) + 1;
      var h = reader.Read(bits) + 1;
      var color = fill ? reader.Read(15) : 0;
      if (offset >= canvas.Length)
        continue;
      w = Math.Min(w, this._width - offset % this._width);
      h = Math.Min(h, this._height - offset / this._width);
      for (var row = 0; row < h; ++row, offset += this._width) {
        map[offset] = unchecked((byte)w); // the reference map stores eight-bit run lengths
        if (fill)
          canvas.AsSpan(offset, w).Fill((ushort)color);
      }
    }
  }

  private static void _ReadLengths(ref Reader reader, int[] lengths, ref int index, int depth, int max) {
    while (reader.Read(1) != 0) {
      if (++depth > max)
        throw new InvalidDataException("Motion Pixels Huffman tree exceeds its maximum depth.");
      _ReadLengths(ref reader, lengths, ref index, depth, max);
    }
    if (index >= lengths.Length)
      throw new InvalidDataException("Too many Motion Pixels Huffman leaves.");
    lengths[index++] = depth;
  }

  private static int _Symbol(ref Reader reader, int[] symbols, int[] lengths, int[] codes, int max) {
    if (symbols.Length == 1)
      return symbols[0];
    var code = 0;
    for (var depth = 1; depth <= max; ++depth) {
      code = (code << 1) | reader.Read(1);
      for (var i = 0; i < symbols.Length; ++i)
        if (lengths[i] == depth && codes[i] == code)
          return symbols[i];
    }
    throw new InvalidDataException("Invalid Motion Pixels Huffman code.");
  }
}
