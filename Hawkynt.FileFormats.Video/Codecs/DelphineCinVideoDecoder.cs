using System;
using System.Buffers.Binary;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>Decodes Delphine Software CIN paletted video, including additive delta pictures.</summary>
/// <remarks>
/// Adapted from FFmpeg libavcodec/dsicinvideo.c, copyright (c) 2006 Gregory Montoir,
/// LGPL-2.1-or-later. See Codecs/DelphineCin/SPEC.md for packet framing and error handling.
/// </remarks>
public sealed class DelphineCinVideoDecoder : IVideoCodecDecoder<DelphineCinVideoDecoder> {

  internal static readonly CodecTag Tag = CodecTag.FromCharacters("DSIV");
  internal const string Id = "dsicinvideo";

  private readonly int _width;
  private readonly int _height;
  private byte[] _previous;
  private byte[] _current;
  private byte[] _palette = new byte[768];
  private bool _hasFrame;

  private DelphineCinVideoDecoder(int width, int height) {
    this._width = width;
    this._height = height;
    this._previous = new byte[width * height];
    this._current = new byte[width * height];
  }

  public static string CodecName => "Delphine Software CIN video";

  public static bool Accepts(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    return stream.Kind == MediaStreamKind.Video &&
      (stream.Codec.EqualsIgnoringCase(Tag) || string.Equals(stream.CodecId, Id, StringComparison.OrdinalIgnoreCase));
  }

  internal static void ValidateGeometry(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    if (stream.Kind != MediaStreamKind.Video || stream.BitsPerPixel is not (0 or 8))
      throw new NotSupportedException("Delphine CIN requires PAL8 video.");
    if (stream.Width is <= 0 or > ushort.MaxValue || stream.Height is <= 0 or > ushort.MaxValue ||
        (long)stream.Width * stream.Height > 16_777_216)
      throw new NotSupportedException($"Delphine CIN picture size {stream.Width}x{stream.Height} exceeds the supported bounds.");
  }

  public static DelphineCinVideoDecoder Create(MediaStreamInfo stream) {
    ValidateGeometry(stream);
    return new(stream.Width, stream.Height);
  }

  public bool TryDecode(CodedPacket packet, out RawImage frame) {
    var data = packet.Data.Span;
    if (data.IsEmpty) {
      if (!this._hasFrame)
        throw new InvalidDataException("Delphine CIN repeat has no previous picture.");
      frame = this._Picture();
      return true;
    }

    _Require(data.Length >= 4, "packet prefix");
    var layout = data[0];
    if (layout is not (0 or 1))
      throw new NotSupportedException($"Unknown Delphine CIN palette layout {layout}.");
    var count = BinaryPrimitives.ReadUInt16LittleEndian(data[1..]);
    var mode = data[3];
    data = data[4..];
    _Require(layout != 0 || count <= 256, "consecutive palette count");
    _Require(data.Length >= count * (3 + layout), "palette entries");
    var palette = (byte[])this._palette.Clone();
    for (var i = 0; i < count; ++i) {
      var index = layout == 0 ? i : data[0];
      if (layout != 0)
        data = data[1..];
      palette[index * 3] = data[2];
      palette[index * 3 + 1] = data[1];
      palette[index * 3 + 2] = data[0];
      data = data[3..];
    }

    // Work on a private copy so rejected packets cannot alter either reference bitmap.
    var bitmap = (byte[])this._current.Clone();
    int written;
    switch (mode) {
      case 9:
      case 34:
        written = _DecodeRle(data, bitmap);
        break;
      case 35:
      case 36:
        var intermediate = new byte[bitmap.Length];
        var length = _DecodeNibbles(data, intermediate);
        written = _DecodeRle(intermediate.AsSpan(0, length), bitmap);
        break;
      case 37:
        written = _DecodeNibbles(data, bitmap);
        // FFmpeg keeps whatever the reference bitmap held past a short picture, refusing only one
        // under its default damage threshold of 95 percent.
        _Require(written > 0 && written >= bitmap.Length - 95 * bitmap.Length / 100, "nibble-coded picture");
        break;
      case 38:
      case 39:
        written = _DecodeLzss(data, bitmap);
        break;
      default:
        throw new NotSupportedException($"Unknown Delphine CIN bitmap mode {mode}.");
    }

    _Require(mode == 37 || (written >= bitmap.Length / 10 && written > 0), "bitmap data");
    if (mode is 34 or 36 or 39)
      for (var i = 0; i < bitmap.Length; ++i)
        bitmap[i] = unchecked((byte)(bitmap[i] + this._previous[i]));

    this._current = this._previous;
    this._previous = bitmap;
    this._palette = palette;
    this._hasFrame = true;
    frame = this._Picture();
    return true;
  }

