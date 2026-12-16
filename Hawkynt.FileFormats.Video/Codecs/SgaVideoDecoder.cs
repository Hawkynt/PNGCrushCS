using System;
using System.Buffers.Binary;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>Decodes Digital Pictures SGA tile-based PAL8 video.</summary>
/// <remarks>Adapted from FFmpeg libavcodec/sga.c, copyright (c) 2021 Paul B Mahol,
/// LGPL-2.1-or-later; see the notice and SPEC.md in Codecs/Sga.</remarks>
public sealed class SgaVideoDecoder : IVideoCodecDecoder<SgaVideoDecoder> {
  private static readonly CodecTag _Tag = CodecTag.FromCharacters("SGA ");
  private byte[] _palette = new byte[64 * 3];
  private RawImage? _previous;

  public static string CodecName => "Digital Pictures SGA Video";

  public static bool Accepts(MediaStreamInfo stream) =>
    stream.Kind == MediaStreamKind.Video && (stream.Codec.EqualsIgnoringCase(_Tag)
      || string.Equals(stream.CodecId, "sga_video", StringComparison.OrdinalIgnoreCase)
      || string.Equals(stream.CodecId, "sga", StringComparison.OrdinalIgnoreCase));

  public static SgaVideoDecoder Create(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    return new();
  }

  private SgaVideoDecoder() { }

  public bool TryDecode(CodedPacket packet, out RawImage frame) {
    var data = packet.Data.Span;
    if (data.IsEmpty) {
      frame = this._previous == null ? null! : _Copy(this._previous);
      return this._previous != null;
    }

    _Require(data.Length >= 12, "frame header");
    _Require(data.Length == BinaryPrimitives.ReadUInt16BigEndian(data[2..]) + 4, "chunk length");
    var type = data[0];
    var flags = data[8];
    var banks = (int)data[9];
    var columns = (int)data[10];
    var rows = (int)data[11];
    _Require(banks <= 4 && columns > 0 && rows > 0, "palette count or geometry");
    var mapped = (flags & 0x80) != 0;
    var shortMap = mapped && (flags & 0x20) != 0;
    var metadata = mapped ? 14 : 12;
    _Require(data.Length >= metadata, "tile count");
    var cells = columns * rows;
    var tiles = mapped ? BinaryPrimitives.ReadUInt16BigEndian(data[12..]) : cells;
    _Require(tiles > 0 && tiles <= cells, "tile count");

    var (shift, bias, swap) = type switch {
      0xC1 => (0, 0, false),
      0xC6 => (13, 0, false),
      0xC7 => (13, 1, false),
      0xC8 => (13, 0, true),
      0xC9 => (13, 1, true),
      0xCB or 0xCD or 0xE7 => (12, 1, true),
      _ => throw new NotSupportedException($"SGA frame type 0x{type:X2} is unsupported."),
    };

    var payload = data[metadata..];
    if (type != 0xC1) {
      var buffer = new byte[65536 - metadata];
      var written = 0;
      if (type == 0xE7) {
        _Require(payload.Length >= 6, "E7 segment lengths");
        var lengths = payload[..6];
        payload = payload[6..];
        for (var i = 0; i < 3; ++i) {
          var size = BinaryPrimitives.ReadUInt16BigEndian(lengths[(i * 2)..]);
          var length = size & 0x7FFF;
          _Require(payload.Length >= length, "E7 segment");
          var segment = payload[..length];
          payload = payload[length..];
          if ((size & 0x8000) != 0) {
            _Require(length <= buffer.Length - written, "E7 output size");
            segment.CopyTo(buffer.AsSpan(written));
            written += length;
          } else
            written += _Expand(segment, buffer.AsSpan(written), shift, bias);
        }
        _Require(payload.Length <= buffer.Length - written, "E7 tail");
        payload.CopyTo(buffer.AsSpan(written));
        written += payload.Length;
      } else
        written = _Expand(payload, buffer, shift, bias);

      payload = buffer.AsSpan(0, written);
    }

    var tileBytes = tiles * 32;
    var paletteBytes = banks * 18;
    var tileFirst = (flags & 4) != 0;
    var tileOffset = tileFirst ? 0 : paletteBytes;
    var paletteOffset = tileFirst ? tileBytes : 0;
    var mapOffset = paletteOffset + paletteBytes;
    var bankBits = (banks + 1) / 2;
    var mapBytes = mapped ? cells * (shortMap ? 1 : 2) : banks < 2 ? 0 : (cells * bankBits + 7) / 8;
    _Require(payload.Length >= tileOffset + tileBytes && payload.Length >= mapOffset + mapBytes, "tile or attribute data");
    _Require(payload.Length >= paletteOffset + paletteBytes, "palette data");

    var palette = (byte[])this._palette.Clone();
    for (var bank = 0; bank < banks; ++bank)
      for (var channel = 0; channel < 3; ++channel)
        for (var index = 0; index < 16; ++index) {
          var value = 0;
          for (var bit = 0; bit < 3; ++bit) {
            var position = (channel * 3 + bit) * 16 + 15 - index;
            value |= _Bit(payload.Slice(paletteOffset + bank * 18, 18), position) << bit;
          }
          palette[(bank * 16 + index) * 3 + channel] = (byte)(value * 36);
        }

    var width = columns * 8;
    var height = rows * 8;
    var pixels = new byte[width * height];
    var tileData = payload.Slice(tileOffset, tileBytes);
    var map = shortMap ? payload[mapOffset..] : payload.Slice(mapOffset, mapBytes);
    var mapPosition = 0;
    var nextTile = 0;
    for (var cell = 0; cell < cells; ++cell) {
      var tile = cell;
      var bank = 0;
      var flipX = false;
      var flipY = false;
      if (mapped) {
        _Require(mapPosition < map.Length, "tile attribute");
        var first = map[mapPosition];
        if (shortMap && (first & 0x80) != 0) {
          if ((first & 0x1F) != 0)
            throw new NotSupportedException("SGA compressed tile-map entry uses undocumented low five bits.");
          _Require(nextTile < tiles, "sequential tile index");
          tile = nextTile++;
          bank = (first >> 5) & 3;
          ++mapPosition;
        } else {
          _Require(map.Length - mapPosition >= 2, "raw tile attribute");
          var entry = BinaryPrimitives.ReadUInt16BigEndian(map[mapPosition..]);
          mapPosition += 2;
          tile = Math.Clamp((entry & 511) - 1, 0, tiles - 1);
          bank = (entry >> 13) & 3;
          flipX = (entry & 0x800) != 0;
          flipY = (entry & 0x1000) != 0;
        }
      } else if (mapBytes != 0) {
        for (var bit = 0; bit < bankBits; ++bit)
          bank = (bank << 1) | _Bit(map, cell * bankBits + bit);
      }

      for (var y = 0; y < 8; ++y)
        for (var x = 0; x < 8; ++x) {
          var sy = flipY ? 7 - y : y;
          var sx = flipX ? 7 - x : x;
          if (swap && (sy & 1) != 0)
            sx ^= 1;
          var packed = tileData[tile * 32 + sy * 4 + sx / 2];
          var index = (sx & 1) == 0 ? packed >> 4 : packed & 15;
          pixels[(cell / columns * 8 + y) * width + cell % columns * 8 + x] = (byte)(bank * 16 + index);
        }
    }

    frame = new() { Width = width, Height = height, Format = PixelFormat.Indexed8, PixelData = pixels, Palette = palette, PaletteCount = 64 };
    this._palette = (byte[])palette.Clone();
    this._previous = _Copy(frame);
    return true;
  }

