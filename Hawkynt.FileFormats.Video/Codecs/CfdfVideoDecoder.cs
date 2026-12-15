using System;
using System.Buffers.Binary;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>Decodes indexed DreamFactory STEP pictures, including persistent scanline prediction
/// and the dirty rectangles of earlier movies.</summary>
/// <remarks>Independently implemented from cfdf-format.md. No real-file oracle comparison has
/// been performed. Depth maps are not rendered by the two-dimensional video API.</remarks>
public sealed class CfdfVideoDecoder : IVideoCodecDecoder<CfdfVideoDecoder> {

  private readonly int _width;
  private readonly int _height;
  private readonly bool _d5;
  private readonly bool _bigEndian;
  private byte[] _palette = new byte[768];
  private byte[]? _reference;
  private byte[]? _visible;
  private int _codedWidth;
  private int _codedHeight;

  public static string CodecName => "CyberFlix DreamFactory STEP";

  public static bool Accepts(MediaStreamInfo stream)
    => stream.Kind == MediaStreamKind.Video && (stream.Codec.EqualsIgnoringCase(CodecTag.FromCharacters("CFDF"))
      || stream.Codec.EqualsIgnoringCase(CodecTag.FromCharacters("CFD5")));

  public static CfdfVideoDecoder Create(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    if (!Accepts(stream))
      throw new NotSupportedException("The stream is not CFDF STEP video.");
    return new(stream);
  }

  private CfdfVideoDecoder(MediaStreamInfo stream) {
    _width = stream.Width;
    _height = stream.Height;
    _CheckDimensions(_width, _height);
    _d5 = stream.Codec.EqualsIgnoringCase(CodecTag.FromCharacters("CFD5"));
    _bigEndian = !_d5 && stream.ContainerPrivateData.Length != 0 && stream.ContainerPrivateData.Span[0] == 1;
    if (!_d5)
      _palette = _LegacyPalette(stream.CodecPrivateData.Span, _bigEndian);
  }

