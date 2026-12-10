using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Text;
using FileFormat.Bmp;
using FileFormat.Core;

namespace FileFormat.SerVideo;

/// <summary>Writes uncompressed video packets as a SER v3 (<c>LUCAM-RECORDER</c>) astronomical capture file.</summary>
[VerifiedBy(ConformanceOracle.FFmpeg)]
public sealed class SerVideoWriter : IVideoContainerWriter<SerVideoWriter> {

  private readonly byte[] _headerTemplate;
  private readonly bool _isRawPassthrough;
  private readonly int _width;
  private readonly int _height;
  private readonly int _bitsPerPixel;
  private readonly bool _topDown;
  private readonly int _srcStride;
  private readonly int _dstRowBytes;
  private readonly Rational _timeBase;
  private readonly long _baseUtcTicks;
  private readonly MemoryStream _body = new();
  private readonly List<long> _timestamps = [];
  private int _frameCount;
  private bool _finished;

  private SerVideoWriter(IReadOnlyList<MediaStreamInfo> streams, VideoMetadata metadata) {
    ArgumentNullException.ThrowIfNull(streams);
    ArgumentNullException.ThrowIfNull(metadata);

    if (streams.Count != 1)
      throw new NotSupportedException($"SER carries exactly one video stream; {streams.Count} were supplied.");

    var stream = streams[0];
    ArgumentNullException.ThrowIfNull(stream);

    if (stream.Index != 0 || stream.Kind != MediaStreamKind.Video)
      throw new NotSupportedException("SER requires a single video stream at index 0.");

    if (stream.Width <= 0 || stream.Height <= 0)
      throw new NotSupportedException($"SER requires positive frame dimensions; received {stream.Width}x{stream.Height}.");

    this._width = stream.Width;
    this._height = stream.Height;
    this._timeBase = stream.TimeBase;
    this._baseUtcTicks = metadata.CreationTime?.UtcDateTime.Ticks ?? 0L;

    if (stream.Codec.EqualsIgnoringCase(SerVideoReader.RawSerCodec)
        && stream.CodecPrivateData.Length >= SerVideoReader.HeaderLength
        && stream.CodecPrivateData.Span[..14].SequenceEqual("LUCAM-RECORDER"u8)) {
      this._isRawPassthrough = true;
      this._headerTemplate = stream.CodecPrivateData.Span[..SerVideoReader.HeaderLength].ToArray();
      return;
    }

    if (stream.Codec.Value != 0)
      throw new NotSupportedException($"SER carries uncompressed BI_RGB or SERR raw pixels, not '{stream.Codec}'.");

    var bpp = stream.BitsPerPixel > 0 ? stream.BitsPerPixel : 24;
    var topDown = false;
    if (stream.CodecPrivateData.Length >= BitmapInfoHeader.StructSize) {
      var bih = BitmapInfoHeader.ReadFrom(stream.CodecPrivateData.Span);
      bpp = bih.BitsPerPixel;
      topDown = bih.Height < 0;
    }

    if (bpp is not (8 or 24 or 32))
      throw new NotSupportedException($"SER BI_RGB writer supports 8-bit gray, 24-bit BGR or 32-bit BGRA streams, not {bpp}-bit.");

    this._bitsPerPixel = bpp;
    this._topDown = topDown;
    var rawSrcRow = (this._width * bpp + 7) / 8;
    this._srcStride = (rawSrcRow + 3) & ~3;
    var colorId = bpp == 8 ? SerVideoReader.ColorMono : SerVideoReader.ColorBgr;
    this._dstRowBytes = bpp == 8 ? this._width : checked(this._width * 3);

    this._headerTemplate = _BuildHeader(this._width, this._height, colorId, 8, metadata);
  }

  public static string PrimaryExtension => ".ser";
  public static string[] FileExtensions => [".ser"];

  public static SerVideoWriter Create(IReadOnlyList<MediaStreamInfo> streams, VideoMetadata metadata)
    => new(streams, metadata);

