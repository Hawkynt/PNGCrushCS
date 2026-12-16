using System;
using System.Buffers.Binary;
using System.IO;
using System.IO.Compression;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>Decodes LucasArts SANM/SMUSH video packets in native RGB565 or indexed colour.</summary>
/// <remarks>
/// BL16 modes 0–8 and ANIM FOBJ modes 1, 2, 3, 4/5, 21, 23, 37, 44, 47, 48.
/// Other subcodecs are refused by name. Adapted from FFmpeg's LGPL-2.1-or-later sanm.c;
/// see the adjacent notice and specification.
/// </remarks>
public sealed class SanmVideoDecoder : IVideoCodecDecoder<SanmVideoDecoder> {

  private static readonly CodecTag _Tag = CodecTag.FromCharacters("sanm");

  private int _width;
  private int _height;
  private bool _geometryLocked;
  private readonly bool _indexed;
  private int _subversion;
  private SanmIndexedMotion? _motion;
  private readonly byte[] _transform = new byte[256];
  private readonly byte[] _tiles = new byte[8192];
  private int _tileBase = -1;
  private readonly byte[] _palette = new byte[768];
  private readonly short[] _delta = new short[768];
  private readonly short[] _shifted = new short[768];
  private byte[] _current;
  private byte[] _reference1;
  private byte[] _reference2;
  private byte[]? _last;
  private byte[]? _stored;

  public static string CodecName => "LucasArts SANM/SMUSH Video";

  public static bool Accepts(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    return stream.Kind == MediaStreamKind.Video && stream.Codec.EqualsIgnoringCase(_Tag);
  }

  public static SanmVideoDecoder Create(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    if (!Accepts(stream))
      throw new NotSupportedException("The stream is not SANM/SMUSH video.");

    var indexed = !stream.CodecPrivateData.IsEmpty;
    if (indexed && stream.CodecPrivateData.Length != 1026)
      throw new InvalidDataException("ANIM needs a two-byte subversion and 256 four-byte palette entries.");
    if (indexed
      ? (stream.Width != 0 || stream.Height != 0) && (stream.Width is < 2 or > 640 || stream.Height is < 2 or > 480)
      : stream.Width is < 8 or > 800 || stream.Height is < 8 or > 600)
      throw new NotSupportedException($"SANM/SMUSH geometry {stream.Width}x{stream.Height} is outside the supported range.");
    return new(stream, indexed);
  }

