using System;
using System.Buffers.Binary;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>Decodes Gremlin Digital Video's paletted, stateful LZ-coded pictures.</summary>
/// <remarks>
/// Converted from FFmpeg libavcodec/gdv.c, copyright (c) 2017 Konstantin Shishkov and
/// Paul B Mahol, LGPL-2.1-or-later. See THIRD-PARTY-NOTICE.Gdv.txt and gdv-codec-spec.md.
/// </remarks>
public sealed class GdvVideoDecoder : IVideoCodecDecoder<GdvVideoDecoder> {
  private const int _PREAMBLE = 4096;
  private static readonly CodecTag _Tag = CodecTag.FromCharacters("GDV ");
  internal static readonly CodecTag NativeCodec = new(0x29111994);
  private readonly int _width;
  private readonly int _height;
  private readonly byte[] _canvas;
  private readonly byte[] _palette = new byte[768];
  private bool _halfWidth;
  private bool _halfHeight;

  private GdvVideoDecoder(MediaStreamInfo stream) {
    this._width = stream.Width;
    this._height = stream.Height;
    this._canvas = new byte[_PREAMBLE + stream.Width * stream.Height];
    for (var i = 0; i < _PREAMBLE; ++i)
      this._canvas[i] = (byte)((i >> 3) & 255);
    if (!stream.CodecPrivateData.IsEmpty)
      this._ReadPalette(stream.CodecPrivateData.Span);
  }

  /// <summary>The registered codec name.</summary>
  public static string CodecName => "Gremlin Digital Video";

  /// <summary>Recognizes native GDV video.</summary>
  public static bool Accepts(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    return stream.Kind == MediaStreamKind.Video && (stream.Codec == NativeCodec || stream.Codec.EqualsIgnoringCase(_Tag)
      || string.Equals(stream.CodecId, "gdv", StringComparison.OrdinalIgnoreCase));
  }

  /// <summary>Creates a decoder with the initial VGA palette, if supplied.</summary>
  public static GdvVideoDecoder Create(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    if (!Accepts(stream))
      throw new NotSupportedException("The stream is not Gremlin Digital Video.");
    if (stream.BitsPerPixel is not (0 or 8))
      throw new NotSupportedException($"GDV depth {stream.BitsPerPixel} is undocumented; only PAL8 is supported.");
    if (stream.Width <= 0 || stream.Height <= 0 || (long)stream.Width * stream.Height > 16_777_216)
      throw new InvalidDataException($"GDV picture size {stream.Width}x{stream.Height} is invalid or exceeds the 16-megapixel safety limit.");
    if (stream.CodecPrivateData.Length is not (0 or 768))
      throw new InvalidDataException("GDV initial palette must contain 768 VGA color bytes.");
    return new(stream);
  }

  /// <summary>Decodes one flags-prefixed packet, retaining the indexed reference picture.</summary>
  public bool TryDecode(CodedPacket packet, out RawImage frame) {
    var data = packet.Data.Span;
    if (!data.IsEmpty) {
      if (data.Length < 4)
        throw new InvalidDataException("GDV packet lacks its flags word.");
      var flags = BinaryPrimitives.ReadUInt32LittleEndian(data);
      var method = (int)(flags & 15);
      if (method is 4 or 7 or > 8)
        throw new NotSupportedException($"GDV compression method {method} is undefined.");

      var payload = data[4..];
      if (method < 2 && payload.Length < 768)
        throw new InvalidDataException("GDV palette is truncated.");
      this._Rescale((flags & 16) != 0, (flags & 32) != 0);
      switch (method) {
        case 1:
          this._canvas.AsSpan(_PREAMBLE).Clear();
          goto case 0;
        case 0:
          this._ReadPalette(payload);
          break;
        case 2:
          for (var i = 0; i < _PREAMBLE; ++i)
            this._canvas[i] = (byte)(i >> 4);
          this._DecodeSimple(payload, _PREAMBLE, false);
          break;
        case 3:
          break;
        case 5:
          this._DecodeSimple(payload, _PREAMBLE + (int)(flags >> 8), true);
          break;
        case 6:
        case 8:
          this._DecodeAdvanced(payload, _PREAMBLE + (int)(flags >> 8), method == 8);
          break;
      }
    }

    var rgb = new byte[this._width * this._height * 3];
    for (var y = 0; y < this._height; ++y)
      for (var x = 0; x < this._width; ++x) {
        var index = this._Index(x, y, this._halfWidth, this._halfHeight);
        this._palette.AsSpan(this._canvas[index] * 3, 3).CopyTo(rgb.AsSpan((y * this._width + x) * 3, 3));
      }
    frame = new() { Width = this._width, Height = this._height, Format = PixelFormat.Rgb24, PixelData = rgb };
    return true;
  }

