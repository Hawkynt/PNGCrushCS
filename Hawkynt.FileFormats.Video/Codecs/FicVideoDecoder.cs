using System;
using System.Buffers.Binary;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>Decodes Mirillis FIC (FICV), including predicted blocks and the optional cursor sprite.</summary>
/// <remarks>Packet layout and integer transform adapted from FFmpeg's LGPL-2.1-or-later fic.c;
/// see THIRD-PARTY-NOTICE.FFmpeg.Fic.txt and Fic/FORMAT.md. Output is planar YUV 4:2:0.</remarks>
public sealed class FicVideoDecoder : IVideoCodecDecoder<FicVideoDecoder> {

  private static readonly CodecTag _Tag = CodecTag.FromCharacters("FICV");
  private static ReadOnlySpan<byte> _High => [
    1,2,2,2,3,3,3,4, 2,2,2,3,3,3,4,4, 2,2,3,3,3,4,4,4, 2,2,3,3,3,4,4,5,
    2,3,3,3,4,4,5,6, 3,3,3,4,4,5,6,7, 3,3,3,4,4,5,7,7, 3,3,4,4,5,7,7,7,
  ];
  private static ReadOnlySpan<byte> _Low => [
    1,5,6,7,8,9,9,11, 5,5,7,8,9,9,11,12, 6,7,8,9,9,11,11,12, 7,7,8,9,9,11,12,13,
    7,8,9,9,10,11,13,16, 8,9,9,10,11,13,16,19, 8,9,9,11,12,15,18,23, 9,9,11,12,15,18,23,27,
  ];
  private static ReadOnlySpan<byte> _Scan => [
    0,1,8,16,9,2,3,10,17,24,32,25,18,11,4,5,
    12,19,26,33,40,48,41,34,27,20,13,6,7,14,21,28,
    35,42,49,56,57,50,43,36,29,22,15,23,30,37,44,51,
    58,59,52,45,38,31,39,46,53,60,61,54,47,55,62,63,
  ];

  private readonly int _width;
  private readonly int _height;
  private readonly int _stride;
  private readonly int _paddedHeight;
  private readonly bool _skipCursor;
  private byte[]? _reference;
  private byte[]? _displayed;

  private FicVideoDecoder(int width, int height, bool skipCursor) {
    this._width = width;
    this._height = height;
    this._stride = (width + 15) & ~15;
    this._paddedHeight = (height + 15) & ~15;
    this._skipCursor = skipCursor;
  }

  public static string CodecName => "Mirillis FIC";

  public static bool Accepts(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    return stream.Kind == MediaStreamKind.Video &&
      (stream.Codec.EqualsIgnoringCase(_Tag) || string.Equals(stream.CodecId, "fic", StringComparison.OrdinalIgnoreCase));
  }

  public static FicVideoDecoder Create(MediaStreamInfo stream) => Create(stream, false);

  /// <summary>Creates a decoder, optionally suppressing the cursor overlay.</summary>
  public static FicVideoDecoder Create(MediaStreamInfo stream, bool skipCursor) {
    ArgumentNullException.ThrowIfNull(stream);
    if (stream.Width <= 0 || stream.Height <= 0 || stream.Width > 16384 || stream.Height > 16384 ||
        (((long)stream.Width + 15) & ~15L) * (((long)stream.Height + 15) & ~15L) > 67108864)
      throw new InvalidDataException("FIC dimensions are invalid or exceed the supported allocation limit.");

    return new(stream.Width, stream.Height, skipCursor);
  }

