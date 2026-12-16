using System;
using System.Buffers.Binary;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>Decodes LucasArts SANM/SMUSH video packets in native RGB565 or indexed colour.</summary>
/// <remarks>
/// Initial implementation of BL16 modes 0, 3, 4, 5, 6, 8 and ANIM FOBJ modes 1, 2, 3, 21.
/// Other subcodecs are refused by name. Adapted from FFmpeg's LGPL-2.1-or-later sanm.c;
/// see the adjacent notice and specification.
/// </remarks>
public sealed class SanmVideoDecoder : IVideoCodecDecoder<SanmVideoDecoder> {

  private static readonly CodecTag _Tag = CodecTag.FromCharacters("sanm");

  private readonly int _width;
  private readonly int _height;
  private readonly bool _indexed;
  private readonly int _subversion;
  private readonly byte[] _palette = new byte[768];
  private readonly short[] _delta = new short[768];
  private readonly short[] _shifted = new short[768];
  private byte[] _current;
  private byte[] _reference1;
  private byte[] _reference2;
  private byte[]? _last;
  private byte[]? _stored;

  public static string CodecName => "LucasArts SANM/SMUSH Video";

  public static bool Accepts(MediaStreamInfo stream) =>
    stream.Kind == MediaStreamKind.Video && stream.Codec.EqualsIgnoringCase(_Tag);

  public static SanmVideoDecoder Create(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    if (!Accepts(stream))
      throw new NotSupportedException("The stream is not SANM/SMUSH video.");

    var indexed = !stream.CodecPrivateData.IsEmpty;
    if (indexed && stream.CodecPrivateData.Length != 1026)
      throw new InvalidDataException("ANIM needs a two-byte subversion and 256 four-byte palette entries.");
    if (indexed
      ? stream.Width is < 2 or > 640 || stream.Height is < 2 or > 480
      : stream.Width is < 8 or > 800 || stream.Height is < 8 or > 600)
      throw new NotSupportedException($"SANM/SMUSH geometry {stream.Width}x{stream.Height} is outside the supported range.");
    return new(stream, indexed);
  }

  private SanmVideoDecoder(MediaStreamInfo stream, bool indexed) {
    this._width = stream.Width;
    this._height = stream.Height;
    this._indexed = indexed;
    var size = this._width * this._height * (indexed ? 1 : 2);
    this._current = new byte[size];
    this._reference1 = new byte[size];
    this._reference2 = new byte[size];
    if (!indexed)
      return;

    var extra = stream.CodecPrivateData.Span;
    this._subversion = BinaryPrimitives.ReadUInt16LittleEndian(extra);
    for (var i = 0; i < 256; ++i) {
      this._palette[3 * i] = extra[4 + 4 * i];
      this._palette[3 * i + 1] = extra[3 + 4 * i];
      this._palette[3 * i + 2] = extra[2 + 4 * i];
    }
    if (this._subversion < 2)
      this._palette.AsSpan(0, 3).Clear();
  }

  public bool TryDecode(CodedPacket packet, out RawImage frame) {
    frame = null!;
    var data = packet.Data.Span;
    if (data.IsEmpty) {
      if (this._last == null)
        return false;
      frame = this._Image(this._last);
      return true;
    }

    if (this._indexed) {
      if (!this._DecodeAnim(data))
        return false;
      this._last = (byte[])this._current.Clone();
    } else {
      this._DecodeBl16(data);
    }

    frame = this._Image(this._last!);
    return true;
  }

  private RawImage _Image(byte[] pixels) => new() {
    Width = this._width,
    Height = this._height,
    Format = this._indexed ? PixelFormat.Indexed8 : PixelFormat.Rgb565,
    PixelData = (byte[])pixels.Clone(),
    Palette = this._indexed ? (byte[])this._palette.Clone() : null,
    PaletteCount = this._indexed ? 256 : 0,
  };

