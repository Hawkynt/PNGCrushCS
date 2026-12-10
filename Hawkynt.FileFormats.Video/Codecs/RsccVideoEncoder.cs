using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using FileFormat.Bmp;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>Encodes innoHeim/Rsupport Screen Capture Codec (<c>RSCC</c>/<c>ISCC</c>) frames.</summary>
/// <remarks>
/// Inverse of <see cref="RsccVideoDecoder"/> and verified frame-for-frame against FFmpeg's
/// LGPL-2.1-or-later <c>libavcodec/rscc.c</c> decoder.
/// <para/>
/// Each packet carries a 16-bit tile count, tile descriptors (<c>x, width, y, height</c> in
/// bottom-up coordinates — stored raw for up to five tiles, or zlib-compressed when smaller for six
/// or more), and the concatenated bottom-up tile pixels stored either raw or zlib-compressed
/// (whichever is smaller) behind a variable-width size prefix.
/// <para/>
/// Supports 8-bit palettised (<see cref="PixelFormat.Indexed8"/>, carrying the palette in the AVI
/// <c>BITMAPINFOHEADER</c>), 16-bit (RGB555), 24-bit (<see cref="PixelFormat.Bgr24"/>), and 32-bit
/// (<see cref="PixelFormat.Bgra32"/>). On unchanged delta frames a minimal 1x1 tile at the origin is
/// written so every encoded frame produces an output frame in both this decoder and FFmpeg while
/// keeping delta packets minimal.
/// </remarks>
[VerifiedBy(ConformanceOracle.FFmpeg)]
public sealed class RsccVideoEncoder : IVideoCodecEncoder<RsccVideoEncoder> {

  private const int _KEY_FRAME_INTERVAL = 120;

  private static readonly CodecTag _RsccTag = CodecTag.FromCharacters("RSCC");
  private static readonly CodecTag _IsccTag = CodecTag.FromCharacters("ISCC");

  private readonly MediaStreamInfo _requested;
  private readonly int _width;
  private readonly int _height;
  private readonly bool _isIscc;
  private int _bitsPerPixel;
  private int _componentSize;
  private byte[]? _palette;
  private int _paletteCount;
  private MediaStreamInfo? _stream;
  private byte[]? _previous;
  private int _framesSinceKeyFrame;

  private RsccVideoEncoder(MediaStreamInfo stream, bool isIscc, int bitsPerPixel) {
    this._requested = stream;
    this._width = stream.Width;
    this._height = stream.Height;
    this._isIscc = isIscc;
    this._bitsPerPixel = bitsPerPixel;
    if (bitsPerPixel != 0)
      this._InitializeDepth(bitsPerPixel, null);
  }

  public static string CodecName => "innoHeim/Rsupport Screen Capture Codec";

  public static CodecTag Codec => _RsccTag;

  public static RsccVideoEncoder Create(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    if (stream.Kind != MediaStreamKind.Video)
      throw new NotSupportedException("RSCC can only encode a video stream.");
    if (stream.Width <= 0 || stream.Height <= 0)
      throw new InvalidDataException(
        $"RSCC stream {stream.Index} states a picture of {stream.Width}x{stream.Height}, which has no pixels.");
    if (stream.Width > ushort.MaxValue || stream.Height > ushort.MaxValue)
      throw new NotSupportedException(
        $"RSCC tile coordinates are unsigned 16-bit values; {stream.Width}x{stream.Height} cannot be represented.");

    var isIscc = stream.Codec.EqualsIgnoringCase(_IsccTag);
    if (isIscc) {
      var bpp = stream.BitsPerPixel switch {
        0 or 32 => 32,
        24 => 24,
        _ => throw new NotSupportedException(
          $"ISCC stream {stream.Index} states {stream.BitsPerPixel} bits per pixel; defined ISCC layouts are 24 and 32."),
      };
      return new(stream, isIscc: true, bpp);
    }

    if (stream.BitsPerPixel is not (0 or 8 or 16 or 24 or 32))
      throw new NotSupportedException(
        $"RSCC stream {stream.Index} states {stream.BitsPerPixel} bits per pixel; defined layouts are 8, 16, 24 and 32.");

    return new(stream, isIscc: false, stream.BitsPerPixel);
  }

