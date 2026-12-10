using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using FileFormat.Bmp;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>
/// Encodes TDSC (<c>TDSC</c>) lossless screen-capture video as zlib-compressed <c>TDSF</c> frames
/// containing dirty-tile <c>TDSB</c> raw BGR24 updates, matching <see cref="TdscVideoDecoder"/> and
/// FFmpeg's LGPL-2.1-or-later <c>libavcodec/tdsc.c</c>.
/// </summary>
[VerifiedBy(ConformanceOracle.FFmpeg)]
public sealed class TdscVideoEncoder : IVideoCodecEncoder<TdscVideoEncoder> {

  private static readonly CodecTag _TAG = CodecTag.FromCharacters("TDSC");
  private const uint _TDSF = 0x46534454u; // "TDSF"
  private const uint _TDSB = 0x42534454u; // "TDSB"
  private const uint _RAW = 0x52415720u;  // " WAR" (little-endian "RAW ")
  private const int _TILE_SIZE = 64;

  private readonly MediaStreamInfo _requested;
  private readonly int _width;
  private readonly int _height;
  private byte[]? _previousBgr;
  private uint _frameCounter;
  private MediaStreamInfo? _stream;

  private TdscVideoEncoder(MediaStreamInfo stream) {
    this._requested = stream;
    this._width = stream.Width;
    this._height = stream.Height;
  }

  public static string CodecName => TdscVideoDecoder.CodecName;
  public static CodecTag Codec => _TAG;

  public static TdscVideoEncoder Create(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    if (stream.Kind != MediaStreamKind.Video)
      throw new NotSupportedException("TDSC can only encode a video stream.");
    if (stream.Width <= 0 || stream.Height <= 0 || (long)stream.Width * stream.Height * 3 > int.MaxValue)
      throw new NotSupportedException(
        $"TDSC requires positive frame dimensions fitting in a managed BGR24 buffer; received {stream.Width}x{stream.Height}.");

    return new(stream);
  }

  public bool TryEncode(RawImage frame, long? presentationTimestamp, out CodedPacket packet) {
    ArgumentNullException.ThrowIfNull(frame);
    if (frame.Width != this._width || frame.Height != this._height)
      throw new InvalidDataException(
        $"TDSC geometry is fixed at {this._width}x{this._height}; received {frame.Width}x{frame.Height}.");
    if (!frame.HasEnoughPixelData)
      throw new InvalidDataException("The source RawImage does not contain enough pixel data.");

    var bgr = PixelConverter.Convert(frame, PixelFormat.Bgr24).PixelData;
    var isKeyFrame = this._previousBgr == null;

    var tiles = new List<(int X, int Y, int X2, int Y2)>();
    if (isKeyFrame) {
      tiles.Add((0, 0, this._width, this._height));
    } else {
      for (var ty = 0; ty < this._height; ty += _TILE_SIZE) {
        var y2 = Math.Min(this._height, ty + _TILE_SIZE);
        for (var tx = 0; tx < this._width; tx += _TILE_SIZE) {
          var x2 = Math.Min(this._width, tx + _TILE_SIZE);
          if (_TileChanged(bgr, this._previousBgr!, this._width, tx, ty, x2, y2))
            tiles.Add((tx, ty, x2, y2));
        }
      }
      // FFmpeg's libavcodec/tdsc.c rejects zero-tile TDSF frames ("TDSF tag is too small"); emit a
      // minimal 1x1 raw tile when the picture is unchanged so identical frames stay valid everywhere.
      if (tiles.Count == 0)
        tiles.Add((0, 0, 1, 1));
    }

    this._previousBgr = (byte[])bgr.Clone();
    var payload = this._BuildUncompressedFrame(bgr, tiles);
    var compressed = _Deflate(payload);

    packet = new(
      StreamIndex: this._requested.Index,
      Data: compressed,
      PresentationTimestamp: presentationTimestamp,
      DecodeTimestamp: presentationTimestamp,
      IsKeyFrame: isKeyFrame);
    return true;
  }

