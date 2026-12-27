using System;
using System.Buffers.Binary;
using System.IO;
using FileFormat.Codecs.Hnm;
using FileFormat.Core;
using FileFormat.Hnm;

namespace FileFormat.Codecs;

/// <summary>Decodes the documented Cryo HNM0 and HNM1 indexed raster profiles.</summary>
/// <remarks>Palette and canvas state persist between packets. Game-side palette effects and
/// timing are not part of this decoder. The default initial canvas and palette are zero;
/// callers reconstructing an in-game sequence can supply the inherited state explicitly.</remarks>
public sealed class HnmVideoDecoder : IVideoCodecDecoder<HnmVideoDecoder> {

  private const int _WIDTH = 320;
  private const int _HEIGHT = 200;
  private const int _PIXELS = _WIDTH * _HEIGHT;
  private readonly bool _versionOne;
  private byte[] _canvas;
  private byte[] _palette;
  private byte[] _auxiliary = new byte[65536];

  private HnmVideoDecoder(bool versionOne, byte[] canvas, byte[] palette) {
    this._versionOne = versionOne;
    this._canvas = canvas;
    this._palette = palette;
  }

  public static string CodecName => "Cryo HNM0/HNM1";

  public static bool Accepts(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    return stream.Kind == MediaStreamKind.Video &&
      (stream.Codec.EqualsIgnoringCase(HnmContainer.Hnm0) || stream.Codec.EqualsIgnoringCase(HnmContainer.Hnm1));
  }

  public static HnmVideoDecoder Create(MediaStreamInfo stream) => Create(stream, [], []);

  /// <summary>Creates a decoder with optional inherited 6-bit RGB palette and indexed canvas.</summary>
  public static HnmVideoDecoder Create(MediaStreamInfo stream, ReadOnlySpan<byte> inheritedPalette, ReadOnlySpan<byte> inheritedCanvas) {
    if (!Accepts(stream))
      throw new NotSupportedException("The stream is not Cryo HNM0 or HNM1 video.");
    if (stream.Width != _WIDTH || stream.Height != _HEIGHT || stream.BitsPerPixel is not (0 or 8))
      throw new NotSupportedException("Early Cryo HNM requires a 320x200 indexed canvas.");
    if (inheritedPalette.Length is not (0 or 768) || inheritedCanvas.Length is not (0 or _PIXELS))
      throw new ArgumentException("Inherited HNM state must contain 768 palette bytes and 64000 pixels, or be empty.");

    var versionOne = stream.Codec.EqualsIgnoringCase(HnmContainer.Hnm1);
    var palette = new byte[768];
    inheritedPalette.CopyTo(palette);
    HnmContainer.ApplyPaletteBlock(stream.CodecPrivateData.Span, palette, versionOne);
    _ValidatePalette(palette);
    var canvas = new byte[versionOne ? _PIXELS : 65536];
    inheritedCanvas.CopyTo(canvas);
    return new(versionOne, canvas, palette);
  }

  public bool TryDecode(CodedPacket packet, out RawImage frame) {
    var data = packet.Data.Span;
    if (this._versionOne && data.IsEmpty && packet.ContainerPrivateData.IsEmpty) {
      frame = null!;
      return false;
    }

    // Work on snapshots so a malformed packet cannot corrupt subsequent decoding.
    var canvas = (byte[])this._canvas.Clone();
    var palette = (byte[])this._palette.Clone();
    var auxiliary = this._auxiliary;
    if (this._versionOne) {
      HnmContainer.ApplyPacketPalette(packet.ContainerPrivateData.Span, palette);
      _ValidatePalette(palette);
      if (!data.IsEmpty)
        _DecodeOne(data, canvas);
    } else {
      if (data.Length >= 2 && (BinaryPrimitives.ReadUInt16LittleEndian(data) & 0x0200) != 0)
        auxiliary = (byte[])auxiliary.Clone();
      _DecodeZero(data, canvas, auxiliary);
    }

    var rgb = new byte[768];
    for (var i = 0; i < rgb.Length; ++i)
      rgb[i] = ChannelScaling.Expand6(palette[i]);

    this._canvas = canvas;
    this._palette = palette;
    this._auxiliary = auxiliary;
    frame = new() {
      Width = _WIDTH,
      Height = _HEIGHT,
      Format = PixelFormat.Indexed8,
      PixelData = canvas.AsSpan(0, _PIXELS).ToArray(),
      Palette = rgb,
      PaletteCount = 256,
    };
    return true;
  }

  private static void _ValidatePalette(ReadOnlySpan<byte> palette) {
    foreach (var component in palette)
      if (component > 63)
        throw new NotSupportedException("Early Cryo HNM palette components outside the six-bit VGA range are unsupported.");
  }

