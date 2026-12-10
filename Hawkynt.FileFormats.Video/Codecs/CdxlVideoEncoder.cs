using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>
/// Encodes Commodore CDXL (<c>CDXL</c>) bit-planar Amiga video frames with per-frame 12-bit
/// <c>0x0RGB</c> palettes, matching <see cref="CdxlVideoDecoder"/> and FFmpeg's
/// LGPL-2.1-or-later <c>libavcodec/cdxl.c</c>.
/// </summary>
[VerifiedBy(ConformanceOracle.FFmpeg)]
public sealed class CdxlVideoEncoder : IVideoCodecEncoder<CdxlVideoEncoder> {

  private static readonly CodecTag _TAG = CodecTag.FromCharacters("CDXL");
  private const int _HEADER_LENGTH = 32;
  private const byte _FILE_TYPE_STANDARD = 1;
  private const byte _INFO_RGB_BITPLANAR = 0x00;

  private readonly MediaStreamInfo _requested;
  private readonly int _width;
  private readonly int _height;
  private uint _previousChunkSize;
  private uint _frameNumber;
  private MediaStreamInfo? _stream;

  private CdxlVideoEncoder(MediaStreamInfo stream) {
    this._requested = stream;
    this._width = stream.Width;
    this._height = stream.Height;
  }

  public static string CodecName => CdxlVideoDecoder.CodecName;
  public static CodecTag Codec => _TAG;

  public static CdxlVideoEncoder Create(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    if (stream.Kind != MediaStreamKind.Video)
      throw new NotSupportedException("CDXL can only encode a video stream.");
    if (stream.Width is <= 0 or > 4096 || stream.Height is <= 0 or > 4096)
      throw new NotSupportedException(
        $"CDXL requires frame dimensions in 1..4096; received {stream.Width}x{stream.Height}.");

    return new(stream);
  }

  public bool TryEncode(RawImage frame, long? presentationTimestamp, out CodedPacket packet) {
    ArgumentNullException.ThrowIfNull(frame);
    if (frame.Width != this._width || frame.Height != this._height)
      throw new InvalidDataException(
        $"CDXL geometry is fixed at {this._width}x{this._height}; received {frame.Width}x{frame.Height}.");
    if (!frame.HasEnoughPixelData)
      throw new InvalidDataException("The source RawImage does not contain enough pixel data.");

    var (palette12, indices, planes) = _QuantiseTo12BitPalette(frame);
    var paletteCount = 1 << planes;
    var paletteBytes = paletteCount * 2;
    var bytesPerRow = (this._width + 7) / 8;
    var planeSize = bytesPerRow * this._height;
    var pixelBytes = planeSize * planes;
    var totalSize = checked(_HEADER_LENGTH + paletteBytes + pixelBytes);

    var chunk = new byte[totalSize];
    chunk[0] = _FILE_TYPE_STANDARD;
    chunk[1] = _INFO_RGB_BITPLANAR;
    BinaryPrimitives.WriteUInt32BigEndian(chunk.AsSpan(2), (uint)totalSize);
    BinaryPrimitives.WriteUInt32BigEndian(chunk.AsSpan(6), this._previousChunkSize);
    BinaryPrimitives.WriteUInt32BigEndian(chunk.AsSpan(10), this._frameNumber);
    BinaryPrimitives.WriteUInt16BigEndian(chunk.AsSpan(14), (ushort)this._width);
    BinaryPrimitives.WriteUInt16BigEndian(chunk.AsSpan(16), (ushort)this._height);
    BinaryPrimitives.WriteUInt16BigEndian(chunk.AsSpan(18), (ushort)planes);
    BinaryPrimitives.WriteUInt16BigEndian(chunk.AsSpan(20), (ushort)paletteBytes);
    BinaryPrimitives.WriteUInt16BigEndian(chunk.AsSpan(22), 0); // sound size (patched by CdxlWriter if audio present)

    // Write 12-bit 0x0RGB palette entries in big-endian word order.
    for (var i = 0; i < paletteCount; ++i) {
      var word = i < palette12.Length ? palette12[i] : (ushort)0;
      BinaryPrimitives.WriteUInt16BigEndian(chunk.AsSpan(_HEADER_LENGTH + i * 2), word);
    }

    // Write plane-major bitplanes (plane 0 LSB .. plane (planes-1) MSB).
    var pixelBase = _HEADER_LENGTH + paletteBytes;
    for (var p = 0; p < planes; ++p) {
      var planeOffset = pixelBase + p * planeSize;
      var mask = 1 << p;
      for (var y = 0; y < this._height; ++y) {
        var rowBase = planeOffset + y * bytesPerRow;
        var srcRow = y * this._width;
        for (var x = 0; x < this._width; ++x)
          if ((indices[srcRow + x] & mask) != 0)
            chunk[rowBase + (x >> 3)] |= (byte)(1 << (7 - (x & 7)));
      }
    }

    this._previousChunkSize = (uint)totalSize;
    ++this._frameNumber;

    packet = new(
      StreamIndex: this._requested.Index,
      Data: chunk,
      PresentationTimestamp: presentationTimestamp,
      DecodeTimestamp: presentationTimestamp,
      IsKeyFrame: true);
    return true;
  }