  public bool TryDecode(CodedPacket packet, out RawImage frame) {
    var data = packet.Data.Span;
    if (data.IsEmpty || (data.Length >= 31 && data[17] != 0)) {
      if (!data.IsEmpty)
        _CheckHeader(data);
      var previous = this._displayed ?? throw new InvalidDataException("FIC repeat has no previous picture.");
      frame = this._Image((byte[])previous.Clone());
      return true;
    }

    _CheckHeader(data);
    var slices = data[13];
    var cursorLength = (data[24] << 16) | (data[25] << 8) | data[26];
    var table = 27 + cursorLength;
    var start = table + 4 * slices;
    if (slices == 0 || start > data.Length || slices > this._paddedHeight / 16)
      throw new InvalidDataException("Invalid FIC slice table or geometry.");

    var sliceHeight = this._paddedHeight / 16 / slices * 16;
    var luma = this._stride * this._paddedHeight;
    var canvas = this._reference is { } reference ? (byte[])reference.Clone() : new byte[luma + luma / 2];
    var matrix = data[23] != 0 ? _High : _Low;
    var payload = data[start..];
    for (var slice = 0; slice < slices; ++slice) {
      var offset = BinaryPrimitives.ReadUInt32BigEndian(data.Slice(table + 4 * slice, 4));
      var end = slice + 1 == slices ? (uint)payload.Length :
        BinaryPrimitives.ReadUInt32BigEndian(data.Slice(table + 4 * (slice + 1), 4));
      if (offset >= end || end > (uint)payload.Length)
        throw new InvalidDataException("Invalid FIC slice offset or length.");

      var y = slice * sliceHeight;
      var height = slice + 1 == slices ? this._paddedHeight - y : sliceHeight;
      this._DecodeSlice(payload.Slice((int)offset, (int)(end - offset)), canvas, y, height, matrix);
    }

    var displayed = this._Crop(canvas);
    if (!this._skipCursor && cursorLength >= 4128)
      this._DrawCursor(data, displayed);

    this._reference = canvas;
    this._displayed = displayed;
    frame = this._Image((byte[])displayed.Clone());
    return true;
  }

  private static void _CheckHeader(ReadOnlySpan<byte> data) {
    if (data.Length < 31 || !data[..7].SequenceEqual(new byte[] { 0, 0, 1, 70, 73, 67, 86 }))
      throw new InvalidDataException("Invalid or truncated FIC header.");
  }

  private void _DecodeSlice(ReadOnlySpan<byte> data, byte[] canvas, int yOffset, int height, ReadOnlySpan<byte> matrix) {
    var bits = new _Bits(data);
    Span<short> block = stackalloc short[64];
    var luma = this._stride * this._paddedHeight;
    for (var p = 0; p < 3; ++p) {
      var shift = p == 0 ? 0 : 1;
      var stride = this._stride >> shift;
      var plane = p == 0 ? 0 : luma + (p - 1) * (luma / 4);
      for (var y = yOffset >> shift; y < (yOffset + height) >> shift; y += 8)
        for (var x = 0; x < stride; x += 8) {
          if (bits.Read(1) != 0) {
            if (this._reference is null)
              throw new InvalidDataException("FIC skipped block has no previous picture.");
            continue;
          }

          var count = bits.Read(7);
          if (count > 64)
            throw new InvalidDataException("FIC block coefficient count exceeds 64.");

          block.Clear();
          for (var i = 0; i < count; ++i) {
            var coefficient = bits.SignedGolomb();
            var index = _Scan[i];
            block[index] = unchecked((short)(coefficient * matrix[index]));
          }

          for (var i = 0; i < 8; ++i)
            _Transform(block[i..], 8, 13, i == 0 ? (1 << 12) + (1 << 17) : 1 << 12);
          for (var i = 0; i < 8; ++i)
            _Transform(block[(i * 8)..], 1, 20, 0);
          for (var row = 0; row < 8; ++row)
            for (var col = 0; col < 8; ++col)
              canvas[plane + (y + row) * stride + x + col] = (byte)Math.Clamp((int)block[row * 8 + col], 0, 255);
        }
    }
  }

  // The reference uses modulo-2^32 arithmetic followed by signed arithmetic shifts.
  private static void _Transform(Span<short> b, int step, int shift, int round) {
    unchecked {
      var t0 = 27246 * b[3 * step] + 18405 * b[5 * step];
      var t1 = 27246 * b[5 * step] - 18405 * b[3 * step];
      var t2 = 6393 * b[7 * step] + 32139 * b[step];
      var t3 = 6393 * b[step] - 32139 * b[7 * step];
      var t4 = 5793 * ((t2 + t0 + 0x800) >> 12);
      var t5 = 5793 * ((t3 + t1 + 0x800) >> 12);
      var t6 = t2 - t0;
      var t7 = t3 - t1;
      var t8 = 17734 * b[2 * step] - 42813 * b[6 * step];
      var t9 = 17734 * b[6 * step] + 42814 * b[2 * step];
      var a = (b[0] - b[4 * step]) * 32768 + round;
      var c = (b[0] + b[4 * step]) * 32768 + round;
      b[0] = (short)((t4 + t9 + c) >> shift);
      b[step] = (short)((t6 + t7 + t8 + a) >> shift);
      b[2 * step] = (short)((t6 - t7 - t8 + a) >> shift);
      b[3 * step] = (short)((t5 - t9 + c) >> shift);
      b[4 * step] = (short)((-t5 - t9 + c) >> shift);
      b[5 * step] = (short)((-(t6 - t7) - t8 + a) >> shift);
      b[6 * step] = (short)((-(t6 + t7) + t8 + a) >> shift);
      b[7 * step] = (short)((-t4 + t9 + c) >> shift);
    }
  }