  private static void _ValidateMode(byte mode) {
    if (mode is not (0xFE or 0xFF))
      throw new NotSupportedException($"HNM raster mode 0x{mode:X2} is unsupported.");
  }

  private static void _DecodeZero(ReadOnlySpan<byte> data, Span<byte> canvas, Span<byte> auxiliary) {
    if (data.Length < 4)
      throw new InvalidDataException("HNM0 raster header is truncated.");
    var word = BinaryPrimitives.ReadUInt16LittleEndian(data);
    var width = word & 511;
    var height = data[2];
    if (height == 0)
      return;
    if (width == 0)
      throw new InvalidDataException("HNM0 raster has zero width.");
    var mode = data[3];
    _ValidateMode(mode);
    if ((word & 0x1C00) != 0)
      throw new NotSupportedException($"HNM0 raster flags 0x{word & 0xFE00:X4} are unsupported.");

    ReadOnlySpan<byte> coordinates;
    if ((word & 0x0200) != 0) {
      if (data.Length < 10)
        throw new InvalidDataException("HNM0 compressed raster preamble is truncated.");
      var input = new HnmRasterInput(data[10..]);
      if (HnmRaster.ExpandLz(ref input, auxiliary, true) < 4)
        throw new InvalidDataException("HNM0 compressed raster has no coordinates.");
      coordinates = auxiliary;
    } else {
      if (data.Length < 8)
        throw new InvalidDataException("HNM0 raster coordinates are truncated.");
      coordinates = data[4..];
    }

    var x = BinaryPrimitives.ReadUInt16LittleEndian(coordinates);
    var y = Math.Min((int)BinaryPrimitives.ReadUInt16LittleEndian(coordinates[2..]), 199);
    var source = coordinates[4..];
    var rle = (word & 0x8000) != 0;
    var reverseX = rle && (word & 0x4000) != 0;
    var reverseY = rle && (word & 0x2000) != 0;
    if (rle)
      source = HnmRaster.ExpandRows(source, width, height, reverseX);
    if (source.Length < width * height)
      throw new InvalidDataException("HNM0 raster pixels are truncated.");

    for (var row = 0; row < height; ++row) {
      var targetY = y + (reverseY ? height - 1 - row : row);
      for (var column = 0; column < width; ++column) {
        var index = source[row * width + column];
        if (mode == 0xFF && index == 0)
          continue;
        var targetX = x + (reverseX ? width - 1 - column : column);
        canvas[(targetY * _WIDTH + targetX) & 65535] = index;
      }
    }
  }

  private static void _DecodeOne(ReadOnlySpan<byte> data, Span<byte> canvas) {
    if (data.Length < 4)
      throw new InvalidDataException("HNM1 raster header is truncated.");
    var word = BinaryPrimitives.ReadUInt16LittleEndian(data);
    var width = word & 511;
    var height = data[2];
    if (width == 0 || height == 0) {
      if (data.Length != 4)
        throw new InvalidDataException("HNM1 unchanged raster has unexpected data.");
      return;
    }
    if (width > _WIDTH || height > _HEIGHT)
      throw new InvalidDataException("HNM1 raster exceeds the indexed viewport.");
    var mode = data[3];
    _ValidateMode(mode);
    if ((word & ~0x87FF) != 0)
      throw new NotSupportedException($"HNM1 raster flags 0x{word & 0xFE00:X4} are unsupported.");

    ReadOnlySpan<byte> body = data[4..];
    if ((word & 0x0600) != 0)
      body = HnmRaster.ExpandHnm1(body);

    if ((word & 0x0400) != 0) {
      if (body.Length != width * height)
        throw new InvalidDataException("HNM1 direct raster length disagrees with its dimensions.");
      body.CopyTo(canvas);
      return;
    }

    if (body.Length < 4)
      throw new InvalidDataException("HNM1 raster coordinates are truncated.");
    var x = BinaryPrimitives.ReadInt16LittleEndian(body);
    var y = BinaryPrimitives.ReadInt16LittleEndian(body[2..]);
    var source = body[4..];
    if ((word & 0x8000) != 0)
      source = HnmRaster.ExpandRows(source, width, height, false, true);
    if (source.Length != width * height)
      throw new InvalidDataException("HNM1 raster length disagrees with its dimensions.");

    for (var row = 0; row < height; ++row) {
      var targetY = y + row;
      if ((uint)targetY >= _HEIGHT)
        continue;
      for (var column = 0; column < width; ++column) {
        var targetX = x + column;
        var index = source[row * width + column];
        if ((uint)targetX < _WIDTH && (mode == 0xFE || index != 0))
          canvas[targetY * _WIDTH + targetX] = index;
      }
    }
  }
}