  private void _DecodeBl16(ReadOnlySpan<byte> data) {
    _Require(data.Length >= 560, "BL16 header");
    _Require(BinaryPrimitives.ReadUInt32LittleEndian(data[8..]) == (uint)this._width
      && BinaryPrimitives.ReadUInt32LittleEndian(data[12..]) == (uint)this._height, "BL16 dimensions");
    var sequence = BinaryPrimitives.ReadUInt16LittleEndian(data[16..]);
    var mode = data[18];
    var rotation = data[19];
    if (rotation > 2)
      throw new NotSupportedException($"SANM BL16 rotation {rotation} is not supported.");
    if (mode is not (0 or 3 or 4 or 5 or 6 or 8))
      throw new NotSupportedException($"SANM BL16 subcodec {mode} is not implemented.");

    if (sequence == 0) {
      for (var i = 0; i < this._reference1.Length; i += 2) {
        this._reference1[i] = this._reference2[i] = data[32];
        this._reference1[i + 1] = this._reference2[i + 1] = data[33];
      }
    }

    var payload = data[560..];
    switch (mode) {
      case 0:
        _Require(payload.Length >= this._current.Length, "raw BL16 pixels");
        payload[..this._current.Length].CopyTo(this._current);
        break;
      case 3:
        this._reference2.CopyTo(this._current, 0);
        break;
      case 4:
        this._reference1.CopyTo(this._current, 0);
        break;
      case 5:
        var size = BinaryPrimitives.ReadUInt32LittleEndian(data[36..]);
        _Require(size <= (uint)this._current.Length, "BL16 RLE output size");
        _DecodeRle(payload, this._current.AsSpan(0, (int)size));
        break;
      case 6:
      case 8:
        var count = this._current.Length / 2;
        if (mode == 8) {
          var indices = new byte[count];
          _DecodeRle(payload, indices);
          this._MapCodebook(indices, data[40..552]);
        } else {
          _Require(payload.Length >= count, "BL16 codebook indices");
          this._MapCodebook(payload[..count], data[40..552]);
        }
        break;
    }

    this._last = (byte[])this._current.Clone();
    if (rotation == 2)
      (this._reference1, this._reference2) = (this._reference2, this._reference1);
    if (rotation != 0)
      (this._current, this._reference2) = (this._reference2, this._current);
  }

  private void _MapCodebook(ReadOnlySpan<byte> indices, ReadOnlySpan<byte> codebook) {
    for (var i = 0; i < indices.Length; ++i)
      codebook.Slice(indices[i] * 2, 2).CopyTo(this._current.AsSpan(i * 2, 2));
  }

  private static void _DecodeRle(ReadOnlySpan<byte> source, Span<byte> destination) {
    while (!destination.IsEmpty) {
      _Require(!source.IsEmpty, "RLE opcode");
      var opcode = source[0];
      source = source[1..];
      var length = (opcode >> 1) + 1;
      _Require(length <= destination.Length, "RLE destination run");
      if ((opcode & 1) != 0) {
        _Require(!source.IsEmpty, "RLE repeat value");
        destination[..length].Fill(source[0]);
        source = source[1..];
      } else {
        _Require(source.Length >= length, "RLE literals");
        source[..length].CopyTo(destination);
        source = source[length..];
      }
      destination = destination[length..];
    }
  }

  private bool _DecodeAnim(ReadOnlySpan<byte> data) {
    var haveImage = false;
    var firstObject = true;
    var store = false;
    while (!data.IsEmpty) {
      _Require(data.Length >= 8, "ANIM chunk header");
      var size = BinaryPrimitives.ReadUInt32BigEndian(data[4..]);
      _Require(size <= (uint)(data.Length - 8), "ANIM chunk length");
      var tag = data[..4];
      var chunk = data.Slice(8, (int)size);
      if (tag.SequenceEqual("NPAL"u8)) {
        _Require(chunk.Length == 768, "NPAL palette");
        chunk.CopyTo(this._palette);
        if (this._subversion < 2)
          this._palette.AsSpan(0, 3).Clear();
      } else if (tag.SequenceEqual("XPAL"u8)) {
        this._ApplyPaletteDelta(chunk);
      } else if (tag.SequenceEqual("FOBJ"u8)) {
        if (firstObject)
          Array.Clear(this._current);
        firstObject = false;
        this._DecodeObject(chunk);
        haveImage = true;
        if (store) {
          this._stored = this._subversion < 2 ? chunk.ToArray() : (byte[])this._current.Clone();
          store = false;
        }
      } else if (tag.SequenceEqual("STOR"u8)) {
        store = true;
      } else if (tag.SequenceEqual("FTCH"u8) && this._stored != null) {
        if (this._subversion < 2) {
          int x, y;
          if (chunk.Length == 6) {
            x = BinaryPrimitives.ReadUInt16LittleEndian(chunk[2..]);
            y = BinaryPrimitives.ReadUInt16LittleEndian(chunk[4..]);
          } else if (chunk.Length == 12) {
            x = BinaryPrimitives.ReadInt32BigEndian(chunk[4..]);
            y = BinaryPrimitives.ReadInt32BigEndian(chunk[8..]);
          } else
            throw new InvalidDataException("Invalid ANIM FTCH offsets.");
          _Require(x is >= -640 and <= 65535 && y is >= -480 and <= 65535, "FTCH offsets");
          this._DecodeObject(this._stored, x, y);
        } else {
          this._stored.CopyTo(this._current, 0);
        }
        haveImage = true;
      }

      data = data[(8 + (int)size)..];
      if ((size & 1) != 0 && !data.IsEmpty && data[0] == 0)
        data = data[1..];
    }
    return haveImage;
  }

