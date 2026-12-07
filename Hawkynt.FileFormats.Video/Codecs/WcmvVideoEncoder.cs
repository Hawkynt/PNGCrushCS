using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>Encodes WinCAM Motion Video (<c>WCMV</c>) screen captures.</summary>
/// <remarks>
/// Inverse of <see cref="WcmvVideoDecoder"/> and verified frame-for-frame against FFmpeg's
/// LGPL-2.1-or-later <c>libavcodec/wcmv.c</c> decoder.
/// <para/>
/// Each packet stores a 16-bit rectangle count followed by the rectangle descriptors
/// (<c>x, y, width, height</c> in bottom-up coordinates — stored raw for up to five rectangles and
/// zlib-compressed for six or more) and a zlib stream containing the concatenated bottom-up pixel
/// rows of every rectangle. An unchanged frame is emitted as a two-byte zero-rectangle packet.
/// <para/>
/// Supports 16-bit (<see cref="PixelFormat.Rgb565"/>), 24-bit (<see cref="PixelFormat.Bgr24"/>), and
/// 32-bit (<see cref="PixelFormat.Bgra32"/>). When <see cref="MediaStreamInfo.BitsPerPixel"/> is
/// unset (<c>0</c>), 24-bit BGR24 is selected. Key frames replace the full canvas on frame 0 and
/// every 120 frames.
/// </remarks>
[VerifiedBy(ConformanceOracle.FFmpeg)]
public sealed class WcmvVideoEncoder : IVideoCodecEncoder<WcmvVideoEncoder> {

  private const int _KEY_FRAME_INTERVAL = 120;

  private static readonly CodecTag _Tag = CodecTag.FromCharacters("WCMV");

  private readonly MediaStreamInfo _stream;
  private readonly int _width;
  private readonly int _height;
  private readonly int _bpp;
  private readonly PixelFormat _format;
  private byte[]? _previous;
  private int _framesSinceKeyFrame;

  private WcmvVideoEncoder(MediaStreamInfo stream, int bpp, PixelFormat format) {
    this._width = stream.Width;
    this._height = stream.Height;
    this._bpp = bpp;
    this._format = format;
    this._stream = new() {
      Index = stream.Index,
      Kind = MediaStreamKind.Video,
      Codec = _Tag,
      Handler = _Tag,
      TimeBase = stream.TimeBase,
      FrameRate = stream.FrameRate,
      DeclaredFrameCount = stream.DeclaredFrameCount,
      Width = stream.Width,
      Height = stream.Height,
      BitsPerPixel = bpp * 8,
      Language = stream.Language,
      Name = stream.Name,
    };
  }

  public static string CodecName => "WinCAM Motion Video";

  public static CodecTag Codec => _Tag;

  public static WcmvVideoEncoder Create(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    if (stream.Kind != MediaStreamKind.Video)
      throw new NotSupportedException("WCMV can only encode a video stream.");
    if (stream.Width <= 0 || stream.Height <= 0)
      throw new InvalidDataException(
        $"WCMV stream {stream.Index} states a picture of {stream.Width}x{stream.Height}, which has no pixels.");
    if (stream.Width > ushort.MaxValue || stream.Height > ushort.MaxValue)
      throw new NotSupportedException(
        $"WCMV rectangle coordinates are unsigned 16-bit values; {stream.Width}x{stream.Height} cannot be represented.");

    var (bpp, format) = stream.BitsPerPixel switch {
      0 or 24 => (3, PixelFormat.Bgr24),
      16 => (2, PixelFormat.Rgb565),
      32 => (4, PixelFormat.Bgra32),
      _ => throw new NotSupportedException(
        $"WCMV stream {stream.Index} states {stream.BitsPerPixel} bits per pixel; defined layouts are 16, 24 and 32."),
    };

    if ((long)stream.Width * stream.Height * bpp > int.MaxValue)
      throw new InvalidDataException($"WCMV stream {stream.Index}'s frame is too large to hold in memory.");

    return new(stream, bpp, format);
  }

  public bool TryEncode(RawImage frame, long? presentationTimestamp, out CodedPacket packet) {
    var current = this._PrepareNativePixels(frame);
    var isKeyFrame = this._previous is null || this._framesSinceKeyFrame >= _KEY_FRAME_INTERVAL;

    List<Rectangle> rectangles;
    if (isKeyFrame) {
      rectangles = [new(0, 0, this._width, this._height)];
      this._framesSinceKeyFrame = 1;
    } else {
      rectangles = _FindChangedRectangles(current, this._previous!, this._width, this._height, this._bpp);
      ++this._framesSinceKeyFrame;
    }

    this._previous = (byte[])current.Clone();

    byte[] payload;
    if (rectangles.Count == 0) {
      payload = [0, 0];
    } else {
      payload = this._Serialize(current, rectangles);
    }

    packet = new(
      this._stream.Index,
      payload,
      PresentationTimestamp: presentationTimestamp,
      DecodeTimestamp: presentationTimestamp,
      Duration: 1,
      IsKeyFrame: isKeyFrame);
    return true;
  }

  public MediaStreamInfo DescribeStream() => this._stream;

