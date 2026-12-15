using System;
using System.Buffers.Binary;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>Decodes Caimans 2.2 GBA video records into a 240x160 BGR picture.</summary>
/// <remarks>
/// Adapted from mobipeg's libavcodec/caimans22dec.c, copyright (c) 2026 the FFmpeg
/// developers, LGPL-2.1-or-later (see the upstream LICENSE.md). Distributed here
/// under LGPL-3.0-or-later. See Caimans22.md for the packet contract and evidence.
/// </remarks>
public sealed class Caimans22VideoDecoder : IVideoCodecDecoder<Caimans22VideoDecoder> {

  internal const int Width = 240;
  internal const int Height = 160;
  internal const int DisplayY = 28;
  internal const string Id = "caimans22";
  private byte[] _simple = new byte[256 * 6];
  private byte[] _complex = new byte[256 * 6];
  private byte[] _picture = new byte[Width * Height * 3];
  private bool _hasPicture;

  public static string CodecName => "Caimans 2.2 GBA Video";

  public static bool Accepts(MediaStreamInfo stream)
    => stream.Kind == MediaStreamKind.Video && stream.Codec == CodecTag.None
      && string.Equals(stream.CodecId, Id, StringComparison.Ordinal);

  internal static void ValidateStream(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    if (!Accepts(stream))
      throw new NotSupportedException("Caimans 2.2 requires the explicit caimans22 stream identifier, not a FourCC or Pro stream.");
    if (stream.Width != Width || stream.Height != Height || stream.BitsPerPixel is not (0 or 15 or 16 or 24))
      throw new NotSupportedException("Caimans 2.2 requires the 240x160 GBA display and 15-bit colour.");
    if (!stream.CodecPrivateData.IsEmpty)
      throw new NotSupportedException("Caimans 2.2 does not use external codebook configuration.");
  }

  public static Caimans22VideoDecoder Create(MediaStreamInfo stream) {
    ValidateStream(stream);
    return new();
  }

  public bool TryDecode(CodedPacket packet, out RawImage frame) {
    var data = packet.Data.Span;
    if (data.IsEmpty) {
      _Require(this._hasPicture, "repeat before an intra picture");
      frame = this._Snapshot();
      return true;
    }

    _Require(data.Length >= 22, "truncated record header");
    _Require(((data[1] << 16) | (data[2] << 8) | data[3]) == data.Length, "record length");
    if (data[11] is not (0x10 or 0x11))
      throw new NotSupportedException($"Caimans 2.2 record type 0x{data[11]:X2} is unsupported.");

    var key = data[11] == 0x10;
    _Require(key || this._hasPicture, "inter record before an intra picture");
    var codedHeight = BinaryPrimitives.ReadUInt16LittleEndian(data[18..]);
    var codedWidth = BinaryPrimitives.ReadUInt16LittleEndian(data[20..]);
    _Require(codedWidth == Width && codedHeight is > 0 and <= Height - DisplayY && codedHeight % 4 == 0, "coded geometry");
    var end = 10 + BinaryPrimitives.ReadUInt16LittleEndian(data[12..]);
    _Require(end >= 22 && end <= data.Length, "subrecord region length");

    // Work on a private candidate; a malformed packet must not poison future deltas.
    var simple = key ? new byte[256 * 6] : (byte[])this._simple.Clone();
    var complex = key ? new byte[256 * 6] : (byte[])this._complex.Clone();
    var picture = key ? new byte[Width * Height * 3] : (byte[])this._picture.Clone();

    for (var pos = 22; pos < end;) {
      _Require(end - pos >= 4, "truncated subrecord header");
      var tag = BinaryPrimitives.ReadUInt16LittleEndian(data[pos..]);
      var length = BinaryPrimitives.ReadUInt16LittleEndian(data[(pos + 2)..]);
      _Require(length >= 4 && length <= end - pos, "subrecord length");
      var payload = data.Slice(pos + 4, length - 4);
      switch (tag) {
        case 0x2000:
        case 0x2100:
          _ReadCodebook(payload, complex, tag == 0x2100);
          break;
        case 0x2200:
        case 0x2300:
          _ReadCodebook(payload, simple, tag == 0x2300);
          break;
        case 0x3000:
        case 0x8000:
        case 0x3100:
        case 0x8100:
        case 0x3200:
        case 0x8200:
          _ReadRaster(payload, tag & 0x0F00, codedHeight, simple, complex, picture);
          break;
        default:
          throw new NotSupportedException($"Caimans 2.2 subrecord 0x{tag:X4} is unsupported.");
      }
      pos += length;
    }

    this._simple = simple;
    this._complex = complex;
    this._picture = picture;
    this._hasPicture = true;
    frame = this._Snapshot();
    return true;
  }