  public bool TryDecode(CodedPacket packet, out RawImage frame) {
    var bytes = packet.Data.Span;
    var geometry = packet.ContainerPrivateData.Span;
    var pixelStart = _d5 ? 0x428 : 4;
    if (bytes.Length < pixelStart)
      throw new InvalidDataException("CFDF STEP header is truncated.");
    if (_d5 && (BinaryPrimitives.ReadUInt32LittleEndian(bytes) != 0x50000 || !bytes.Slice(4, 4).SequenceEqual("PETS"u8)))
      throw new InvalidDataException("CFDF D5 picture does not carry the STEP resource tag.");

    var height = _Word(bytes, _d5 ? 0x20 : 0, _bigEndian);
    var width = _Word(bytes, _d5 ? 0x22 : 2, _bigEndian);
    _CheckDimensions(width, height);
    if (_d5 && (width != _width || height != _height))
      throw new InvalidDataException("CFDF STEP coded dimensions disagree with the stream.");

    var origin = 65536 + 4 * width;
    var canvas = !packet.IsKeyFrame && _reference != null && width == _codedWidth && height == _codedHeight
      ? (byte[])_reference.Clone() : new byte[65536 + (height + 8) * width];
    var pixelEnd = bytes.Length;
    if (_d5) {
      var declaredEnd = BinaryPrimitives.ReadUInt32LittleEndian(bytes[0x18..]);
      if (declaredEnd != 0) {
        if (declaredEnd < pixelStart || declaredEnd > bytes.Length)
          throw new InvalidDataException("CFDF D5 STEP pixel stream end is outside the resource.");
        pixelEnd = (int)declaredEnd;
      }
    }
    _ReadRaster(bytes[pixelStart..pixelEnd], canvas, origin, width, height, _bigEndian);

    var palette = _palette;
    byte[] visible;
    if (_d5) {
      palette = new byte[768];
      for (var i = 0; i < 256; ++i) {
        palette[i * 3] = bytes[0x28 + i * 4 + 2];
        palette[i * 3 + 1] = bytes[0x28 + i * 4 + 1];
        palette[i * 3 + 2] = bytes[0x28 + i * 4];
      }
      visible = canvas.AsSpan(origin, width * height).ToArray();
    } else {
      if (geometry.Length != 16 && geometry.Length != 2064)
        throw new InvalidDataException("CFDF early STEP packet lacks its dirty rectangle or palette.");
      if (geometry.Length == 2064)
        palette = _LegacyPalette(geometry[16..], _bigEndian);

      var windowWidth = (int)_Word(geometry, 8, false);
      var windowHeight = (int)_Word(geometry, 10, false);
      var x = (int)_Word(geometry, 12, false);
      var y = (int)_Word(geometry, 14, false);
      if (windowWidth <= 0 || windowHeight <= 0 || windowWidth > width || windowHeight > height
        || x + windowWidth > _width || y + windowHeight > _height)
        throw new InvalidDataException("CFDF STEP window exceeds its coded raster or visible screen.");
      visible = !packet.IsKeyFrame && _visible != null ? (byte[])_visible.Clone() : new byte[_width * _height];
      var top = Math.Clamp((short)_Word(geometry, 0, false), 0, windowHeight);
      var left = Math.Clamp((short)_Word(geometry, 2, false), 0, windowWidth);
      var bottom = Math.Clamp((short)_Word(geometry, 4, false), 0, windowHeight);
      var right = Math.Clamp((short)_Word(geometry, 6, false), 0, windowWidth);
      if (right < left || bottom < top)
        throw new InvalidDataException("CFDF STEP dirty rectangle is inverted.");
      for (var row = top; row < bottom; ++row)
        canvas.AsSpan(origin + row * width + left, right - left).CopyTo(visible.AsSpan((row + y) * _width + x + left));
    }

    _reference = canvas;
    _visible = visible;
    _codedWidth = width;
    _codedHeight = height;
    _palette = palette;
    frame = new() {
      Width = _width, Height = _height, Format = PixelFormat.Indexed8,
      PixelData = (byte[])visible.Clone(), Palette = (byte[])palette.Clone(), PaletteCount = 256,
    };
    return true;
  }

  private static void _ReadRaster(ReadOnlySpan<byte> source, byte[] canvas, int origin, int width, int height, bool bigEndian) {
    var position = 0;
    for (var row = 0; row < height; ++row) {
      var target = origin + row * width;
      var mode = _Byte(source, ref position) >> 2;
      if (mode == 1) {
        _Literal(source, ref position, canvas.AsSpan(target, width));
        continue;
      }
      if (mode == 10)
        continue;
      if (mode is >= 11 and <= 18) {
        var displacement = mode <= 14 ? mode - 15 : mode - 14;
        canvas.AsSpan(target + displacement * width, width).CopyTo(canvas.AsSpan(target, width));
        continue;
      }
      if (mode is < 2 or > 9)
        throw new InvalidDataException($"CFDF STEP row {row} has unsupported mode {mode}.");

      var reference = target + (mode <= 5 ? mode - 6 : mode - 5) * width;
      var remaining = width;
      while (remaining > 0) {
        var code = _Byte(source, ref position);
        var count = code >> 3;
        if (count == 0)
          count = 32 + _Byte(source, ref position);
        if (count > remaining)
          throw new InvalidDataException("CFDF STEP run exceeds its row.");

        switch (code & 7) {
          case 0:
            canvas[target] = _Byte(source, ref position);
            _Delta(source, ref position, canvas, target + 1, target, count - 1);
            break;
          case 1:
            _Delta(source, ref position, canvas, target, reference, count);
            break;
          case 2:
            break;
          case 3:
            _ForwardCopy(canvas, reference, target, count);
            break;
          case 4:
            canvas.AsSpan(target, count).Fill(canvas[target - 1]);
            break;
          case 5:
            _Literal(source, ref position, canvas.AsSpan(target, count));
            break;
          case 6:
            canvas.AsSpan(target, count).Fill(_Byte(source, ref position));
            break;
          case 7:
            if (source.Length - position < 2)
              throw new InvalidDataException("CFDF STEP back-reference is truncated.");
            var distance = _Word(source, position, bigEndian);
            position += 2;
            _ForwardCopy(canvas, target - distance, target, count);
            break;
        }
        target += count;
        reference += count;
        remaining -= count;
      }
    }
  }