  public void WritePacket(CodedPacket packet) {
    if (this._finished)
      throw new InvalidOperationException("SER writer has already been finished.");
    if (packet.StreamIndex != 0)
      throw new ArgumentOutOfRangeException(nameof(packet), packet.StreamIndex, "SER has only stream 0.");

    if (this._isRawPassthrough) {
      this._body.Write(packet.Data.Span);
    } else {
      var required = checked(this._srcStride * this._height);
      var src = packet.Data.Span;
      if (src.Length < required)
        throw new InvalidDataException($"SER frame needs {required} bytes of {this._bitsPerPixel}-bit BI_RGB pixels; received {src.Length}.");

      var rowBuf = new byte[this._dstRowBytes];
      for (var y = 0; y < this._height; ++y) {
        var srcY = this._topDown ? y : (this._height - 1 - y);
        var srcRow = src.Slice(srcY * this._srcStride, this._srcStride);
        if (this._bitsPerPixel == 32) {
          for (var x = 0; x < this._width; ++x) {
            rowBuf[x * 3] = srcRow[x * 4];
            rowBuf[x * 3 + 1] = srcRow[x * 4 + 1];
            rowBuf[x * 3 + 2] = srcRow[x * 4 + 2];
          }
          this._body.Write(rowBuf);
        } else {
          this._body.Write(srcRow[..this._dstRowBytes]);
        }
      }
    }

    if (this._baseUtcTicks > 0 && packet.PresentationTimestamp.HasValue) {
      var deltaTicks = this._timeBase is { IsKnown: true, Numerator: > 0, Denominator: > 0 }
        ? packet.PresentationTimestamp.Value * 10_000_000L * this._timeBase.Numerator / this._timeBase.Denominator
        : packet.PresentationTimestamp.Value * 400_000L;
      this._timestamps.Add(this._baseUtcTicks + Math.Max(0L, deltaTicks));
    }

    ++this._frameCount;
  }

  public byte[] Finish() {
    if (this._finished)
      throw new InvalidOperationException("SER writer has already been finished.");

    this._finished = true;
    BinaryPrimitives.WriteInt32LittleEndian(this._headerTemplate.AsSpan(38), this._frameCount);

    var trailerBytes = this._timestamps.Count == this._frameCount && this._frameCount > 0
      ? this._frameCount * 8
      : 0;

    var result = new byte[SerVideoReader.HeaderLength + this._body.Length + trailerBytes];
    this._headerTemplate.CopyTo(result, 0);
    this._body.TryGetBuffer(out var seg);
    seg.AsSpan().CopyTo(result.AsSpan(SerVideoReader.HeaderLength));

    if (trailerBytes > 0) {
      var off = SerVideoReader.HeaderLength + seg.Count;
      for (var i = 0; i < this._frameCount; ++i)
        BinaryPrimitives.WriteInt64LittleEndian(result.AsSpan(off + i * 8), this._timestamps[i]);
    }

    return result;
  }

  private static byte[] _BuildHeader(int width, int height, int colorId, int depth, VideoMetadata metadata) {
    var hdr = new byte[SerVideoReader.HeaderLength];
    "LUCAM-RECORDER"u8.CopyTo(hdr);
    BinaryPrimitives.WriteInt32LittleEndian(hdr.AsSpan(14), 0); // LuID
    BinaryPrimitives.WriteInt32LittleEndian(hdr.AsSpan(18), colorId);
    BinaryPrimitives.WriteInt32LittleEndian(hdr.AsSpan(22), 0); // 0 = little-endian samples per SER v3 quirk
    BinaryPrimitives.WriteInt32LittleEndian(hdr.AsSpan(26), width);
    BinaryPrimitives.WriteInt32LittleEndian(hdr.AsSpan(30), height);
    BinaryPrimitives.WriteInt32LittleEndian(hdr.AsSpan(34), depth);
    BinaryPrimitives.WriteInt32LittleEndian(hdr.AsSpan(38), 0); // FrameCount patched in Finish

    _WriteFixedAscii(hdr.AsSpan(42, 40), metadata.Artist);
    _WriteFixedAscii(hdr.AsSpan(82, 40), metadata.EncodedBy);
    foreach (var entry in metadata.TextEntries) {
      if (entry.Keyword == "observer" && string.IsNullOrEmpty(metadata.Artist))
        _WriteFixedAscii(hdr.AsSpan(42, 40), entry.Text);
      else if (entry.Keyword == "instrument" && string.IsNullOrEmpty(metadata.EncodedBy))
        _WriteFixedAscii(hdr.AsSpan(82, 40), entry.Text);
      else if (entry.Keyword == "telescope")
        _WriteFixedAscii(hdr.AsSpan(122, 40), entry.Text);
    }

    if (metadata.CreationTime is { } dt) {
      BinaryPrimitives.WriteInt64LittleEndian(hdr.AsSpan(162), dt.LocalDateTime.Ticks);
      BinaryPrimitives.WriteInt64LittleEndian(hdr.AsSpan(170), dt.UtcDateTime.Ticks);
    }

    return hdr;
  }

  private static void _WriteFixedAscii(Span<byte> dest, string? text) {
    if (string.IsNullOrEmpty(text))
      return;
    var bytes = Encoding.ASCII.GetBytes(text);
    bytes.AsSpan(0, Math.Min(dest.Length, bytes.Length)).CopyTo(dest);
  }
}