  private RawImage _Snapshot() => new() {
    Width = Width, Height = Height, Format = PixelFormat.Bgr24, PixelData = (byte[])this._picture.Clone()
  };

  private static void _ReadCodebook(ReadOnlySpan<byte> data, Span<byte> book, bool sparse) {
    if (!sparse) {
      _Require(data.Length % 6 == 0 && data.Length <= book.Length, "dense codebook length");
      data.CopyTo(book);
      return;
    }

    var slot = 0;
    while (!data.IsEmpty) {
      _Require(data.Length >= 4 && slot <= 224, "sparse codebook mask");
      var mask = BinaryPrimitives.ReadUInt32LittleEndian(data);
      data = data[4..];
      for (var bit = 31; bit >= 0; --bit, ++slot) {
        if ((mask & (1u << bit)) == 0)
          continue;
        _Require(data.Length >= 6, "truncated codebook cell");
        data[..6].CopyTo(book[(slot * 6)..]);
        data = data[6..];
      }
    }
  }

  private static void _ReadRaster(ReadOnlySpan<byte> data, int mode, int height,
    ReadOnlySpan<byte> simple, ReadOnlySpan<byte> complex, Span<byte> picture) {
    var cursor = new RasterCursor(data);
    var tiles = Width / 4 * (height / 4);
    for (var tile = 0; tile < tiles; ++tile) {
      if (mode == 0x200 ? !cursor.HasBytes : !cursor.HasFlags)
        break;

      if (mode == 0x100 && !cursor.Flag())
        continue;

      var detailed = mode != 0x200 && cursor.Flag();
      var x = tile % (Width / 4) * 4;
      var y = DisplayY + tile / (Width / 4) * 4;
      var shared = detailed ? 0 : cursor.Index();
      for (var quadrant = 0; quadrant < 4; ++quadrant) {
        var cell = detailed ? complex.Slice(cursor.Index() * 6, 6) : simple.Slice(shared * 6, 6);
        for (var pixel = 0; pixel < 4; ++pixel) {
          var px = x + (quadrant & 1) * 2 + (pixel & 1);
          var py = y + (quadrant >> 1) * 2 + (pixel >> 1);
          _Paint(picture.Slice((py * Width + px) * 3, 3), cell[detailed ? pixel : quadrant],
            unchecked((sbyte)cell[4]), unchecked((sbyte)cell[5]), pixel is 0 or 3 ? 2 : 5);
        }
      }
    }
  }

  private static void _Paint(Span<byte> bgr, int y, int d1, int d2, int threshold) {
    bgr[0] = _Quantize(y + 2 * d1, threshold);
    bgr[1] = _Quantize(y - d2 - ((d1 + 1) >> 1), threshold);
    bgr[2] = _Quantize(y + 2 * d2, threshold);
  }

  private static byte _Quantize(int sample, int threshold) {
    var value = Math.Clamp((sample >> 3) + ((sample & 7) > threshold ? 1 : 0), 0, 31);
    return (byte)((value << 3) | (value >> 2));
  }

  private ref struct RasterCursor(ReadOnlySpan<byte> data) {
    private ReadOnlySpan<byte> _remaining = data;
    private uint _mask;
    private int _bits;

    public readonly bool HasBytes => !this._remaining.IsEmpty;
    public readonly bool HasFlags => this._bits != 0 || this.HasBytes;

    public bool Flag() {
      if (this._bits == 0) {
        _Require(this._remaining.Length >= 4, "truncated raster mask");
        this._mask = BinaryPrimitives.ReadUInt32LittleEndian(this._remaining);
        this._remaining = this._remaining[4..];
        this._bits = 32;
      }
      var set = (this._mask & 0x80000000u) != 0;
      this._mask <<= 1;
      --this._bits;
      return set;
    }

    public byte Index() {
      _Require(this.HasBytes, "truncated raster index");
      var index = this._remaining[0];
      this._remaining = this._remaining[1..];
      return index;
    }
  }

  private static void _Require(bool condition, string field) {
    if (!condition)
      throw new InvalidDataException($"Invalid Caimans 2.2 {field}.");
  }
}