  public bool TryEncode(RawImage frame, long? presentationTimestamp, out CodedPacket packet) {
    ArgumentNullException.ThrowIfNull(frame);
    if (frame.Width != this._width || frame.Height != this._height)
      throw new InvalidDataException(
        $"RSCC geometry is fixed at {this._width}x{this._height}; received {frame.Width}x{frame.Height}.");
    if (!frame.HasEnoughPixelData)
      throw new InvalidDataException(
        "The source RawImage does not contain enough pixel data for its declared format and dimensions.");

    if (this._bitsPerPixel == 0)
      this._InitializeDepth(frame.Format == PixelFormat.Indexed8 ? 8 : 24, frame);
    else if (this._bitsPerPixel == 8 && this._palette is null)
      this._InitializeDepth(8, frame);

    var current = this._PrepareNativePixels(frame);
    var isKeyFrame = this._previous is null || this._framesSinceKeyFrame >= _KEY_FRAME_INTERVAL;

    List<Tile> tiles;
    if (isKeyFrame) {
      tiles = [new(0, 0, this._width, this._height)];
      this._framesSinceKeyFrame = 1;
    } else {
      tiles = _FindChangedTiles(current, this._previous!, this._width, this._height, this._componentSize);
      if (tiles.Count == 0)
        tiles.Add(new(0, 0, 1, 1));
      ++this._framesSinceKeyFrame;
    }

    this._previous = (byte[])current.Clone();

    var payload = this._Serialize(current, tiles);
    packet = new(
      this._stream!.Index,
      payload,
      PresentationTimestamp: presentationTimestamp,
      DecodeTimestamp: presentationTimestamp,
      Duration: 1,
      IsKeyFrame: isKeyFrame);
    return true;
  }

  public MediaStreamInfo DescribeStream() {
    if (this._bitsPerPixel == 0)
      this._InitializeDepth(24, null);
    return this._stream!;
  }

  private void _InitializeDepth(int bitsPerPixel, RawImage? firstFrame) {
    var componentSize = bitsPerPixel >> 3;
    if ((long)this._width * this._height * componentSize > int.MaxValue)
      throw new InvalidDataException($"RSCC stream {this._requested.Index}'s frame is too large to hold in memory.");

    this._bitsPerPixel = bitsPerPixel;
    this._componentSize = componentSize;

    byte[] codecPrivateData = [];
    if (this._isIscc) {
      codecPrivateData = _BuildIsccHeader(this._width, this._height, bitsPerPixel);
    } else if (bitsPerPixel == 8) {
      if (firstFrame is not null) {
        if (firstFrame.Format != PixelFormat.Indexed8 || firstFrame.Palette is null || firstFrame.PaletteCount <= 0)
          throw new NotSupportedException(
            "8-bit RSCC requires an Indexed8 frame with a colour palette.");
        this._paletteCount = Math.Min(256, firstFrame.PaletteCount);
        this._palette = firstFrame.Palette.AsSpan(0, this._paletteCount * 3).ToArray();
        codecPrivateData = _BuildIndexedAviHeader(this._width, this._height, _RsccTag, this._palette, this._paletteCount);
      } else if (this._requested.CodecPrivateData.Length > BitmapInfoHeader.StructSize) {
        var fmt = this._requested.CodecPrivateData.Span;
        var entries = Math.Min(256, (fmt.Length - BitmapInfoHeader.StructSize) / 4);
        if (entries > 0) {
          this._paletteCount = entries;
          this._palette = new byte[entries * 3];
          var src = fmt[BitmapInfoHeader.StructSize..];
          for (var i = 0; i < entries; ++i) {
            this._palette[i * 3] = src[i * 4 + 2];
            this._palette[i * 3 + 1] = src[i * 4 + 1];
            this._palette[i * 3 + 2] = src[i * 4];
          }
          codecPrivateData = this._requested.CodecPrivateData.ToArray();
        }
      }
    }

    var tag = this._isIscc ? _IsccTag : _RsccTag;
    this._stream = new() {
      Index = this._requested.Index,
      Kind = MediaStreamKind.Video,
      Codec = tag,
      Handler = tag,
      TimeBase = this._requested.TimeBase,
      FrameRate = this._requested.FrameRate,
      DeclaredFrameCount = this._requested.DeclaredFrameCount,
      Width = this._width,
      Height = this._height,
      BitsPerPixel = bitsPerPixel,
      CodecPrivateData = codecPrivateData,
      Language = this._requested.Language,
      Name = this._requested.Name,
    };
  }