  private void _ReadPalette(ReadOnlySpan<byte> source) {
    for (var i = 0; i < this._palette.Length; ++i)
      this._palette[i] = (byte)(source[i] << 2);
  }

  private int _Index(int x, int y, bool halfWidth, bool halfHeight)
    => _PREAMBLE + (halfHeight ? y >> 1 : y) * (halfWidth ? this._width >> 1 : this._width)
      + (halfWidth ? x >> 1 : x);

  private void _Rescale(bool halfWidth, bool halfHeight) {
    if (halfWidth == this._halfWidth && halfHeight == this._halfHeight)
      return;

    // Expand the old reference before subsampling, preserving the unused tail of the buffer.
    if (this._halfWidth || this._halfHeight) {
      for (var y = this._height - 1; y >= 0; --y)
        for (var x = this._width - 1; x >= 0; --x)
          this._canvas[_PREAMBLE + y * this._width + x] =
            this._canvas[this._Index(x, y, this._halfWidth, this._halfHeight)];
    }

    var rows = halfHeight ? this._height >> 1 : this._height;
    var columns = halfWidth ? this._width >> 1 : this._width;
    for (var y = 0; y < rows; ++y)
      for (var x = 0; x < columns; ++x)
        this._canvas[_PREAMBLE + y * columns + x] = this._canvas[_PREAMBLE
          + (halfHeight ? y * 2 : y) * this._width + (halfWidth ? x * 2 : x)];
    this._halfWidth = halfWidth;
    this._halfHeight = halfHeight;
  }

  private void _CheckTarget(int at, int length) {
    if (at < _PREAMBLE || at > this._canvas.Length || length < 0 || length > this._canvas.Length - at)
      throw new InvalidDataException("GDV command exceeds the reference canvas.");
  }

  private void _Copy(ref int at, int offset, int length) {
    this._CheckTarget(at, length);
    var source = at + offset;
    if (source < 0 || source > this._canvas.Length || length > this._canvas.Length - source)
      throw new InvalidDataException("GDV LZ reference exceeds the history canvas.");
    // Sequential copies deliberately allow overlap, including a run with distance one.
    for (var i = 0; i < length; ++i)
      this._canvas[at++] = this._canvas[source++];
  }

  private void _Skip(ref int at, int length) {
    this._CheckTarget(at, length);
    at += length;
  }

  private void _Literal(ref _PacketReader reader, ref int at, int length) {
    this._CheckTarget(at, length);
    reader.Read(length).CopyTo(this._canvas.AsSpan(at, length));
    at += length;
  }

  private void _DecodeSimple(ReadOnlySpan<byte> payload, int at, bool enhanced) {
    this._CheckTarget(at, 0);
    var reader = new _PacketReader(payload);
    while (at < this._canvas.Length && reader.Remaining > 0) {
      var tags = reader.Byte();
      for (var shift = 6; shift >= 0 && at < this._canvas.Length; shift -= 2) {
        switch ((tags >> shift) & 3) {
          case 0:
            this._Literal(ref reader, ref at, 1);
            break;
          case 1: {
            var code = reader.Byte();
            var distance = (reader.Byte() << 4) + (code >> 4) - 4096;
            this._Copy(ref at, distance, (code & 15) + 3);
            break;
          }
          case 2: {
            var count = reader.Byte();
            if (enhanced && count == 0)
              return;
            var length = enhanced ? (count == 255 ? reader.Word() : count) + 1 : count + 2;
            this._Skip(ref at, length);
            break;
          }
          case 3:
            if (!enhanced)
              throw new InvalidDataException("GDV method 2 ended before filling the canvas.");
            var near = reader.Byte();
            this._Copy(ref at, -(near >> 2) - 1, (near & 3) + 2);
            break;
        }
      }
    }
    if (at != this._canvas.Length)
      throw new InvalidDataException("GDV LZ packet ended before the canvas was filled.");
  }