  private static RawImage _Copy(RawImage frame) => new() {
    Width = frame.Width, Height = frame.Height, Format = frame.Format,
    PixelData = (byte[])frame.PixelData.Clone(), Palette = (byte[])frame.Palette!.Clone(), PaletteCount = frame.PaletteCount,
  };

  private static int _Bit(ReadOnlySpan<byte> bytes, int position) =>
    (bytes[position / 8] >> (7 - position % 8)) & 1;

  private static int _Expand(ReadOnlySpan<byte> source, Span<byte> target, int shift, int bias) {
    var written = 0;
    while (source.Length >= 2) {
      var flags = BinaryPrimitives.ReadUInt16BigEndian(source);
      source = source[2..];
      for (var bit = 15; bit >= 0; --bit) {
        _Require(source.Length >= 2, "LZSS word");
        var word = BinaryPrimitives.ReadUInt16BigEndian(source);
        var literal = (flags & (1 << bit)) == 0;
        if (literal) {
          _Require(target.Length - written >= 2, "LZSS literal output");
          source[..2].CopyTo(target[written..]);
          written += 2;
        }
        source = source[2..];
        if (literal)
          continue;
        if (word == 0) {
          _Require(source.Length <= target.Length - written, "LZSS tail");
          source.CopyTo(target[written..]);
          return written + source.Length;
        }

        var count = ((word >> shift) + bias) * 2;
        var distance = Math.Max(1, word & ((1 << shift) - 1));
        _Require(distance <= written && count <= target.Length - written, "LZSS reference");
        for (var i = 0; i < count; ++i) {
          target[written] = target[written - distance];
          ++written;
        }
      }
    }

    throw new InvalidDataException("SGA LZSS data has no terminator.");
  }

  private static void _Require(bool condition, string field) {
    if (!condition)
      throw new InvalidDataException($"SGA invalid or truncated {field}.");
  }
}
