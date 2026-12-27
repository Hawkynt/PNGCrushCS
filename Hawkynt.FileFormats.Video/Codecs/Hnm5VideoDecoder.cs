using System;
using System.Buffers.Binary;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>Decodes the indexed HNM5 picture and palette packets carried by Cryo UBB2.</summary>
/// <remarks>Wire semantics and factual tables: MultimediaWiki UBB; see ubb2-format.md.
/// Palette expansion and alternating zero-initialised buffers follow the documented playback behaviour.</remarks>
public sealed class Hnm5VideoDecoder : IVideoCodecDecoder<Hnm5VideoDecoder> {

  private static readonly CodecTag _Tag = CodecTag.FromCharacters("hnm5");
  private readonly int _width;
  private readonly int _height;
  private byte[] _reference;
  private byte[] _work;
  private byte[] _palette = new byte[768];
  private bool _deferredPicture;

  // Width indices 0..15 are identical for all band heights; remaining indices are wire constants.
  private static ReadOnlySpan<byte> _Wide2 => [18, 20, 22, 24, 26, 28, 30, 32, 34, 36, 38, 40, 44, 48, 52, 56];
  private static ReadOnlySpan<byte> _Wide3 => [17, 18, 19, 20, 22, 24, 26, 28, 30, 32, 34, 36, 38, 40, 42, 44];
  private static ReadOnlySpan<byte> _Wide4 => [17, 18, 19, 20, 21, 22, 23, 24, 25, 26, 28, 30, 32, 34, 36, 38];

  private Hnm5VideoDecoder(int width, int height) {
    this._width = width;
    this._height = height;
    this._reference = new byte[width * height];
    this._work = new byte[width * height];
  }

  public static string CodecName => "Cryo HNM5";

  public static bool Accepts(MediaStreamInfo stream)
    => stream.Kind == MediaStreamKind.Video && stream.Codec.EqualsIgnoringCase(_Tag);

  public static Hnm5VideoDecoder Create(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    if (!Accepts(stream) || stream.BitsPerPixel is not (0 or 8))
      throw new NotSupportedException("HNM5 requires an eight-bit indexed video stream.");
    if (stream.Width <= 0 || stream.Height <= 0 || (long)stream.Width * stream.Height > 64 * 1024 * 1024)
      throw new InvalidDataException("HNM5 raster dimensions are invalid or exceed 64 Mi pixels.");
    return new(stream.Width, stream.Height);
  }

  public bool TryDecode(CodedPacket packet, out RawImage frame) {
    var descriptor = packet.ContainerPrivateData.Span;
    if (descriptor.Length is not (5 or 6 or 14))
      throw new InvalidDataException("HNM5 requires an IV or PL packet descriptor.");
    if (descriptor.Slice(1, 2).SequenceEqual("PL"u8)) {
      this._UpdatePalette(packet.Data.Span);
      if (descriptor.Length > 5 && descriptor[5] == 2 && this._deferredPicture) {
        this._deferredPicture = false;
        frame = this._Snapshot();
        return true;
      }
      frame = null!;
      return false;
    }
    if (!descriptor.Slice(1, 2).SequenceEqual("IV"u8))
      throw new NotSupportedException("HNM5 picture decoder accepts IV and PL packets only.");

    if (this._deferredPicture)
      throw new InvalidDataException("HNM5 deferred picture is missing its final palette update.");
    this._ReadPicture(packet.Data.Span);
    (this._reference, this._work) = (this._work, this._reference);
    if (descriptor.Length > 5 && descriptor[5] == 1) {
      this._deferredPicture = true;
      frame = null!;
      return false;
    }
    frame = this._Snapshot();
    return true;
  }

  private RawImage _Snapshot() => new() {
    Width = this._width, Height = this._height, Format = PixelFormat.Indexed8,
    PixelData = (byte[])this._reference.Clone(), Palette = (byte[])this._palette.Clone(), PaletteCount = 256,
  };

  private void _UpdatePalette(ReadOnlySpan<byte> input) {
    var next = (byte[])this._palette.Clone();
    var at = 0;
    while (at < input.Length) {
      var start = _Byte(input, ref at);
      var count = _Byte(input, ref at);
      if (start == 255 && count == 255)
        break;
      var entries = count == 0 ? 256 : count;
      if (start + entries > 256 || input.Length - at < entries * 3)
        throw new InvalidDataException("HNM5 palette range exceeds the palette or packet.");
      for (var i = 0; i < entries * 3; ++i) {
        var component = input[at++];
        if (component > 63)
          throw new InvalidDataException("HNM5 palette components must fit six bits.");
        next[start * 3 + i] = ChannelScaling.Expand6(component);
      }
    }
    this._palette = next;
  }