  private byte[] _PrepareNativePixels(RawImage frame) {
    switch (this._bitsPerPixel) {
      case 8: {
        if (frame.Format != PixelFormat.Indexed8 || frame.Palette is null || frame.PaletteCount <= 0)
          throw new NotSupportedException("8-bit RSCC requires an Indexed8 picture with a colour palette.");
        var count = Math.Min(256, frame.PaletteCount);
        if (count != this._paletteCount || !frame.Palette.AsSpan(0, count * 3).SequenceEqual(this._palette))
          throw new NotSupportedException("8-bit RSCC stores one static AVI palette; changing the palette mid-stream is not supported.");
        return frame.PixelData;
      }
      case 16: {
        var rgb = LosslessEncoderInput.Prepare(frame, PixelFormat.Rgb24, this._width, this._height, CodecName).PixelData;
        var packed = new byte[this._width * this._height * 2];
        for (var i = 0; i < this._width * this._height; ++i) {
          var r = rgb[i * 3] >> 3;
          var g = rgb[i * 3 + 1] >> 3;
          var b = rgb[i * 3 + 2] >> 3;
          var value = (r << 10) | (g << 5) | b;
          packed[i * 2] = (byte)value;
          packed[i * 2 + 1] = (byte)(value >> 8);
        }
        return packed;
      }
      case 24:
        return LosslessEncoderInput.Prepare(frame, PixelFormat.Bgr24, this._width, this._height, CodecName).PixelData;
      case 32: {
        var bgra = LosslessEncoderInput.Prepare(frame, PixelFormat.Bgra32, this._width, this._height, CodecName).PixelData;
        if (this._isIscc)
          return bgra;
        var bgr0 = (byte[])bgra.Clone();
        for (var i = 3; i < bgr0.Length; i += 4)
          bgr0[i] = 0;
        return bgr0;
      }
      default:
        throw new InvalidOperationException();
    }
  }

  private byte[] _Serialize(byte[] topDown, List<Tile> tiles) {
    var tileCount = tiles.Count;
    var descriptors = new byte[checked(tileCount * 8)];
    long pixelBytesLong = 0;

    for (var i = 0; i < tileCount; ++i) {
      var tile = tiles[i];
      var bottomUpY = this._height - (tile.Y + tile.Height);
      var at = i * 8;
      BinaryPrimitives.WriteUInt16LittleEndian(descriptors.AsSpan(at), checked((ushort)tile.X));
      BinaryPrimitives.WriteUInt16LittleEndian(descriptors.AsSpan(at + 2), checked((ushort)tile.Width));
      BinaryPrimitives.WriteUInt16LittleEndian(descriptors.AsSpan(at + 4), checked((ushort)bottomUpY));
      BinaryPrimitives.WriteUInt16LittleEndian(descriptors.AsSpan(at + 6), checked((ushort)tile.Height));
      pixelBytesLong += (long)tile.Width * tile.Height * this._componentSize;
    }

    var pixelBytes = checked((int)pixelBytesLong);
    var pixels = new byte[pixelBytes];
    var destOffset = 0;
    foreach (var tile in tiles) {
      var rowBytes = tile.Width * this._componentSize;
      var bottomUpY = this._height - (tile.Y + tile.Height);
      for (var row = 0; row < tile.Height; ++row) {
        var displayRow = this._height - bottomUpY - 1 - row;
        var srcOffset = (displayRow * this._width + tile.X) * this._componentSize;
        Buffer.BlockCopy(topDown, srcOffset, pixels, destOffset, rowBytes);
        destOffset += rowBytes;
      }
    }

    var compressedPixels = _CompressZlib(pixels);
    var useCompressedPixels = compressedPixels.Length < pixelBytes;
    var pixelPayload = useCompressedPixels ? compressedPixels : pixels;

    using var output = new MemoryStream(descriptors.Length + pixelPayload.Length + 16);
    Span<byte> countBytes = stackalloc byte[2];
    BinaryPrimitives.WriteUInt16LittleEndian(countBytes, checked((ushort)tileCount));
    output.Write(countBytes);

    if (tileCount > 5) {
      var sizeWidth = tileCount < 32 ? 1 : 2;
      var maxField = (1 << (8 * sizeWidth)) - 1;
      var compressedDescriptors = _CompressZlib(descriptors);
      if (compressedDescriptors.Length < descriptors.Length && compressedDescriptors.Length <= maxField) {
        _WriteVariableLittleEndian(output, compressedDescriptors.Length, sizeWidth);
        output.Write(compressedDescriptors);
      } else {
        _WriteVariableLittleEndian(output, descriptors.Length, sizeWidth);
        output.Write(descriptors);
      }
    } else {
      output.Write(descriptors);
    }

    var pixelSizeWidth = pixelBytes < 0x100 ? 1 : pixelBytes < 0x10000 ? 2 : pixelBytes < 0x1000000 ? 3 : 4;
    _WriteVariableLittleEndian(output, pixelPayload.Length, pixelSizeWidth);
    output.Write(pixelPayload);

    return output.ToArray();
  }

