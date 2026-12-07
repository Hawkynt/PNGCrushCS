using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using FileFormat.Bmp;
using FileFormat.Core;

namespace FileFormat.MtvVideo;

/// <summary>Writes uncompressed BI_RGB frames (and optional MP3 audio subchunks) into an MTV (<c>.mtv</c>) file.</summary>
[VerifiedBy(ConformanceOracle.FFmpeg)]
public sealed class MtvVideoWriter : IVideoContainerWriter<MtvVideoWriter> {

  private readonly int _width;
  private readonly int _height;
  private readonly int _bpp;
  private readonly bool _topDown;
  private readonly int _srcStride;
  private readonly int _imageSegmentSize;
  private readonly ushort _audioBitrate;
  private readonly ushort _audioSubsegments;
  private readonly List<byte[]> _videoFrames = [];
  private readonly List<byte[]> _audioChunks = [];
  private bool _finished;

  private MtvVideoWriter(IReadOnlyList<MediaStreamInfo> streams, VideoMetadata metadata) {
    ArgumentNullException.ThrowIfNull(streams);
    ArgumentNullException.ThrowIfNull(metadata);
    if (streams.Count is < 1 or > 2)
      throw new NotSupportedException($"MTV holds one video stream and at most one MP3 audio stream; received {streams.Count}.");

    var video = streams[0];
    if (video.Index != 0 || video.Kind != MediaStreamKind.Video || video.Codec.Value != 0)
      throw new NotSupportedException("MTV stream 0 must be uncompressed BI_RGB video.");

    var imgBytes = (long)video.Width * video.Height * 2L;
    if (video.Width <= 0 || video.Height <= 0 || imgBytes > ushort.MaxValue)
      throw new NotSupportedException($"MTV 16-bit image segment size must fit in 1..65535 bytes; {video.Width}x{video.Height} requires {imgBytes}.");

    var bpp = video.BitsPerPixel > 0 ? video.BitsPerPixel : 24;
    var topDown = false;
    if (video.CodecPrivateData.Length >= BitmapInfoHeader.StructSize) {
      var bih = BitmapInfoHeader.ReadFrom(video.CodecPrivateData.Span);
      bpp = bih.BitsPerPixel;
      topDown = bih.Height < 0;
    }

    if (bpp is not (24 or 32))
      throw new NotSupportedException($"MTV writer accepts 24-bit BGR or 32-bit BGRA BI_RGB video, not {bpp}-bit.");

    this._width = video.Width;
    this._height = video.Height;
    this._bpp = bpp;
    this._topDown = topDown;
    this._srcStride = ((video.Width * bpp + 7) / 8 + 3) & ~3;
    this._imageSegmentSize = (int)imgBytes;

    var fps = video.FrameRate is { IsKnown: true, Numerator: > 0, Denominator: > 0 }
      ? Math.Clamp((int)Math.Round((double)video.FrameRate.Numerator / video.FrameRate.Denominator), 1, 60)
      : 16;
    this._audioSubsegments = 1;
    this._audioBitrate = checked((ushort)(fps * 4 * this._audioSubsegments));
  }

  public static string PrimaryExtension => ".mtv";
  public static string[] FileExtensions => [".mtv"];

  public static MtvVideoWriter Create(IReadOnlyList<MediaStreamInfo> streams, VideoMetadata metadata)
    => new(streams, metadata);

  public void WritePacket(CodedPacket packet) {
    if (this._finished)
      throw new InvalidOperationException("MTV writer has already been finished.");

    if (packet.StreamIndex == 0) {
      this._videoFrames.Add(_BiRgbToRgb565BeBottomUp(packet.Data.Span, this._width, this._height, this._bpp, this._topDown, this._srcStride));
    } else if (packet.StreamIndex == 1) {
      this._audioChunks.Add(packet.Data.ToArray());
    } else {
      throw new ArgumentOutOfRangeException(nameof(packet), packet.StreamIndex, "MTV supports only stream 0 (video) and stream 1 (audio).");
    }
  }