  public MediaStreamInfo DescribeStream()
    => this._stream ??= new() {
      Index = this._requested.Index,
      Kind = MediaStreamKind.Video,
      Codec = _TAG,
      Handler = _TAG,
      TimeBase = this._requested.TimeBase,
      FrameRate = this._requested.FrameRate,
      DeclaredFrameCount = this._requested.DeclaredFrameCount,
      Width = this._width,
      Height = this._height,
      BitsPerPixel = 8,
      Language = this._requested.Language,
      Name = this._requested.Name,
    };

  private static (ushort[] Palette12, byte[] Indices, int Planes) _QuantiseTo12BitPalette(RawImage frame) {
    var pixelCount = frame.Width * frame.Height;
    var rgb = frame.ToRgb24();

    // Collect unique 12-bit (4:4:4) colours; if <= 256 unique colours, encode losslessly at the 12-bit palette precision.
    var colorToIndex = new Dictionary<ushort, byte>(256);
    var paletteList = new List<ushort>(256);
    var indices = new byte[pixelCount];
    var overflow = false;

    for (var p = 0; p < pixelCount; ++p) {
      var r4 = (rgb[p * 3] + 8) * 15 / 255;
      var g4 = (rgb[p * 3 + 1] + 8) * 15 / 255;
      var b4 = (rgb[p * 3 + 2] + 8) * 15 / 255;
      var key = (ushort)((Math.Clamp(r4, 0, 15) << 8) | (Math.Clamp(g4, 0, 15) << 4) | Math.Clamp(b4, 0, 15));
      if (!colorToIndex.TryGetValue(key, out var idx)) {
        if (paletteList.Count >= 256) {
          overflow = true;
          break;
        }
        idx = (byte)paletteList.Count;
        colorToIndex[key] = idx;
        paletteList.Add(key);
      }

      indices[p] = idx;
    }

    if (!overflow) {
      var count = Math.Max(2, paletteList.Count);
      var planes = 1;
      while ((1 << planes) < count && planes < 8)
        ++planes;
      return ([.. paletteList], indices, planes);
    }

    // Fallback: uniform 6x7x6 12-bit cube + 4 grayscale entries (256 entries, 8 bitplanes).
    var pal = new ushort[256];
    var expanded = new byte[256 * 3];
    var slot = 0;
    for (var r = 0; r < 6; ++r)
      for (var g = 0; g < 7; ++g)
        for (var b = 0; b < 6; ++b) {
          var r4 = r * 15 / 5;
          var g4 = g * 15 / 6;
          var b4 = b * 15 / 5;
          pal[slot] = (ushort)((r4 << 8) | (g4 << 4) | b4);
          expanded[slot * 3] = (byte)((r4 << 4) | r4);
          expanded[slot * 3 + 1] = (byte)((g4 << 4) | g4);
          expanded[slot * 3 + 2] = (byte)((b4 << 4) | b4);
          ++slot;
        }
    for (var i = 0; i < 4; ++i) {
      var v4 = i * 15 / 3;
      pal[slot] = (ushort)((v4 << 8) | (v4 << 4) | v4);
      expanded[slot * 3] = (byte)((v4 << 4) | v4);
      expanded[slot * 3 + 1] = (byte)((v4 << 4) | v4);
      expanded[slot * 3 + 2] = (byte)((v4 << 4) | v4);
      ++slot;
    }

    var cache = new Dictionary<int, byte>(256);
    for (var p = 0; p < pixelCount; ++p) {
      var r = rgb[p * 3];
      var g = rgb[p * 3 + 1];
      var b = rgb[p * 3 + 2];
      var key = (r << 16) | (g << 8) | b;
      if (!cache.TryGetValue(key, out var best)) {
        var bestDist = int.MaxValue;
        best = 0;
        for (var i = 0; i < 256; ++i) {
          var dr = r - expanded[i * 3];
          var dg = g - expanded[i * 3 + 1];
          var db = b - expanded[i * 3 + 2];
          var dist = dr * dr + dg * dg + db * db;
          if (dist < bestDist) {
            bestDist = dist;
            best = (byte)i;
            if (dist == 0)
              break;
          }
        }
        cache[key] = best;
      }

      indices[p] = best;
    }

    return (pal, indices, 8);
  }
}
