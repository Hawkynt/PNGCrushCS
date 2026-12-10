using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using FileFormat.Bmp;
using FileFormat.Core;

namespace FileFormat.Filmstrip;

/// <summary>Writes uncompressed video packets as an Adobe Filmstrip (<c>.flm</c>) RGBA stream with a 36-byte <c>Rand</c> trailer.</summary>
[VerifiedBy(ConformanceOracle.FFmpeg)]
public sealed class FilmstripWriter : IVideoContainerWriter<FilmstripWriter> {

  private readonly int _width;
  private readonly int _height;
  private readonly int _bitsPerPixel;
  private readonly bool _topDown;
  private readonly int _srcStride;
  private readonly int _fps;
  private readonly MemoryStream _body = new();
  private int _frameCount;
  private bool _finished;

  private FilmstripWriter(IReadOnlyList<MediaStreamInfo> streams, VideoMetadata metadata) {
    ArgumentNullException.ThrowIfNull(streams);
    ArgumentNullException.ThrowIfNull(metadata);

    if (streams.Count != 1)
      throw new NotSupportedException($"Adobe Filmstrip carries exactly one video stream; {streams.Count} were supplied.");

    var stream = streams[0];
    ArgumentNullException.ThrowIfNull(stream);

    if (stream.Index != 0 || stream.Kind != MediaStreamKind.Video)
      throw new NotSupportedException("Adobe Filmstrip requires a single video stream at index 0.");

    if (stream.Codec.Value != 0)
      throw new NotSupportedException($"Adobe Filmstrip carries uncompressed BI_RGB pixels, not '{stream.Codec}'.");

    if (stream.Width is <= 0 or > ushort.MaxValue || stream.Height is <= 0 or > ushort.MaxValue)
      throw new NotSupportedException($"Adobe Filmstrip dimensions must fit in 1..65535; received {stream.Width}x{stream.Height}.");

    var bpp = stream.BitsPerPixel > 0 ? stream.BitsPerPixel : 32;
    var topDown = true;
    if (stream.CodecPrivateData.Length >= BitmapInfoHeader.StructSize) {
      var bih = BitmapInfoHeader.ReadFrom(stream.CodecPrivateData.Span);
      bpp = bih.BitsPerPixel;
      topDown = bih.Height < 0;
    }

    if (bpp is not (24 or 32))
      throw new NotSupportedException($"Adobe Filmstrip writer supports 24-bit BGR or 32-bit BGRA BI_RGB streams, not {bpp}-bit.");

    this._width = stream.Width;
    this._height = stream.Height;
    this._bitsPerPixel = bpp;
    this._topDown = topDown;
    var bytesPerRow = (this._width * bpp + 7) / 8;
    this._srcStride = (bytesPerRow + 3) & ~3;
    this._fps = stream.FrameRate is { IsKnown: true, Numerator: > 0, Denominator: > 0 } rate
      ? Math.Clamp((int)Math.Round((double)rate.Numerator / rate.Denominator), 1, ushort.MaxValue)
      : 25;
  }

  public static string PrimaryExtension => ".flm";
  public static string[] FileExtensions => [".flm"];

  public static FilmstripWriter Create(IReadOnlyList<MediaStreamInfo> streams, VideoMetadata metadata)
    => new(streams, metadata);

  public void WritePacket(CodedPacket packet) {
    if (this._finished)
      throw new InvalidOperationException("Adobe Filmstrip writer has already been finished.");
    if (packet.StreamIndex != 0)
      throw new ArgumentOutOfRangeException(nameof(packet), packet.StreamIndex, "Adobe Filmstrip has only stream 0.");

    var required = checked(this._srcStride * this._height);
    var src = packet.Data.Span;
    if (src.Length < required)
      throw new InvalidDataException(
        $"Adobe Filmstrip frame needs {required} bytes of {this._bitsPerPixel}-bit BI_RGB pixels; received {src.Length}.");

    var rgbaRow = new byte[checked(this._width * 4)];
    var srcPixelBytes = this._bitsPerPixel / 8;

    for (var y = 0; y < this._height; ++y) {
      var srcY = this._topDown ? y : (this._height - 1 - y);
      var srcRow = src.Slice(srcY * this._srcStride, this._width * srcPixelBytes);
      for (var x = 0; x < this._width; ++x) {
        var so = x * srcPixelBytes;
        var doff = x * 4;
        rgbaRow[doff] = srcRow[so + 2];     // R
        rgbaRow[doff + 1] = srcRow[so + 1]; // G
        rgbaRow[doff + 2] = srcRow[so];     // B
        rgbaRow[doff + 3] = srcPixelBytes == 4 ? srcRow[so + 3] : (byte)255;
      }

      this._body.Write(rgbaRow);
    }

    ++this._frameCount;
  }

  public byte[] Finish() {
    if (this._finished)
      throw new InvalidOperationException("Adobe Filmstrip writer has already been finished.");
    if (this._frameCount == 0)
      throw new InvalidDataException("Adobe Filmstrip requires at least one frame.");

    this._finished = true;

    Span<byte> trailer = stackalloc byte[FilmstripContainer.TrailerLength];
    trailer.Clear();
    BinaryPrimitives.WriteUInt32BigEndian(trailer[0..4], FilmstripContainer.MagicRand);
    BinaryPrimitives.WriteUInt32BigEndian(trailer[4..8], (uint)this._frameCount);
    BinaryPrimitives.WriteUInt16BigEndian(trailer[8..10], 0); // packing = 0 (uncompressed RGBA)
    BinaryPrimitives.WriteUInt16BigEndian(trailer[10..12], 0); // reserved
    BinaryPrimitives.WriteUInt16BigEndian(trailer[12..14], (ushort)this._width);
    BinaryPrimitives.WriteUInt16BigEndian(trailer[14..16], (ushort)this._height);
    BinaryPrimitives.WriteUInt16BigEndian(trailer[16..18], 0); // leading = 0
    BinaryPrimitives.WriteUInt16BigEndian(trailer[18..20], (ushort)this._fps);

    this._body.Write(trailer);
    return this._body.ToArray();
  }
}
