using System;
using System.Buffers.Binary;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>
/// Encodes classic 8-bit palettised Sierra VMD video (<c>VMDV</c>, version 1) with an 816-byte VMD
/// header in <see cref="MediaStreamInfo.CodecPrivateData"/> and dirty-rectangle method-2 packets.
/// </summary>
/// <remarks>
/// Packet framing and 816-byte header layout match <see cref="VmdVideoDecoder"/>,
/// <see cref="FileFormat.Vmd.VmdWriter"/>, and FFmpeg's LGPL-2.1-or-later <c>libavcodec/vmdvideo.c</c>
/// and <c>libavformat/sierravmd.c</c>.
/// </remarks>
[VerifiedBy(ConformanceOracle.FFmpeg)]
public sealed class VmdVideoEncoder : IVideoCodecEncoder<VmdVideoEncoder> {

  private static readonly CodecTag _Tag = CodecTag.FromCharacters("VMDV");
  private const int _HeaderLength = 816;
  private const int _RecordLength = 16;
  private const int _PaletteOffset = 28;
  private const int _PaletteLength = 768;
  private const byte _TypeVideo = 2;
  private const byte _MethodPlain = 2;
  private const byte _NewPaletteFlag = 0x02;

  private readonly MediaStreamInfo _requested;
  private readonly int _width;
  private readonly int _height;
  private readonly byte[] _header = new byte[_HeaderLength];
  private byte[] _palette6 = new byte[_PaletteLength];
  private byte[]? _previousIndices;
  private bool _paletteInitialized;
  private MediaStreamInfo? _stream;

  private VmdVideoEncoder(MediaStreamInfo stream) {
    this._requested = stream;
    this._width = stream.Width;
    this._height = stream.Height;

    // Default 6-bit VGA uniform 6x6x6 + greyscale palette in header (updated on first frame if indexed).
    _BuildUniformPalette6(this._palette6);
    _WriteHeader(this._header, this._width, this._height, this._palette6);
  }

  public static string CodecName => VmdVideoDecoder.CodecName;
  public static CodecTag Codec => _Tag;

  public static VmdVideoEncoder Create(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    if (stream.Kind != MediaStreamKind.Video)
      throw new NotSupportedException("Sierra VMD video can only encode a video stream.");
    if (stream.Width is <= 0 or > ushort.MaxValue || stream.Height is <= 0 or > ushort.MaxValue)
      throw new NotSupportedException($"Sierra VMD requires 1..65535 dimensions; received {stream.Width}x{stream.Height}.");

    return new(stream);
  }

  public bool TryEncode(RawImage frame, long? presentationTimestamp, out CodedPacket packet) {
    ArgumentNullException.ThrowIfNull(frame);
    if (frame.Width != this._width || frame.Height != this._height)
      throw new InvalidDataException($"Sierra VMD geometry is {this._width}x{this._height}; received {frame.Width}x{frame.Height}.");
    if (!frame.HasEnoughPixelData)
      throw new InvalidDataException("The source RawImage does not contain enough pixel data.");

    var framePalette6 = new byte[_PaletteLength];
    byte[] indices;
    if (frame.Format == PixelFormat.Indexed8 && frame.Palette is { Length: >= 3 }) {
      var entries = Math.Min(256, frame.Palette.Length / 3);
      for (var i = 0; i < entries * 3; ++i)
        framePalette6[i] = (byte)(frame.Palette[i] >> 2);
      indices = new byte[checked(this._width * this._height)];
      frame.PixelData.AsSpan(0, indices.Length).CopyTo(indices);
    } else {
      _BuildUniformPalette6(framePalette6);
      indices = _QuantizeToUniformPalette(frame.ToRgb24(), this._width, this._height);
    }

    var isKeyFrame = this._previousIndices == null;
    var sendPaletteUpdate = false;
    if (!this._paletteInitialized) {
      framePalette6.CopyTo(this._palette6, 0);
      framePalette6.CopyTo(this._header, _PaletteOffset);
      this._paletteInitialized = true;
      this._stream = null;
    } else if (!framePalette6.AsSpan().SequenceEqual(this._palette6)) {
      framePalette6.CopyTo(this._palette6, 0);
      sendPaletteUpdate = true;
    }

    var left = 0;
    var top = 0;
    var right = this._width - 1;
    var bottom = this._height - 1;
    if (!isKeyFrame && !sendPaletteUpdate) {
      if (!_FindDirtyBounds(indices, this._previousIndices!, this._width, this._height, out left, out top, out right, out bottom)) {
        // Unchanged frame: emit a 1x1 plain pixel at (0,0) so VMD always has a valid method byte.
        left = 0;
        top = 0;
        right = 0;
        bottom = 0;
      }
    }

    var rw = right - left + 1;
    var rh = bottom - top + 1;
    var paletteChunkLen = sendPaletteUpdate ? 2 + _PaletteLength : 0;
    var payloadLen = checked(paletteChunkLen + 1 + rw * rh);
    var packetBytes = new byte[checked(_RecordLength + payloadLen)];

    // 16-byte frame information record.
    packetBytes[0] = _TypeVideo;
    BinaryPrimitives.WriteUInt32LittleEndian(packetBytes.AsSpan(2, 4), checked((uint)payloadLen));
    BinaryPrimitives.WriteUInt16LittleEndian(packetBytes.AsSpan(6, 2), checked((ushort)left));
    BinaryPrimitives.WriteUInt16LittleEndian(packetBytes.AsSpan(8, 2), checked((ushort)top));
    BinaryPrimitives.WriteUInt16LittleEndian(packetBytes.AsSpan(10, 2), checked((ushort)right));
    BinaryPrimitives.WriteUInt16LittleEndian(packetBytes.AsSpan(12, 2), checked((ushort)bottom));
    packetBytes[15] = sendPaletteUpdate ? _NewPaletteFlag : (byte)0;

    var pos = _RecordLength;
    if (sendPaletteUpdate) {
      packetBytes[pos++] = 0;   // first entry
      packetBytes[pos++] = 255; // count - 1
      framePalette6.CopyTo(packetBytes, pos);
      pos += _PaletteLength;
    }

    packetBytes[pos++] = _MethodPlain;
    for (var y = top; y <= bottom; ++y) {
      indices.AsSpan(y * this._width + left, rw).CopyTo(packetBytes.AsSpan(pos, rw));
      pos += rw;
    }

    this._previousIndices = indices;
    packet = new(
      StreamIndex: this._requested.Index,
      Data: packetBytes,
      PresentationTimestamp: presentationTimestamp,
      DecodeTimestamp: presentationTimestamp,
      IsKeyFrame: isKeyFrame);
    return true;
  }