  private static List<Tile> _FindChangedTiles(byte[] current, byte[] previous, int width, int height, int componentSize) {
    var bands = new List<Tile>();
    var rowStride = width * componentSize;

    for (var y = 0; y < height; ++y) {
      var rowStart = y * rowStride;
      var minX = width;
      var maxX = -1;
      for (var x = 0; x < width; ++x) {
        var at = rowStart + x * componentSize;
        var differs = false;
        for (var c = 0; c < componentSize; ++c) {
          if (current[at + c] != previous[at + c]) {
            differs = true;
            break;
          }
        }
        if (differs) {
          if (x < minX)
            minX = x;
          maxX = x;
        }
      }

      if (maxX < minX)
        continue;

      var spanWidth = maxX - minX + 1;
      if (bands.Count > 0) {
        var last = bands[^1];
        if (last.Y + last.Height == y && last.X == minX && last.Width == spanWidth) {
          bands[^1] = last with { Height = last.Height + 1 };
          continue;
        }
      }

      bands.Add(new(minX, y, spanWidth, 1));
    }

    if (bands.Count <= 64)
      return bands;

    var left = width;
    var top = height;
    var right = 0;
    var bottom = 0;
    foreach (var b in bands) {
      left = Math.Min(left, b.X);
      top = Math.Min(top, b.Y);
      right = Math.Max(right, b.X + b.Width);
      bottom = Math.Max(bottom, b.Y + b.Height);
    }
    return [new(left, top, right - left, bottom - top)];
  }

  private static byte[] _BuildIndexedAviHeader(int width, int height, CodecTag codec, byte[] rgbPalette, int count) {
    var header = new byte[BitmapInfoHeader.StructSize + count * 4];
    BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(0), BitmapInfoHeader.StructSize);
    BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(4), width);
    BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(8), height);
    BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(12), 1);
    BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(14), 8);
    BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(16), codec.Value);
    BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(32), checked((uint)count));
    BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(36), checked((uint)count));

    for (var i = 0; i < count; ++i) {
      var at = BitmapInfoHeader.StructSize + i * 4;
      header[at] = rgbPalette[i * 3 + 2];
      header[at + 1] = rgbPalette[i * 3 + 1];
      header[at + 2] = rgbPalette[i * 3];
      header[at + 3] = 0;
    }

    return header;
  }

  private static byte[] _BuildIsccHeader(int width, int height, int bitsPerPixel) {
    var header = new byte[BitmapInfoHeader.StructSize + 4];
    BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(0), BitmapInfoHeader.StructSize);
    BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(4), width);
    BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(8), height);
    BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(12), 1);
    BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(14), checked((ushort)bitsPerPixel));
    BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(16), _IsccTag.Value);
    header[BitmapInfoHeader.StructSize] = bitsPerPixel == 32 ? (byte)0x02 : (byte)0x00;
    return header;
  }

  private static void _WriteVariableLittleEndian(Stream output, int value, int width) {
    for (var i = 0; i < width; ++i)
      output.WriteByte((byte)(value >> (8 * i)));
  }

  private static byte[] _CompressZlib(ReadOnlySpan<byte> data) {
    using var output = new MemoryStream();
    using (var zlib = new ZLibStream(output, CompressionLevel.Optimal, leaveOpen: true))
      zlib.Write(data);
    return output.ToArray();
  }

  private readonly record struct Tile(int X, int Y, int Width, int Height);
}
