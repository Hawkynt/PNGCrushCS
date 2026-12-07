using System;
using System.Buffers.Binary;
using System.IO;
using System.IO.Compression;
using FileFormat.Bmp;
using FileFormat.Codecs.Tscc;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>Encodes TechSmith Screen Capture (<c>tscc</c>) as zlib-compressed generalized Microsoft RLE.</summary>
/// <remarks>
/// Inverse of <see cref="TsccVideoDecoder"/> and verified frame-for-frame against FFmpeg's
/// LGPL-2.1-or-later <c>libavcodec/tscc.c</c> decoder.
/// <para/>
/// Supports 8-bit palettised (<see cref="PixelFormat.Indexed8"/>, carrying its palette in the AVI
/// <c>BITMAPINFOHEADER</c>), 16-bit (RGB555), 24-bit (<see cref="PixelFormat.Bgr24"/>), and 32-bit
/// (<see cref="PixelFormat.Bgra32"/>). Rows are coded bottom-up using <see cref="TsccRle.Encode"/>
/// and wrapped in a fresh zlib stream per packet. Key frames code the complete picture on frame 0
/// and every 120 frames; delta frames skip unchanged stretches and rows via RLE position-change and
/// end-of-line escapes, coding an unchanged frame as a minimal end-of-bitmap zlib stream.
/// </remarks>
[VerifiedBy(ConformanceOracle.FFmpeg)]
public sealed class TsccVideoEncoder : IVideoCodecEncoder<TsccVideoEncoder> {

  private const int _KEY_FRAME_INTERVAL = 120;

  private static readonly CodecTag _Tag = CodecTag.FromCharacters("tscc");

  private readonly MediaStreamInfo _requested;
  private readonly int _width;
  private readonly int _height;
  private int _bitsPerPixel;
  private int _bytesPerPixel;
  private byte[]? _palette;
  private int _paletteCount;
  private MediaStreamInfo? _stream;
  private byte[]? _previousBottomUp;
  private int _framesSinceKeyFrame;

  private TsccVideoEncoder(MediaStreamInfo stream, int bitsPerPixel) {
    this._requested = stream;
    this._width = stream.Width;
    this._height = stream.Height;
    this._bitsPerPixel = bitsPerPixel;
    if (bitsPerPixel != 0)
      this._InitializeDepth(bitsPerPixel, null);
  }

  public static string CodecName => "TechSmith Screen Capture";

  public static CodecTag Codec => _Tag;

  public static TsccVideoEncoder Create(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    if (stream.Kind != MediaStreamKind.Video)
      throw new NotSupportedException("TSCC can only encode a video stream.");
    if (stream.Width <= 0 || stream.Height <= 0)
      throw new InvalidDataException(
        $"TSCC stream {stream.Index} states a picture of {stream.Width}x{stream.Height}, which has no pixels.");
    if (stream.BitsPerPixel is not (0 or 8 or 16 or 24 or 32))
      throw new NotSupportedException(
        $"TSCC stream {stream.Index} states {stream.BitsPerPixel} bits a pixel; defined layouts are 8 (palettised), 16, 24 and 32.");

    return new(stream, stream.BitsPerPixel);
  }

  public bool TryEncode(RawImage frame, long? presentationTimestamp, out CodedPacket packet) {
    ArgumentNullException.ThrowIfNull(frame);
    if (frame.Width != this._width || frame.Height != this._height)
      throw new InvalidDataException(
        $"TSCC geometry is fixed at {this._width}x{this._height}; received {frame.Width}x{frame.Height}.");
    if (!frame.HasEnoughPixelData)
      throw new InvalidDataException(
        "The source RawImage does not contain enough pixel data for its declared format and dimensions.");

    if (this._bitsPerPixel == 0)
      this._InitializeDepth(frame.Format == PixelFormat.Indexed8 ? 8 : 24, frame);
    else if (this._bitsPerPixel == 8 && this._palette is null)
      this._InitializeDepth(8, frame);

    var currentBottomUp = this._PackBottomUp(frame);
    var isKeyFrame = this._previousBottomUp is null || this._framesSinceKeyFrame >= _KEY_FRAME_INTERVAL;

    var rle = TsccRle.Encode(
      currentBottomUp,
      isKeyFrame ? ReadOnlySpan<byte>.Empty : this._previousBottomUp,
      this._width,
      this._height,
      this._bytesPerPixel);

    this._previousBottomUp = currentBottomUp;
    this._framesSinceKeyFrame = isKeyFrame ? 1 : this._framesSinceKeyFrame + 1;

    using var output = new MemoryStream();
    using (var zlib = new ZLibStream(output, CompressionLevel.Optimal, leaveOpen: true))
      zlib.Write(rle);

    packet = new(
      this._stream!.Index,
      output.ToArray(),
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
    var bytesPerPixel = bitsPerPixel >> 3;
    if ((long)this._width * this._height * bytesPerPixel > int.MaxValue)
      throw new InvalidDataException($"TSCC stream {this._requested.Index}'s frame is too large to hold in memory.");

    this._bitsPerPixel = bitsPerPixel;
    this._bytesPerPixel = bytesPerPixel;

    byte[] codecPrivateData = [];
    if (bitsPerPixel == 8) {
      if (firstFrame is not null) {
        if (firstFrame.Format != PixelFormat.Indexed8 || firstFrame.Palette is null || firstFrame.PaletteCount <= 0)
          throw new NotSupportedException("8-bit TSCC requires an Indexed8 frame with a colour palette.");
        this._paletteCount = Math.Min(256, firstFrame.PaletteCount);
        this._palette = firstFrame.Palette.AsSpan(0, this._paletteCount * 3).ToArray();
        codecPrivateData = _BuildIndexedAviHeader(this._width, this._height, this._palette, this._paletteCount);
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

    var tag = this._requested.Codec.EqualsIgnoringCase(_Tag) ? this._requested.Codec : _Tag;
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

  private byte[] _PackBottomUp(RawImage frame) {
    var topDown = this._PrepareTopDown(frame);
    var rowBytes = this._width * this._bytesPerPixel;
    var bottomUp = new byte[topDown.Length];
    for (var row = 0; row < this._height; ++row)
      Buffer.BlockCopy(topDown, row * rowBytes, bottomUp, (this._height - 1 - row) * rowBytes, rowBytes);
    return bottomUp;
  }

  private byte[] _PrepareTopDown(RawImage frame) {
    switch (this._bitsPerPixel) {
      case 8: {
        if (frame.Format != PixelFormat.Indexed8 || frame.Palette is null || frame.PaletteCount <= 0)
          throw new NotSupportedException("8-bit TSCC requires an Indexed8 picture with a colour palette.");
        var count = Math.Min(256, frame.PaletteCount);
        if (count != this._paletteCount || !frame.Palette.AsSpan(0, count * 3).SequenceEqual(this._palette))
          throw new NotSupportedException("8-bit TSCC carries one static AVI palette; changing the palette mid-stream is not supported.");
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
      case 32:
        return LosslessEncoderInput.Prepare(frame, PixelFormat.Bgra32, this._width, this._height, CodecName).PixelData;
      default:
        throw new InvalidOperationException();
    }
  }

  private static byte[] _BuildIndexedAviHeader(int width, int height, byte[] rgbPalette, int count) {
    var header = new byte[BitmapInfoHeader.StructSize + count * 4];
    BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(0), BitmapInfoHeader.StructSize);
    BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(4), width);
    BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(8), height);
    BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(12), 1);
    BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(14), 8);
    BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(16), _Tag.Value);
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
}