  private void _ApplyPaletteDelta(ReadOnlySpan<byte> data) {
    _Require(data.Length >= 4, "XPAL command");
    var command = BinaryPrimitives.ReadUInt16BigEndian(data[2..]);
    data = data[4..];
    switch (command) {
      case 0:
      case 2:
        _Require(data.Length >= 1536, "XPAL deltas");
        if (data.Length >= 2304) {
          data.Slice(1536, 768).CopyTo(this._palette);
          if (this._subversion < 2)
            this._palette.AsSpan(0, 3).Clear();
        }
        for (var i = 0; i < 768; ++i) {
          this._delta[i] = BinaryPrimitives.ReadInt16LittleEndian(data[(2 * i)..]);
          this._shifted[i] = (short)(this._palette[i] << 7);
        }
        break;
      case 1:
        for (var i = 0; i < 768; ++i) {
          this._shifted[i] = unchecked((short)(this._shifted[i] + this._delta[i]));
          this._palette[i] = (byte)Math.Clamp(this._shifted[i] >> 7, 0, 255);
        }
        break;
      default:
        throw new NotSupportedException($"ANIM XPAL command {command} is not implemented.");
    }
  }

  private void _DecodeObject(ReadOnlySpan<byte> data, int xOffset = 0, int yOffset = 0) {
    _Require(data.Length >= 14, "FOBJ header");
    var mode = data[0];
    var left = BinaryPrimitives.ReadInt16LittleEndian(data[2..]) + xOffset;
    var top = BinaryPrimitives.ReadInt16LittleEndian(data[4..]) + yOffset;
    var width = BinaryPrimitives.ReadUInt16LittleEndian(data[6..]);
    var height = BinaryPrimitives.ReadUInt16LittleEndian(data[8..]);
    _Require(width is >= 1 and <= 640 && height is >= 1 and <= 480, "FOBJ dimensions");
    data = data[14..];

    if (mode == 2) {
      var x = left;
      var y = top;
      _Require(data.Length % 4 == 0, "FOBJ codec 2 pixel records");
      while (!data.IsEmpty) {
        x = unchecked((short)(x + BinaryPrimitives.ReadUInt16LittleEndian(data)));
        y = unchecked((short)(y + data[2]));
        this._Paint(x, y, data[3]);
        data = data[4..];
      }
      return;
    }

    if (mode is not (1 or 3 or 21 or 44))
      throw new NotSupportedException($"SMUSH FOBJ codec {mode} is not implemented.");

    for (var y = 0; y < height; ++y) {
      _Require(data.Length >= 2, "FOBJ scanline length");
      var count = BinaryPrimitives.ReadUInt16LittleEndian(data);
      data = data[2..];
      _Require(data.Length >= count, "FOBJ scanline bytes");
      var line = data[..count];
      data = data[count..];
      var x = 0;
      if (mode is 21 or 44) {
        while (!line.IsEmpty) {
          _Require(line.Length >= 2, "FOBJ skip");
          x += BinaryPrimitives.ReadUInt16LittleEndian(line);
          line = line[2..];
          _Require(x <= width, "FOBJ skip extent");
          if (line.IsEmpty)
            break;
          _Require(line.Length >= 2, "FOBJ literal length");
          var n = BinaryPrimitives.ReadUInt16LittleEndian(line) + 1;
          line = line[2..];
          _Require(n <= line.Length && n <= width - x, "FOBJ literal extent");
          for (var i = 0; i < n; ++i)
            this._Paint(left + x++, top + y, line[i]);
          line = line[n..];
        }
      } else {
        while (!line.IsEmpty) {
          var opcode = line[0];
          line = line[1..];
          var n = (opcode >> 1) + 1;
          _Require(n <= width - x, "FOBJ run extent");
          var repeat = (opcode & 1) != 0;
          _Require(line.Length >= (repeat ? 1 : n), "FOBJ run data");
          for (var i = 0; i < n; ++i) {
            var value = line[repeat ? 0 : i];
            if (value != 0 || mode == 3)
              this._Paint(left + x, top + y, value);
            ++x;
          }
          line = line[(repeat ? 1 : n)..];
        }
      }
    }
  }

  private void _Paint(int x, int y, byte value) {
    if ((uint)x < (uint)this._width && (uint)y < (uint)this._height)
      this._current[y * this._width + x] = value;
  }

  private static void _Require(bool condition, string field) {
    if (!condition)
      throw new InvalidDataException($"Invalid or truncated SANM/SMUSH {field}.");
  }
}