  public MediaStreamInfo DescribeStream()
    => this._stream ??= new() {
      Index = this._requested.Index,
      Kind = MediaStreamKind.Video,
      Codec = _Tag,
      Handler = _Tag,
      TimeBase = this._requested.TimeBase.IsKnown ? this._requested.TimeBase : new Rational(1, 10),
      FrameRate = this._requested.FrameRate.IsKnown ? this._requested.FrameRate : new Rational(10, 1),
      DeclaredFrameCount = this._requested.DeclaredFrameCount,
      Width = this._width,
      Height = this._height,
      BitsPerPixel = 8,
      CodecPrivateData = (byte[])this._header.Clone(),
      Language = this._requested.Language,
      Name = this._requested.Name,
    };

  private static void _WriteHeader(byte[] header, int width, int height, byte[] palette6) {
    Array.Clear(header);
    BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(0, 2), 814); // header length - 2
    BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(4, 2), 1);   // codec version 1 (classic palettised)
    BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(12, 2), checked((ushort)width));
    BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(14, 2), checked((ushort)height));
    BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(18, 2), 1);  // frames per block
    BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(20, 4), _HeaderLength);
    palette6.CopyTo(header, _PaletteOffset);
  }

  private static void _BuildUniformPalette6(byte[] palette6) {
    // 6x6x6 colour cube (indices 0..215) + 40 greyscale levels (indices 216..255), 6-bit VGA (0..63).
    var idx = 0;
    for (var r = 0; r < 6; ++r)
      for (var g = 0; g < 6; ++g)
        for (var b = 0; b < 6; ++b) {
          palette6[idx * 3] = (byte)(r * 63 / 5);
          palette6[idx * 3 + 1] = (byte)(g * 63 / 5);
          palette6[idx * 3 + 2] = (byte)(b * 63 / 5);
          ++idx;
        }

    for (var i = 0; i < 40; ++i) {
      var g = (byte)(i * 63 / 39);
      palette6[idx * 3] = g;
      palette6[idx * 3 + 1] = g;
      palette6[idx * 3 + 2] = g;
      ++idx;
    }
  }

  private static byte[] _QuantizeToUniformPalette(byte[] rgb24, int width, int height) {
    var count = checked(width * height);
    var indices = new byte[count];
    for (var i = 0; i < count; ++i) {
      var r = (rgb24[i * 3] * 5 + 127) / 255;
      var g = (rgb24[i * 3 + 1] * 5 + 127) / 255;
      var b = (rgb24[i * 3 + 2] * 5 + 127) / 255;
      indices[i] = (byte)(r * 36 + g * 6 + b);
    }

    return indices;
  }

  private static bool _FindDirtyBounds(
    byte[] current,
    byte[] previous,
    int width,
    int height,
    out int left,
    out int top,
    out int right,
    out int bottom) {
    left = width;
    top = height;
    right = -1;
    bottom = -1;

    for (var y = 0; y < height; ++y) {
      var row = y * width;
      for (var x = 0; x < width; ++x)
        if (current[row + x] != previous[row + x]) {
          if (x < left) left = x;
          if (x > right) right = x;
          if (y < top) top = y;
          if (y > bottom) bottom = y;
        }
    }

    return right >= left;
  }
}