  public byte[] Finish() {
    if (this._finished)
      throw new InvalidOperationException("MTV writer has already been finished.");
    if (this._videoFrames.Count == 0)
      throw new InvalidDataException("MTV requires at least one video frame.");

    this._finished = true;

    var audioSlotBytes = this._audioSubsegments * MtvVideoContainer.AudioSubsegmentSize;
    var fullSegBytes = audioSlotBytes + this._imageSegmentSize;
    var totalSize = checked(MtvVideoContainer.HeaderSize + this._videoFrames.Count * fullSegBytes);
    var output = new byte[totalSize];

    // 512-byte AMV/MP3 header
    output[0] = (byte)'A'; output[1] = (byte)'M'; output[2] = (byte)'V';
    BinaryPrimitives.WriteUInt32LittleEndian(output.AsSpan(3, 4), checked((uint)totalSize));
    BinaryPrimitives.WriteUInt32LittleEndian(output.AsSpan(7, 4), checked((uint)(totalSize / 512)));
    output[43] = (byte)'M'; output[44] = (byte)'P'; output[45] = (byte)'3';
    BinaryPrimitives.WriteUInt16LittleEndian(output.AsSpan(46, 2), this._audioBitrate);
    output[51] = 16; // 16 bpp RGB565BE
    BinaryPrimitives.WriteUInt16LittleEndian(output.AsSpan(52, 2), checked((ushort)this._width));
    BinaryPrimitives.WriteUInt16LittleEndian(output.AsSpan(54, 2), checked((ushort)this._height));
    BinaryPrimitives.WriteUInt16LittleEndian(output.AsSpan(56, 2), checked((ushort)this._imageSegmentSize));
    BinaryPrimitives.WriteUInt16LittleEndian(output.AsSpan(62, 2), this._audioSubsegments);

    var pos = MtvVideoContainer.HeaderSize;
    var audioIdx = 0;
    for (var i = 0; i < this._videoFrames.Count; ++i) {
      // Each full segment places audioSubsegments * 512-byte MP3 slots immediately before the RGB565BE frame.
      for (var sub = 0; sub < this._audioSubsegments; ++sub) {
        if (audioIdx < this._audioChunks.Count) {
          var chunk = this._audioChunks[audioIdx++];
          chunk.AsSpan(0, Math.Min(chunk.Length, MtvVideoContainer.AudioSubchunkDataSize))
            .CopyTo(output.AsSpan(pos + MtvVideoContainer.AudioPaddingSize));
        }
        pos += MtvVideoContainer.AudioSubsegmentSize;
      }

      this._videoFrames[i].CopyTo(output.AsSpan(pos));
      pos += this._imageSegmentSize;
    }

    return output;
  }

  private static byte[] _BiRgbToRgb565BeBottomUp(ReadOnlySpan<byte> src, int width, int height, int bpp, bool topDown, int srcStride) {
    var required = checked(srcStride * height);
    if (src.Length < required)
      throw new InvalidDataException($"MTV video frame requires {required} bytes; received {src.Length}.");

    var srcPxBytes = bpp / 8;
    var dst = new byte[checked(width * height * 2)];
    for (var y = 0; y < height; ++y) {
      var srcY = topDown ? y : (height - 1 - y);
      var sRow = src.Slice(srcY * srcStride, width * srcPxBytes);
      var dstRow = dst.AsSpan((height - 1 - y) * width * 2, width * 2);
      for (var x = 0; x < width; ++x) {
        var b = sRow[x * srcPxBytes];
        var g = sRow[x * srcPxBytes + 1];
        var r = sRow[x * srcPxBytes + 2];
        var rgb565 = (ushort)(((r >> 3) << 11) | ((g >> 2) << 5) | (b >> 3));
        BinaryPrimitives.WriteUInt16BigEndian(dstRow.Slice(x * 2, 2), rgb565);
      }
    }

    return dst;
  }
}