  private byte[] _PrepareNativePixels(RawImage frame) {
    if (this._format == PixelFormat.Rgb565) {
      ArgumentNullException.ThrowIfNull(frame);
      if (frame.Width != this._width || frame.Height != this._height)
        throw new InvalidDataException(
          $"{CodecName} geometry is fixed at {this._width}x{this._height}; received {frame.Width}x{frame.Height}.");
      if (!frame.HasEnoughPixelData)
        throw new InvalidDataException(
          "The source RawImage does not contain enough pixel data for its declared format and dimensions.");
      return frame.Format == PixelFormat.Rgb565
        ? frame.PixelData
        : FastRawImageConverter.Convert(frame, PixelFormat.Rgb565).PixelData;
    }

    return LosslessEncoderInput.Prepare(frame, this._format, this._width, this._height, CodecName).PixelData;
  }

  private byte[] _Serialize(byte[] topDown, List<Rectangle> rectangles) {
    var blocks = rectangles.Count;
    byte[] descriptors;
    byte[]? compressedDescriptors = null;
    var descSizeWidth = 0;

    if (blocks > 5) {
      descriptors = this._BuildDescriptors(rectangles);
      descSizeWidth = descriptors.Length >= 0xFFFF ? 3 : descriptors.Length >= 0xFF ? 2 : 1;
      compressedDescriptors = _CompressZlib(descriptors);
      var maxDescField = (1 << (8 * descSizeWidth)) - 1;
      if (compressedDescriptors.Length > maxDescField) {
        rectangles = [_BoundingBox(rectangles)];
        blocks = 1;
        compressedDescriptors = null;
        descriptors = this._BuildDescriptors(rectangles);
      }
    } else {
      descriptors = this._BuildDescriptors(rectangles);
    }

    long rawBytesLong = 0;
    foreach (var rect in rectangles)
      rawBytesLong += (long)rect.Width * rect.Height * this._bpp;

    var rawBytes = checked((int)rawBytesLong);
    var pixels = new byte[rawBytes];
    var destOffset = 0;
    foreach (var rect in rectangles) {
      var rowBytes = rect.Width * this._bpp;
      var bottomUpY = this._height - (rect.Y + rect.Height);
      for (var row = 0; row < rect.Height; ++row) {
        var displayRow = this._height - bottomUpY - 1 - row;
        var srcOffset = (displayRow * this._width + rect.X) * this._bpp;
        Buffer.BlockCopy(topDown, srcOffset, pixels, destOffset, rowBytes);
        destOffset += rowBytes;
      }
    }

    var compressedPixels = _CompressZlib(pixels);

    using var output = new MemoryStream(descriptors.Length + compressedPixels.Length + 16);
    Span<byte> countBytes = stackalloc byte[2];
    BinaryPrimitives.WriteUInt16LittleEndian(countBytes, checked((ushort)blocks));
    output.Write(countBytes);

    if (compressedDescriptors is not null) {
      _WriteVariableLittleEndian(output, compressedDescriptors.Length, descSizeWidth);
      output.Write(compressedDescriptors);
    } else {
      output.Write(descriptors);
    }

    var pixelSizeWidth = rawBytes >= 0xFFFF ? 3 : rawBytes >= 0xFF ? 2 : 1;
    var maxField = (1 << (8 * pixelSizeWidth)) - 1;
    _WriteVariableLittleEndian(output, Math.Min(compressedPixels.Length, maxField), pixelSizeWidth);
    output.Write(compressedPixels);

    return output.ToArray();
  }

  private byte[] _BuildDescriptors(List<Rectangle> rectangles) {
    var descriptors = new byte[checked(rectangles.Count * 8)];
    for (var i = 0; i < rectangles.Count; ++i) {
      var rect = rectangles[i];
      var bottomUpY = this._height - (rect.Y + rect.Height);
      var at = i * 8;
      BinaryPrimitives.WriteUInt16LittleEndian(descriptors.AsSpan(at), checked((ushort)rect.X));
      BinaryPrimitives.WriteUInt16LittleEndian(descriptors.AsSpan(at + 2), checked((ushort)bottomUpY));
      BinaryPrimitives.WriteUInt16LittleEndian(descriptors.AsSpan(at + 4), checked((ushort)rect.Width));
      BinaryPrimitives.WriteUInt16LittleEndian(descriptors.AsSpan(at + 6), checked((ushort)rect.Height));
    }
    return descriptors;
  }

  private static Rectangle _BoundingBox(List<Rectangle> rectangles) {
    var left = int.MaxValue;
    var top = int.MaxValue;
    var right = 0;
    var bottom = 0;
    foreach (var b in rectangles) {
      left = Math.Min(left, b.X);
      top = Math.Min(top, b.Y);
      right = Math.Max(right, b.X + b.Width);
      bottom = Math.Max(bottom, b.Y + b.Height);
    }
    return new(left, top, right - left, bottom - top);
  }

  private static List<Rectangle> _FindChangedRectangles(byte[] current, byte[] previous, int width, int height, int bpp) {
    var bands = new List<Rectangle>();
    var rowStride = width * bpp;

    for (var y = 0; y < height; ++y) {
      var rowStart = y * rowStride;
      var minX = width;
      var maxX = -1;
      for (var x = 0; x < width; ++x) {
        var at = rowStart + x * bpp;
        var differs = false;
        for (var c = 0; c < bpp; ++c) {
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

    if (bands.Count <= 1)
      return bands;

    // Collapse to a single bounding rectangle if too many small bands would exceed ushort capacity or add overhead.
    if (bands.Count > 64) {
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

    return bands;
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

  private readonly record struct Rectangle(int X, int Y, int Width, int Height);
}