  private static void _ForwardCopy(byte[] canvas, int from, int to, int count) {
    if (from < 0 || from > canvas.Length - count)
      throw new InvalidDataException("CFDF STEP reference is outside the padded canvas.");
    // The engine copies the odd byte, then the odd word, then dwords, each forward.
    for (var block = 1; block <= 4; block *= 2) {
      var units = block == 4 ? count / 4 : (count & block) / block;
      for (var i = 0; i < units; ++i) {
        canvas.AsSpan(from, block).CopyTo(canvas.AsSpan(to, block));
        from += block;
        to += block;
      }
    }
  }

  private static void _Delta(ReadOnlySpan<byte> source, ref int position, byte[] canvas, int target, int reference, int count) {
    var bit = 0;
    for (var i = 0; i < count; ++i) {
      var zeros = 0;
      while (zeros < 8 && !_Bit(source, ref position, ref bit))
        ++zeros;
      int delta;
      if (zeros == 8) {
        delta = 0;
        for (var n = 0; n < 8; ++n)
          delta = (delta << 1) | (_Bit(source, ref position, ref bit) ? 1 : 0);
      } else
        delta = zeros == 0 ? 0 : _Bit(source, ref position, ref bit) ? zeros : -zeros;
      canvas[target + i] = unchecked((byte)(canvas[reference + i] + delta));
    }
    if (bit != 0)
      ++position;
  }

  private static bool _Bit(ReadOnlySpan<byte> source, ref int position, ref int bit) {
    if (position >= source.Length)
      throw new InvalidDataException("CFDF STEP delta is truncated.");
    var value = (source[position] & (0x80 >> bit)) != 0;
    if (++bit == 8) {
      bit = 0;
      ++position;
    }
    return value;
  }

  private static byte _Byte(ReadOnlySpan<byte> source, ref int position) {
    if (position >= source.Length)
      throw new InvalidDataException("CFDF STEP scanline is truncated.");
    return source[position++];
  }

  private static void _Literal(ReadOnlySpan<byte> source, ref int position, Span<byte> destination) {
    if (destination.Length > source.Length - position)
      throw new InvalidDataException("CFDF STEP literal is truncated.");
    source.Slice(position, destination.Length).CopyTo(destination);
    position += destination.Length;
  }

  private static byte[] _LegacyPalette(ReadOnlySpan<byte> source, bool bigEndian) {
    if (source.Length != 2048)
      throw new InvalidDataException("CFDF STEP requires a 256-entry legacy palette.");
    var result = new byte[768];
    for (var i = 0; i < 256; ++i)
      for (var channel = 0; channel < 3; ++channel)
        result[i * 3 + channel] = (byte)(_Word(source, i * 8 + 2 + channel * 2, bigEndian) >> 8);
    if (!bigEndian) {
      result.AsSpan(0, 3).Clear();
      result.AsSpan(765, 3).Fill(255);
    }
    return result;
  }

  private static ushort _Word(ReadOnlySpan<byte> source, int offset, bool bigEndian)
    => bigEndian ? BinaryPrimitives.ReadUInt16BigEndian(source[offset..]) : BinaryPrimitives.ReadUInt16LittleEndian(source[offset..]);

  private static void _CheckDimensions(int width, int height) {
    if (width is <= 0 or > 2048 || height is <= 0 or > 2048)
      throw new InvalidDataException("CFDF STEP dimensions are outside the supported raster bounds.");
  }
}