  private static int _Byte(ReadOnlySpan<byte> input, ref int at) {
    if (at >= input.Length)
      throw new InvalidDataException("HNM5 picture or palette operand is truncated.");
    return input[at++];
  }

  private static int _BandHeight(int mode) => mode switch {
    >= 2 and <= 4 => mode,
    >= 5 and <= 7 => mode - 3,
    >= 8 and <= 31 => 1 + mode / 8,
    >= 32 and <= 47 => 2 + (mode - 32) / 8,
    _ => throw new InvalidDataException($"Invalid HNM5 band mode {mode}."),
  };

  private int _Displacement(int mode, ReadOnlySpan<byte> input, ref int at) {
    if (mode <= 4 || mode is 32 or 40) {
      if (input.Length - at < 2)
        throw new InvalidDataException("Truncated HNM5 absolute displacement.");
      var value = BinaryPrimitives.ReadUInt16LittleEndian(input[at..]);
      at += 2;
      return value - (mode < 32 ? 32768 : 65536);
    }

    var (bits, xBase, yBase) = mode switch {
      <= 7 => (4, -8, -8),
      < 32 => ((mode & 7) switch {
        0 => (4, -2, -8), 1 => (4, -14, -8),
        2 => (4, -8, -2), 3 => (4, -8, -14),
        4 => (4, -2, -2), 5 => (4, -14, -2),
        6 => (4, -2, -14), _ => (4, -14, -14),
      }),
      _ => ((mode & 7) switch {
        1 => (5, -16, -8), 2 => (4, -8, -16),
        3 => (4, -24, -16), 4 => (4, 8, -16),
        5 => (3, -4, -32), 6 => (3, -12, -32), _ => (3, 4, -32),
      }),
    };
    var packed = _Byte(input, ref at);
    return ((packed >> bits) + yBase) * this._width + (packed & ((1 << bits) - 1)) + xBase;
  }

  private static int _ColumnWidth(int height, int index) {
    if (index < 16)
      return index + 1;
    return (height switch { 2 => _Wide2, 3 => _Wide3, _ => _Wide4 })[index - 16];
  }

  private void _ReadPicture(ReadOnlySpan<byte> input) {
    var at = 0;
    var x = 0;
    var y = 0;
    var mode = 0;
    var height = 0;

    while (at < input.Length) {
      var op = _Byte(input, ref at);
      var sub = op == 0xe0 ? _Byte(input, ref at) : -1;
      if (sub > 0) {
        if (sub == 1)
          return;
        if (height != 0) {
          if (x != this._width)
            throw new InvalidDataException("HNM5 band mode changed before the row boundary.");
          y += height;
          x = 0;
        }
        mode = sub;
        height = _BandHeight(mode);
        if (height > this._height - y)
          throw new InvalidDataException("HNM5 band extends beyond the picture.");
        continue;
      }

      if (height == 0)
        throw new InvalidDataException("HNM5 column precedes its band mode.");

      var columns = op switch {
        0x20 or 0xe0 => _Byte(input, ref at) + 1,
        0x60 => 1,
        0xa0 => _Byte(input, ref at) + 2,
        _ => _ColumnWidth(height, op & 31),
      };
      if (columns > this._width - x)
        throw new InvalidDataException("HNM5 column extends beyond its band.");

      var origin = y * this._width + x;
      if (op == 0x20) {
        for (var row = 0; row < height; ++row) {
          var offset = origin + row * this._width;
          this._reference.AsSpan(offset, columns).CopyTo(this._work.AsSpan(offset, columns));
        }
      } else if (op is 0x60 or 0xa0) {
        for (var col = 0; col < columns; ++col)
          for (var row = 0; row < height; ++row)
            this._work[origin + row * this._width + col] = (byte)_Byte(input, ref at);
      } else if (op == 0xe0) {
        var value = (byte)_Byte(input, ref at);
        for (var row = 0; row < height; ++row)
          this._work.AsSpan(origin + row * this._width, columns).Fill(value);
      } else {
        var source = (long)origin + this._Displacement(mode, input, ref at);
        var buffer = mode < 32 ? this._reference : this._work;
        var transpose = (op & 128) != 0;
        var horizontal = (op & 32) == 0 ? 1 : -1;
        var vertical = (op & 64) == 0 ? 1 : -1;
        var dx = horizontal * (transpose ? this._width : 1);
        var dy = vertical * (transpose ? 1 : this._width);
        for (var row = 0; row < height; ++row)
          for (var col = 0; col < columns; ++col) {
            var index = source + row * dy + col * dx;
            if (index < 0 || index >= buffer.Length)
              throw new InvalidDataException("HNM5 motion source lies outside the raster.");
            this._work[origin + row * this._width + col] = buffer[(int)index];
          }
      }
      x += columns;
    }
    throw new InvalidDataException("HNM5 picture has no end marker.");
  }
}