  private RawImage _Picture() {
    var pixels = new byte[this._previous.Length];
    for (var y = 0; y < this._height; ++y)
      this._previous.AsSpan(y * this._width, this._width)
        .CopyTo(pixels.AsSpan((this._height - y - 1) * this._width, this._width));
    return new() {
      Width = this._width, Height = this._height, Format = PixelFormat.Indexed8,
      PixelData = pixels, Palette = (byte[])this._palette.Clone(), PaletteCount = 256,
    };
  }

  private static int _DecodeRle(ReadOnlySpan<byte> source, Span<byte> target) {
    var pos = 0;
    // As in FFmpeg, a lone trailing byte cannot start a command and is ignored.
    while (source.Length > 1 && pos < target.Length) {
      var control = source[0];
      source = source[1..];
      var repeat = (control & 128) != 0;
      var count = (control & 127) + 1;
      var take = Math.Min(count, target.Length - pos);
      _Require(source.Length >= (repeat ? 1 : count), "RLE operand");
      if (repeat) {
        target.Slice(pos, take).Fill(source[0]);
        source = source[1..];
      } else {
        source[..take].CopyTo(target[pos..]);
        source = source[count..];
      }
      pos += take;
    }
    return pos;
  }

  private static int _DecodeNibbles(ReadOnlySpan<byte> source, Span<byte> target) {
    _Require(source.Length >= 15, "nibble table");
    var table = source[..15];
    source = source[15..];
    var pos = 0;
    var at = 0;
    // An escape in the last byte takes its operand from the byte after the packet. FFmpeg reads that
    // byte from its zeroed input padding, and real files (INTRO.CIN) end that way, so read it as zero.
    while (at < source.Length && pos < target.Length) {
      int code = source[at++];
      if (code >> 4 == 15) {
        int next = at < source.Length ? source[at] : 0;
        ++at;
        target[pos++] = (byte)((code << 4) | (next >> 4));
        code = next;
      } else
        target[pos++] = table[code >> 4];
      if (pos == target.Length)
        break;

      code &= 15;
      if (code == 15) {
        target[pos++] = at < source.Length ? source[at] : (byte)0;
        ++at;
      } else
        target[pos++] = table[code];
    }
    return pos;
  }

  private static int _DecodeLzss(ReadOnlySpan<byte> source, Span<byte> target) {
    var pos = 0;
    while (!source.IsEmpty && pos < target.Length) {
      var flags = source[0];
      source = source[1..];
      for (var bit = 0; bit < 8 && !source.IsEmpty && pos < target.Length; ++bit) {
        if ((flags & (1 << bit)) != 0) {
          target[pos++] = source[0];
          source = source[1..];
          continue;
        }
        _Require(source.Length >= 2, "LZSS operand");
        var word = BinaryPrimitives.ReadUInt16LittleEndian(source);
        source = source[2..];
        var distance = (word >> 4) + 1;
        _Require(distance <= pos, "LZSS distance");
        var count = Math.Min((word & 15) + 2, target.Length - pos);
        for (var i = 0; i < count; ++i, ++pos)
          target[pos] = target[pos - distance];
      }
    }
    return pos;
  }

  private static void _Require(bool condition, string field) {
    if (!condition)
      throw new InvalidDataException($"Invalid or truncated Delphine CIN {field}.");
  }
}
