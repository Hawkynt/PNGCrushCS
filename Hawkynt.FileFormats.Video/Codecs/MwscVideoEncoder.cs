using System;
using System.Buffers.Binary;
using System.IO;
using System.IO.Compression;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>Encodes MatchWare Screen Capture Codec (<c>MWSC</c>) video.</summary>
/// <remarks>
/// Inverse of <see cref="MwscVideoDecoder"/> and verified frame-for-frame against FFmpeg's
/// LGPL-2.1-or-later <c>libavcodec/mwsc.c</c> decoder.
/// <para/>
/// Each packet is a single zlib stream wrapping bottom-up 24-bit BGR run-length commands. Each
/// command begins with three little-endian value bytes and an opcode byte: opcodes <c>1..254</c>
/// repeat the 24-bit BGR pixel that many times, opcode <c>0</c> extends the repeat count to a
/// following 32-bit little-endian integer, and opcode <c>255</c> copies the 24-bit count of
/// unchanged pixels from the previous frame.
/// <para/>
/// Key frames emit only fill runs (no opcode 255) and are written on frame 0 and every 120 frames.
/// </remarks>
[VerifiedBy(ConformanceOracle.FFmpeg)]
public sealed class MwscVideoEncoder : IVideoCodecEncoder<MwscVideoEncoder> {

  private const int _KEY_FRAME_INTERVAL = 120;
  private const int _MAX_COPY_RUN = 0xFFFFFF;

  private static readonly CodecTag _Tag = CodecTag.FromCharacters("MWSC");

  private readonly MediaStreamInfo _stream;
  private readonly int _width;
  private readonly int _height;
  private readonly int _totalPixels;
  private byte[]? _previousBottomUp;
  private int _framesSinceKeyFrame;

  private MwscVideoEncoder(MediaStreamInfo stream) {
    this._width = stream.Width;
    this._height = stream.Height;
    this._totalPixels = checked(stream.Width * stream.Height);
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
      BitsPerPixel = 24,
      Language = stream.Language,
      Name = stream.Name,
    };
  }

  public static string CodecName => "MatchWare Screen Capture Codec";

  public static CodecTag Codec => _Tag;

  public static MwscVideoEncoder Create(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    if (stream.Kind != MediaStreamKind.Video)
      throw new NotSupportedException("MWSC can only encode a video stream.");
    if (stream.Width <= 0 || stream.Height <= 0)
      throw new InvalidDataException(
        $"MWSC stream {stream.Index} states a picture of {stream.Width}x{stream.Height}, which has no pixels.");
    if ((long)stream.Width * stream.Height * 3 > int.MaxValue)
      throw new InvalidDataException($"MWSC stream {stream.Index}'s frame is too large to hold in memory.");

    return new(stream);
  }

  public bool TryEncode(RawImage frame, long? presentationTimestamp, out CodedPacket packet) {
    var prepared = LosslessEncoderInput.Prepare(frame, PixelFormat.Bgr24, this._width, this._height, CodecName);
    var currentBottomUp = this._FlipBottomUp(prepared.PixelData);
    var isKeyFrame = this._previousBottomUp is null || this._framesSinceKeyFrame >= _KEY_FRAME_INTERVAL;

    using var commands = new MemoryStream(Math.Max(64, this._totalPixels));
    var previous = isKeyFrame ? null : this._previousBottomUp;
    Span<byte> lenBytes = stackalloc byte[4];
    var index = 0;

    while (index < this._totalPixels) {
      if (previous is not null && _PixelsEqual(currentBottomUp, previous, index)) {
        var copyCount = 1;
        while (index + copyCount < this._totalPixels
               && copyCount < _MAX_COPY_RUN
               && _PixelsEqual(currentBottomUp, previous, index + copyCount))
          ++copyCount;

        commands.WriteByte((byte)copyCount);
        commands.WriteByte((byte)(copyCount >> 8));
        commands.WriteByte((byte)(copyCount >> 16));
        commands.WriteByte(255);
        index += copyCount;
        continue;
      }

      var at = index * 3;
      var b = currentBottomUp[at];
      var g = currentBottomUp[at + 1];
      var r = currentBottomUp[at + 2];
      var runCount = 1;
      while (index + runCount < this._totalPixels
             && (previous is null || !_PixelsEqual(currentBottomUp, previous, index + runCount))) {
        var next = (index + runCount) * 3;
        if (currentBottomUp[next] != b || currentBottomUp[next + 1] != g || currentBottomUp[next + 2] != r)
          break;
        ++runCount;
      }

      commands.WriteByte(b);
      commands.WriteByte(g);
      commands.WriteByte(r);
      if (runCount <= 254) {
        commands.WriteByte((byte)runCount);
      } else {
        commands.WriteByte(0);
        BinaryPrimitives.WriteUInt32LittleEndian(lenBytes, checked((uint)runCount));
        commands.Write(lenBytes);
      }

      index += runCount;
    }

    this._previousBottomUp = currentBottomUp;
    this._framesSinceKeyFrame = isKeyFrame ? 1 : this._framesSinceKeyFrame + 1;

    using var output = new MemoryStream();
    using (var zlib = new ZLibStream(output, CompressionLevel.Optimal, leaveOpen: true))
      zlib.Write(commands.GetBuffer(), 0, (int)commands.Length);

    packet = new(
      this._stream.Index,
      output.ToArray(),
      PresentationTimestamp: presentationTimestamp,
      DecodeTimestamp: presentationTimestamp,
      Duration: 1,
      IsKeyFrame: isKeyFrame);
    return true;
  }

  public MediaStreamInfo DescribeStream() => this._stream;

  private byte[] _FlipBottomUp(byte[] topDown) {
    var rowBytes = this._width * 3;
    var result = new byte[topDown.Length];
    for (var row = 0; row < this._height; ++row)
      Buffer.BlockCopy(topDown, row * rowBytes, result, (this._height - 1 - row) * rowBytes, rowBytes);
    return result;
  }

  private static bool _PixelsEqual(byte[] a, byte[] b, int pixelIndex) {
    var at = pixelIndex * 3;
    return a[at] == b[at] && a[at + 1] == b[at + 1] && a[at + 2] == b[at + 2];
  }
}