  private SanmVideoDecoder(MediaStreamInfo stream, bool indexed) {
    this._width = stream.Width;
    this._height = stream.Height;
    this._indexed = indexed;
    this._geometryLocked = !indexed || stream.Width != 0;
    var size = indexed ? this._width * this._height : ((this._width + 7) & ~7) * ((this._height + 7) & ~7) * 2;
    this._current = new byte[size];
    this._reference1 = new byte[size];
    this._reference2 = new byte[size];
    if (!indexed)
      return;

    if (this._geometryLocked)
      this._motion = new(this._width, this._height);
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
    if (mode > 8)
      throw new NotSupportedException($"SANM BL16 subcodec {mode} is not implemented.");

    if (sequence == 0) {
      for (var i = 0; i < this._reference1.Length; i += 2) {
        this._reference1[i] = this._reference2[i] = data[32];
        this._reference1[i + 1] = this._reference2[i + 1] = data[33];
      }
    }

    var payload = data[560..];
    var visibleSize = this._width * this._height * 2;
    switch (mode) {
      case 0:
        _Require(payload.Length >= visibleSize, "raw BL16 pixels");
        payload[..visibleSize].CopyTo(this._current);
        break;
      case 1:
      case 7:
        this._DecodeQuarter(payload, data[40..552], mode == 7);
        break;
      case 2:
        for (var y = 0; y < ((this._height + 7) & ~7); y += 8)
          for (var x = 0; x < ((this._width + 7) & ~7); x += 8)
            this._DecodeBlock(ref payload, data, x + y * this._width, 8);
        break;
      case 3:
        this._reference2.CopyTo(this._current, 0);
        break;
      case 4:
        this._reference1.CopyTo(this._current, 0);
        break;
      case 5:
        var size = BinaryPrimitives.ReadUInt32LittleEndian(data[36..]);
        _Require(size <= (uint)(this._width * ((this._height + 7) & ~7) * 2), "BL16 RLE output size");
        _DecodeRle(payload, this._current.AsSpan(0, (int)size));
        break;
      case 6:
      case 8:
        var count = visibleSize / 2;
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

    this._last = this._current.AsSpan(0, visibleSize).ToArray();
    if (rotation == 2)
      (this._reference1, this._reference2) = (this._reference2, this._reference1);
    if (rotation != 0)
      (this._current, this._reference2) = (this._reference2, this._current);
  }

  private static ushort _Average(ushort a, ushort b) => (ushort)(
    ((((a & 0x07E0) + (b & 0x07E0)) & 0x0FC0)
      | (((a & 0xF800) + (b & 0xF800)) & 0x1F000)
      | ((a & 0x001F) + (b & 0x001F))) >> 1);

  private void _DecodeQuarter(ReadOnlySpan<byte> payload, ReadOnlySpan<byte> codebook, bool indexed) {
    var columns = (this._width - 1) / 2;
    var rows = (this._height + 1) / 2;
    _Require(payload.Length >= columns * rows * (indexed ? 1 : 2), "BL16 quarter-resolution samples");
    for (var row = 0; row < rows; ++row) {
      var offset = (row * 2 + 1) * this._width;
      var previous = _QuarterSample(ref payload, codebook, indexed);
      this._PutWord(offset, previous);
      this._PutWord(offset + 1, previous);
      for (var column = 1; column < columns; ++column) {
        var value = _QuarterSample(ref payload, codebook, indexed);
        this._PutWord(offset + 2 * column, _Average(previous, value));
        this._PutWord(offset + 2 * column + 1, value);
        previous = value;
      }
    }

    // The reference decoder copies pitch bytes, not pitch words, on the top row.
    this._current.AsSpan(this._width * 2, this._width).CopyTo(this._current);
    for (var y = 2; y < this._height - 1; y += 2)
      for (var x = 0; x < this._width; ++x) {
        var offset = y * this._width + x;
        var a = BinaryPrimitives.ReadUInt16LittleEndian(this._current.AsSpan((offset - this._width) * 2));
        var b = BinaryPrimitives.ReadUInt16LittleEndian(this._current.AsSpan((offset + this._width) * 2));
        this._PutWord(offset, _Average(a, b));
      }
  }

  private static ushort _QuarterSample(ref ReadOnlySpan<byte> payload, ReadOnlySpan<byte> codebook, bool indexed) =>
    indexed ? BinaryPrimitives.ReadUInt16LittleEndian(codebook[(_Byte(ref payload) * 2)..]) : _Word(ref payload);

  private static byte _Byte(ref ReadOnlySpan<byte> payload) {
    _Require(!payload.IsEmpty, "block byte");
    var value = payload[0];
    payload = payload[1..];
    return value;
  }

  private static ushort _Word(ref ReadOnlySpan<byte> payload) {
    _Require(payload.Length >= 2, "block word");
    var value = BinaryPrimitives.ReadUInt16LittleEndian(payload);
    payload = payload[2..];
    return value;
  }

  private void _PutWord(int offset, ushort value) {
    _Require((uint)offset < (uint)(this._current.Length / 2), "BL16 block destination");
    BinaryPrimitives.WriteUInt16LittleEndian(this._current.AsSpan(offset * 2), value);
  }

  private void _DecodeBlock(ref ReadOnlySpan<byte> payload, ReadOnlySpan<byte> header, int offset, int size) {
    var opcode = _Byte(ref payload);
    switch (opcode) {
      case 0xFF when size > 2:
        var half = size / 2;
        this._DecodeBlock(ref payload, header, offset, half);
        this._DecodeBlock(ref payload, header, offset + half, half);
        this._DecodeBlock(ref payload, header, offset + half * this._width, half);
        this._DecodeBlock(ref payload, header, offset + half * (this._width + 1), half);
        return;
      case 0xF7:
      case 0xF8:
      case 0xFF:
        var indexed = opcode == 0xF7;
        if (size == 2) {
          for (var y = 0; y < 2; ++y)
            for (var x = 0; x < 2; ++x)
              this._PutWord(offset + y * this._width + x, _QuarterSample(ref payload, header[40..552], indexed));
        } else {
          var glyph = SanmBlockTables.Glyph(_Byte(ref payload), size);
          var background = _QuarterSample(ref payload, header[40..552], indexed);
          var foreground = _QuarterSample(ref payload, header[40..552], indexed);
          for (var y = 0; y < size; ++y)
            for (var x = 0; x < size; ++x)
              this._PutWord(offset + y * this._width + x, glyph[y * size + x] == 0 ? foreground : background);
        }
        return;
      case >= 0xF9 and <= 0xFE:
        var color = opcode switch {
          0xFE => _Word(ref payload),
          0xFD => BinaryPrimitives.ReadUInt16LittleEndian(header[(40 + 2 * _Byte(ref payload))..]),
          _ => BinaryPrimitives.ReadUInt16LittleEndian(header[(24 + 2 * (opcode - 0xF9))..]),
        };
        for (var y = 0; y < size; ++y)
          for (var x = 0; x < size; ++x)
            this._PutWord(offset + y * this._width + x, color);
        return;
      case 0xF6:
        this._CopyBlock(this._reference1, offset, offset, size);
        return;
      default:
        int motion;
        if (opcode == 0xF5)
          motion = unchecked((short)_Word(ref payload));
        else {
          var (x, y) = SanmBlockTables.Motion(opcode);
          motion = x + y * this._width;
          if (this._width > 761)
            motion = unchecked((short)motion);
        }

        // Match the reference decoder's concealment of invalid vectors.
        var start = offset + motion;
        var end = start + (size - 1) * (this._width + 1);
        if (start >= 0 && end < this._reference2.Length / 2)
          this._CopyBlock(this._reference2, start, offset, size);
        return;
    }
  }

  private void _CopyBlock(byte[] source, int start, int destination, int size) {
    for (var row = 0; row < size; ++row) {
      var from = start + row * this._width;
      var to = destination + row * this._width;
      _Require(from >= 0 && from <= source.Length / 2 - size
        && to >= 0 && to <= this._current.Length / 2 - size, "BL16 block extent");
      source.AsSpan(from * 2, size * 2).CopyTo(this._current.AsSpan(to * 2, size * 2));
    }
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
      } else if (tag.SequenceEqual("FOBJ"u8) || tag.SequenceEqual("ZFOB"u8)) {
        if (tag.SequenceEqual("ZFOB"u8))
          chunk = _InflateObject(chunk);
        this._DecodeObject(chunk, ref firstObject);
        haveImage = true;
        if (store) {
          _Require(this._subversion >= 2 || chunk.Length <= 2 * ((this._width + 7) & ~7) * ((this._height + 7) & ~7), "STOR object size");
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
          this._DecodeObject(this._stored, ref firstObject, x, y);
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

  // ZFOB is the ScummVM compressed-object extension: the complete FOBJ payload,
  // prefixed by its big-endian size and compressed with standard zlib.
  private static byte[] _InflateObject(ReadOnlySpan<byte> data) {
    _Require(data.Length >= 4, "ZFOB length");
    var length = BinaryPrimitives.ReadUInt32BigEndian(data);
    _Require(length is >= 14 and <= 4 * 1024 * 1024, "ZFOB inflated length");
    var output = new byte[(int)length];
    using var source = new MemoryStream(data[4..].ToArray(), writable: false);
    using var zlib = new ZLibStream(source, CompressionMode.Decompress);
    var written = 0;
    while (written < output.Length) {
      var read = zlib.Read(output.AsSpan(written));
      _Require(read > 0, "ZFOB inflated size");
      written += read;
    }
    _Require(zlib.ReadByte() == -1, "ZFOB inflated size");
    return output;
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

  private void _DecodeObject(ReadOnlySpan<byte> data, ref bool firstObject, int xOffset = 0, int yOffset = 0) {
    _Require(data.Length >= 14, "FOBJ header");
    var mode = data[0];
    var parameter = data[1];
    var parameter2 = BinaryPrimitives.ReadUInt16LittleEndian(data[12..]);
    var left = BinaryPrimitives.ReadInt16LittleEndian(data[2..]) + xOffset;
    var top = BinaryPrimitives.ReadInt16LittleEndian(data[4..]) + yOffset;
    var width = BinaryPrimitives.ReadUInt16LittleEndian(data[6..]);
    var height = BinaryPrimitives.ReadUInt16LittleEndian(data[8..]);
    _Require(width is >= 1 and <= 640 && height is >= 1 and <= 480, "FOBJ dimensions");
    data = data[14..];
    var motion = mode is 37 or 47 or 48;
    if (mode == 47 && width == 640 && height == 272 && top == 60)
      left = top = 0;
    this._EnsureGeometry(left, top, width, height, motion);
    if (motion && this._subversion < 2) {
      this._subversion = 2;
      this._stored = null;
    }
    if (firstObject && !motion)
      Array.Clear(this._current);
    firstObject = false;

    if (motion) {
      _Require(width <= this._width && height <= this._height, "FOBJ motion geometry");
      this._motion!.Decode(mode, data, width, height, left, top, this._current);
      return;
    }
    if (mode is 4 or 5) {
      this._DecodeTiles(data, mode, parameter, parameter2, left, top, width, height);
      return;
    }
    if (mode == 23) {
      this._DecodeTransform(data, parameter, parameter2, left, top, width, height);
      return;
    }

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

  private void _EnsureGeometry(int left, int top, int width, int height, bool motion) {
    if (this._geometryLocked)
      return;

    int newWidth, newHeight;
    if (this._subversion < 2) {
      _Require(width <= 384 && height <= 242, "legacy ANIM dimensions");
      newWidth = 384;
      newHeight = 242;
      this._geometryLocked = true;
    } else {
      var right = left + width;
      var bottom = top + height;
      newWidth = Math.Max(right, this._width);
      newHeight = Math.Max(bottom, this._height);
      var minimum = motion ? 8 : 1;
      _Require(newWidth >= minimum && newWidth <= 640 && newHeight >= minimum && newHeight <= 480, "inferred ANIM dimensions");
      this._geometryLocked = (right, bottom) is (424, 260) or (320, 200) or (640, 272) or (640, 350) or (640, 480);
    }

    if (newWidth == this._width && newHeight == this._height)
      return;

    var canvas = new byte[newWidth * newHeight];
    for (var y = 0; y < this._height; ++y)
      this._current.AsSpan(y * this._width, this._width).CopyTo(canvas.AsSpan(y * newWidth, this._width));
    this._width = newWidth;
    this._height = newHeight;
    this._current = canvas;
    this._motion = new(newWidth, newHeight);
    this._stored = null;
    this._last = null;
  }

  private void _DecodeTiles(ReadOnlySpan<byte> data, int mode, int parameter, int customCount,
    int left, int top, int width, int height) {
    if (this._tileBase != parameter) {
      this._tileBase = parameter;
      for (var index = 0; index < 256; ++index) {
        var odd = index < 128;
        var a = ((index % 128) / 16) * 2 + (odd ? 1 : 0) + parameter;
        var b = index % 16 + parameter;
        var m = (a + b) / 2;
        var n = (a + m) / 2;
        var o = (b + m) / 2;
        var tile = this._tiles.AsSpan(index * 16, 16);
        if (odd) {
          if (a == m || b == m)
            _Tile(tile, b, a, b, a, a, b, a, a, b, a, b, a, b, b, a, b);
          else
            _Tile(tile, m, m, n, a, m, m, n, a, o, o, m, n, b, b, o, m);
        } else {
          if (m == a || m == b)
            _Tile(tile, a, a, b, a, a, a, a, b, b, a, b, b, a, b, a, b);
          else
            _Tile(tile, a, a, n, m, a, a, n, m, n, n, m, o, m, m, o, b);
        }
      }
    }

    _Require(customCount <= 256 && data.Length >= customCount * 8, "FOBJ custom tiles");
    for (var i = 0; i < customCount * 8; ++i) {
      this._tiles[4096 + i * 2] = unchecked((byte)((data[i] >> 4) + parameter));
      this._tiles[4097 + i * 2] = unchecked((byte)((data[i] & 15) + parameter));
    }
    data = data[(customCount * 8)..];

    for (var x = 0; x < width; x += 4) {
      var bits = 0;
      var mask = 0;
      for (var y = 0; y < height; y += 4) {
        var custom = false;
        if (customCount != 0) {
          if (bits == 0) {
            mask = _Byte(ref data);
            bits = 8;
          }
          custom = (mask & 0x80) != 0;
          mask <<= 1;
          --bits;
        }
        var index = _Byte(ref data);
        if (!custom && index == 0x80 && mode != 5)
          continue;
        var tile = this._tiles.AsSpan((custom ? 4096 : 0) + index * 16, 16);
        for (var row = 0; row < 4; ++row)
          for (var col = 0; col < 4; ++col)
            this._Paint(left + x + col, top + y + row, tile[row * 4 + col]);
      }
    }
  }

  private static void _Tile(Span<byte> tile, params ReadOnlySpan<int> values) {
    for (var i = 0; i < 16; ++i)
      tile[i] = unchecked((byte)values[i]);
  }

  private void _DecodeTransform(ReadOnlySpan<byte> data, int parameter, int parameter2,
    int left, int top, int width, int height) {
    Span<byte> lookup = stackalloc byte[256];
    if (this._subversion < 2 || parameter2 < 256) {
      var offset = this._subversion < 2 ? parameter + 0xD0 : parameter2;
      for (var i = 0; i < 256; ++i)
        lookup[i] = unchecked((byte)(i + offset));
    } else {
      if (parameter2 == 256) {
        _Require(data.Length >= 256, "FOBJ codec 23 lookup table");
        data[..256].CopyTo(this._transform);
        data = data[256..];
      }
      this._transform.CopyTo(lookup);
    }

    if (data.IsEmpty)
      return;
    for (var y = 0; y < height; ++y) {
      var count = _Word(ref data);
      _Require(data.Length >= count, "FOBJ codec 23 line");
      var line = data[..count];
      data = data[count..];
      var skip = true;
      var x = 0;
      foreach (var run in line) {
        _Require(run <= width - x, "FOBJ codec 23 run");
        if (!skip) {
          var dy = top + y;
          for (var i = 0; i < run; ++i) {
            var dx = left + x + i;
            if ((uint)dx < (uint)this._width && (uint)dy < (uint)this._height) {
              var index = dy * this._width + dx;
              this._current[index] = lookup[this._current[index]];
            }
          }
        }
        x += run;
        skip = !skip;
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