  private void _DecodeAdvanced(ReadOnlySpan<byte> payload, int at, bool method8) {
    this._CheckTarget(at, 0);
    var reader = new _PacketReader(payload);
    reader.StartBits();
    while (at < this._canvas.Length && reader.Remaining > 0) {
      switch (reader.Bits(2)) {
        case 0: {
          var length = 1;
          if (reader.Bits(1) != 0) {
            length = 2;
            for (var width = 1; ; ++width) {
              var value = reader.Bits(width);
              length += value;
              if (value != (1 << width) - 1)
                break;
              if (width == 16)
                throw new InvalidDataException("GDV literal length is too large.");
            }
          }
          this._Literal(ref reader, ref at, length);
          break;
        }
        case 1: {
          int length;
          if (reader.Bits(1) == 0)
            length = reader.Bits(4) + 2;
          else {
            var code = reader.Byte();
            length = code < 128 ? code + 18 : ((code & 127) << 8) + reader.Byte() + 146;
          }
          this._Skip(ref at, length);
          break;
        }
        case 2: {
          var subtag = reader.Bits(2);
          if (subtag == 3) {
            var code = reader.Byte();
            this._Copy(ref at, -(code & 127) - 1, 2 + (code >> 7));
            break;
          }

          var offset = (reader.Bits(4) << 8) + reader.Byte();
          if (subtag != 0 || offset <= 0xF80) {
            this._Copy(ref at, offset - 4096, subtag + 3);
            break;
          }

          if (offset == 0xFFF)
            return;
          var distance = ((offset >> 4) & 7) + 1;
          var count = ((offset & 15) + 2) * 2;
          this._CheckTarget(at, count);
          var first = this._canvas[at - distance];
          var second = this._canvas[at - distance + 1];
          for (var i = 0; i < count; i += 2) {
            this._canvas[at++] = first;
            this._canvas[at++] = second;
          }
          break;
        }
        case 3: {
          var code = reader.Byte();
          int offset, length;
          if (!method8) {
            length = (code >> 4) == 15 ? reader.Byte() + 21 : (code >> 4) + 6;
            offset = ((code & 15) << 8) + reader.Byte() - 4096;
          } else if ((code & 0xC0) == 0xC0) {
            length = (code & 63) + 8;
            offset = (reader.Bits(4) << 8) + reader.Byte() + 1;
          } else if ((code & 128) == 0) {
            length = (code >> 4) + 6;
            offset = ((code & 15) << 8) + reader.Byte() - 4096;
          } else {
            length = (code & 63) + 14;
            offset = (reader.Bits(4) << 8) + reader.Byte() - 4096;
          }
          this._Copy(ref at, offset, length);
          break;
        }
      }
    }
    if (at != this._canvas.Length)
      throw new InvalidDataException("GDV advanced LZ packet ended before the canvas was filled.");
  }

  private ref struct _PacketReader(ReadOnlySpan<byte> data) {
    private ReadOnlySpan<byte> _remaining = data;
    private uint _queue;
    private int _bits;

    public readonly int Remaining => this._remaining.Length;

    public ReadOnlySpan<byte> Read(int count) {
      if (count < 0 || count > this._remaining.Length)
        throw new InvalidDataException("GDV packet is truncated.");
      var result = this._remaining[..count];
      this._remaining = this._remaining[count..];
      return result;
    }

    public int Byte() => this.Read(1)[0];
    public int Word() => BinaryPrimitives.ReadUInt16LittleEndian(this.Read(2));

    public void StartBits() {
      this._queue = BinaryPrimitives.ReadUInt32LittleEndian(this.Read(4));
      this._bits = 32;
    }

    public int Bits(int count) {
      if (count > this._bits)
        throw new InvalidDataException("GDV control bits are truncated.");
      var value = (int)(this._queue & ((1u << count) - 1));
      this._queue >>= count;
      this._bits -= count;
      // The control words are interleaved with literal bytes. Refill at the reference
      // threshold, not when a generic bit reader happens to exhaust its reservoir.
      if (this._bits <= 16 && this.Remaining >= 2) {
        this._queue |= (uint)this.Word() << this._bits;
        this._bits += 16;
      }
      return value;
    }
  }
}