  private byte[] _Crop(byte[] canvas) {
    var cw = (this._width + 1) / 2;
    var ch = (this._height + 1) / 2;
    var luma = this._width * this._height;
    var padded = this._stride * this._paddedHeight;
    var result = new byte[luma + 2 * cw * ch];
    for (var y = 0; y < this._height; ++y)
      canvas.AsSpan(y * this._stride, this._width).CopyTo(result.AsSpan(y * this._width));
    for (var p = 0; p < 2; ++p)
      for (var y = 0; y < ch; ++y)
        canvas.AsSpan(padded + p * padded / 4 + y * (this._stride / 2), cw)
          .CopyTo(result.AsSpan(luma + p * cw * ch + y * cw));
    return result;
  }

  private void _DrawCursor(ReadOnlySpan<byte> packet, byte[] image) {
    var x = BinaryPrimitives.ReadUInt16LittleEndian(packet[33..]);
    var y = BinaryPrimitives.ReadUInt16LittleEndian(packet[35..]);
    if (BinaryPrimitives.ReadUInt16LittleEndian(packet[37..]) != 32 ||
        BinaryPrimitives.ReadUInt16LittleEndian(packet[39..]) != 32 ||
        x >= this._width || y >= this._height)
      return;

    var sprite = packet.Slice(59, 4096);
    Span<byte> planes = stackalloc byte[4096];
    for (var i = 0; i < 1024; ++i) {
      var b = sprite[4 * i];
      var g = sprite[4 * i + 1];
      var r = sprite[4 * i + 2];
      planes[i] = (byte)((25 * b + 129 * g + 66 * r) / 255 + 16);
      planes[1024 + i] = (byte)((-38 * b + 112 * g - 74 * r) / 255 + 128);
      planes[2048 + i] = (byte)((-18 * b + 112 * g - 94 * r) / 255 + 128);
      planes[3072 + i] = sprite[4 * i + 3];
    }

    var width = Math.Min(32, this._width - x);
    var height = Math.Min(32, this._height - y) & ~1;
    var cw = (this._width + 1) / 2;
    var ch = (this._height + 1) / 2;
    for (var row = 0; row < height; ++row)
      for (var col = 0; col < width; ++col) {
        var i = row * 32 + col;
        _Blend(ref image[(y + row) * this._width + x + col], planes[i], planes[3072 + i]);
      }

    for (var row = 0; row < height / 2; ++row)
      for (var col = 0; col < width / 2 && x / 2 + col + 1 < cw; ++col) {
        var i = row * 64 + col * 2;
        var alpha = _Average(planes[3072..], i);
        for (var p = 0; p < 2; ++p) {
          var offset = this._width * this._height + p * cw * ch + (y / 2 + row) * cw + x / 2 + col + 1;
          _Blend(ref image[offset], _Average(planes.Slice((p + 1) * 1024, 1024), i), alpha);
        }
      }
  }

  private static int _Average(ReadOnlySpan<byte> plane, int i)
    => (plane[i] + plane[i + 1] + plane[i + 32] + plane[i + 33]) / 4;

  private static void _Blend(ref byte target, int source, int alpha)
    => target = (byte)(target + (((source - target) * alpha) >> 8));

  private RawImage _Image(byte[] pixels) => new() {
    Width = this._width, Height = this._height, Format = PixelFormat.Yuv420P8, PixelData = pixels,
  };

  private ref struct _Bits(ReadOnlySpan<byte> data) {
    private readonly ReadOnlySpan<byte> _data = data;
    private long _position;

    public int Read(int count) {
      if (this._position + count > (long)this._data.Length * 8)
        throw new InvalidDataException("Truncated FIC block bitstream.");

      var value = 0;
      while (count-- > 0) {
        value = (value << 1) | ((this._data[(int)(this._position >> 3)] >> (7 - (int)(this._position & 7))) & 1);
        ++this._position;
      }
      return value;
    }

    public int SignedGolomb() {
      var zeros = 0;
      while (this.Read(1) == 0)
        if (++zeros > 12)
          throw new InvalidDataException("FIC coefficient exceeds the signed Golomb range.");

      var code = (1 << zeros) - 1 + this.Read(zeros);
      var value = (code & 1) != 0 ? (code + 1) / 2 : -(code / 2);
      if (value is < -2048 or > 2048)
        throw new InvalidDataException("FIC coefficient exceeds the permitted range.");
      return value;
    }
  }
}