  public MediaStreamInfo DescribeStream() {
    if (this._stream != null)
      return this._stream;

    var format = new byte[BitmapInfoHeader.StructSize];
    new BitmapInfoHeader(
      HeaderSize: BitmapInfoHeader.StructSize,
      Width: this._width,
      Height: this._height,
      Planes: 1,
      BitsPerPixel: 24,
      Compression: unchecked((int)_TAG.Value),
      ImageSize: checked(this._width * this._height * 3),
      XPixelsPerMeter: 0,
      YPixelsPerMeter: 0,
      ColorsUsed: 0,
      ImportantColors: 0).WriteTo(format);

    return this._stream = new() {
      Index = this._requested.Index,
      Kind = MediaStreamKind.Video,
      Codec = _TAG,
      Handler = _TAG,
      CodecId = "V_MS/VFW/FOURCC",
      TimeBase = this._requested.TimeBase,
      FrameRate = this._requested.FrameRate,
      DeclaredFrameCount = this._requested.DeclaredFrameCount,
      Width = this._width,
      Height = this._height,
      BitsPerPixel = 24,
      CodecPrivateData = format,
      Language = this._requested.Language,
      Name = this._requested.Name,
    };
  }

  private byte[] _BuildUncompressedFrame(byte[] bgr, List<(int X, int Y, int X2, int Y2)> tiles) {
    using var ms = new MemoryStream(64 + this._width * this._height * 3);
    Span<byte> buf = stackalloc byte[40];

    // TDSF header: tag(4), tileCount(4), timestamp/version(4), frameMarker(4) = 16 bytes.
    BinaryPrimitives.WriteUInt32LittleEndian(buf[0..4], _TDSF);
    BinaryPrimitives.WriteUInt32LittleEndian(buf[4..8], (uint)tiles.Count);
    BinaryPrimitives.WriteUInt32LittleEndian(buf[8..12], this._frameCounter++);
    BinaryPrimitives.WriteUInt32LittleEndian(buf[12..16], 0u);
    ms.Write(buf[..16]);

    // 40-byte BITMAPINFOHEADER with negative height (top-down BGR24).
    new BitmapInfoHeader(
      HeaderSize: BitmapInfoHeader.StructSize,
      Width: this._width,
      Height: -this._height,
      Planes: 1,
      BitsPerPixel: 24,
      Compression: 0,
      ImageSize: checked(this._width * this._height * 3),
      XPixelsPerMeter: 0,
      YPixelsPerMeter: 0,
      ColorsUsed: 0,
      ImportantColors: 0).WriteTo(buf);
    ms.Write(buf);

    foreach (var (x, y, x2, y2) in tiles) {
      var tw = x2 - x;
      var th = y2 - y;
      var tileBytes = checked(tw * th * 3);

      // TDSB header: tag(4), size(4), mode(4), reserved(4), x(4), y(4), x2(4), y2(4) = 32 bytes.
      BinaryPrimitives.WriteUInt32LittleEndian(buf[0..4], _TDSB);
      BinaryPrimitives.WriteUInt32LittleEndian(buf[4..8], (uint)tileBytes);
      BinaryPrimitives.WriteUInt32LittleEndian(buf[8..12], _RAW);
      BinaryPrimitives.WriteUInt32LittleEndian(buf[12..16], 0u);
      BinaryPrimitives.WriteInt32LittleEndian(buf[16..20], x);
      BinaryPrimitives.WriteInt32LittleEndian(buf[20..24], y);
      BinaryPrimitives.WriteInt32LittleEndian(buf[24..28], x2);
      BinaryPrimitives.WriteInt32LittleEndian(buf[28..32], y2);
      ms.Write(buf[..32]);

      var rowBytes = tw * 3;
      for (var row = y; row < y2; ++row)
        ms.Write(bgr.AsSpan((row * this._width + x) * 3, rowBytes));
    }

    return ms.ToArray();
  }

  private static bool _TileChanged(byte[] current, byte[] previous, int strideWidth, int x, int y, int x2, int y2) {
    var rowBytes = (x2 - x) * 3;
    for (var row = y; row < y2; ++row) {
      var offset = (row * strideWidth + x) * 3;
      if (!current.AsSpan(offset, rowBytes).SequenceEqual(previous.AsSpan(offset, rowBytes)))
        return true;
    }

    return false;
  }

  private static byte[] _Deflate(byte[] payload) {
    using var output = new MemoryStream();
    using (var zlib = new ZLibStream(output, CompressionLevel.Optimal, leaveOpen: true))
      zlib.Write(payload);
    return output.ToArray();
  }
}
