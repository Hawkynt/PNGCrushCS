using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using FileFormat.Bmp;
using FileFormat.Core;

namespace FileFormat.SegaFilm;

/// <summary>Writes Cinepak (<c>cvid</c>) or uncompressed RGB24 video (and optional audio) into a Sega FILM / CPK (<c>.cpk</c>) file.</summary>
[VerifiedBy(ConformanceOracle.FFmpeg)]
public sealed class SegaFilmWriter : IVideoContainerWriter<SegaFilmWriter> {

  private readonly record struct _WrittenSample(uint Offset, uint Size, uint Info1, uint Info2);

  private readonly IReadOnlyList<MediaStreamInfo> _streams;
  private readonly int _videoIndex = -1;
  private readonly int _audioIndex = -1;
  private readonly bool _isCinepak;
  private readonly int _rawBpp;
  private readonly bool _rawTopDown;
  private readonly int _rawSrcStride;
  private readonly uint _baseClock;
  private readonly MemoryStream _payloads = new();
  private readonly List<_WrittenSample> _samples = [];
  private uint _videoOrdinal;
  private bool _finished;

  private SegaFilmWriter(IReadOnlyList<MediaStreamInfo> streams, VideoMetadata metadata) {
    ArgumentNullException.ThrowIfNull(streams);
    ArgumentNullException.ThrowIfNull(metadata);
    if (streams.Count is < 1 or > 2)
      throw new NotSupportedException($"Sega FILM carries one video stream and at most one audio stream; received {streams.Count}.");

    this._streams = streams;
    for (var i = 0; i < streams.Count; ++i) {
      var s = streams[i];
      if (s.Index != i)
        throw new NotSupportedException("Sega FILM stream indices must be consecutive starting at 0.");
      if (s.Kind == MediaStreamKind.Video) {
        if (this._videoIndex >= 0)
          throw new NotSupportedException("Sega FILM supports only one video stream.");
        this._videoIndex = i;
        if (s.Codec.EqualsIgnoringCase(CodecTag.FromCharacters("cvid"))) {
          this._isCinepak = true;
        } else if (s.Codec.Value == 0) {
          this._isCinepak = false;
          var bpp = s.BitsPerPixel > 0 ? s.BitsPerPixel : 24;
          var topDown = false;
          if (s.CodecPrivateData.Length >= BitmapInfoHeader.StructSize) {
            var bih = BitmapInfoHeader.ReadFrom(s.CodecPrivateData.Span);
            bpp = bih.BitsPerPixel;
            topDown = bih.Height < 0;
          }
          if (bpp is not (24 or 32))
            throw new NotSupportedException($"Sega FILM raw video requires 24-bit BGR or 32-bit BGRA BI_RGB, not {bpp}-bit.");
          this._rawBpp = bpp;
          this._rawTopDown = topDown;
          this._rawSrcStride = ((s.Width * bpp + 7) / 8 + 3) & ~3;
        } else {
          throw new NotSupportedException($"Sega FILM supports Cinepak ('cvid') or uncompressed RGB24 video, not '{s.Codec}'.");
        }

        if (s.Width <= 0 || s.Height <= 0)
          throw new NotSupportedException($"Sega FILM requires positive frame dimensions; received {s.Width}x{s.Height}.");

        this._baseClock = s.TimeBase is { IsKnown: true, Numerator: 1, Denominator: > 0 }
          ? checked((uint)s.TimeBase.Denominator)
          : s.FrameRate is { IsKnown: true, Numerator: > 0, Denominator: > 0 }
            ? checked((uint)Math.Max(1, Math.Round((double)s.FrameRate.Numerator / s.FrameRate.Denominator)))
            : 15u;
      } else if (s.Kind == MediaStreamKind.Audio) {
        if (this._audioIndex >= 0)
          throw new NotSupportedException("Sega FILM supports at most one audio stream.");
        this._audioIndex = i;
      } else {
        throw new NotSupportedException($"Sega FILM does not support stream kind {s.Kind}.");
      }
    }

    if (this._videoIndex < 0)
      throw new NotSupportedException("Sega FILM requires a video stream.");
  }

  public static string PrimaryExtension => ".cpk";
  public static string[] FileExtensions => [".cpk", ".cak", ".film"];

  public static SegaFilmWriter Create(IReadOnlyList<MediaStreamInfo> streams, VideoMetadata metadata)
    => new(streams, metadata);

  public void WritePacket(CodedPacket packet) {
    if (this._finished)
      throw new InvalidOperationException("Sega FILM writer has already been finished.");
    if ((uint)packet.StreamIndex >= (uint)this._streams.Count)
      throw new ArgumentOutOfRangeException(nameof(packet), packet.StreamIndex, "Packet names no declared Sega FILM stream.");

    var offset = checked((uint)this._payloads.Position);
    uint writtenSize;

    if (packet.StreamIndex == this._videoIndex) {
      if (this._isCinepak) {
        var segaCvid = _ToSegaCinepak(packet.Data.Span);
        this._payloads.Write(segaCvid);
        writtenSize = checked((uint)segaCvid.Length);
      } else {
        var v = this._streams[this._videoIndex];
        var rgb24 = _BiRgbToTopDownRgb24(packet.Data.Span, v.Width, v.Height, this._rawBpp, this._rawTopDown, this._rawSrcStride);
        this._payloads.Write(rgb24);
        writtenSize = checked((uint)rgb24.Length);
      }

      var pts = packet.PresentationTimestamp is >= 0 ? checked((uint)packet.PresentationTimestamp.Value) : this._videoOrdinal;
      var info1 = (pts & 0x7FFFFFFFu) | (packet.IsKeyFrame ? 0u : 0x80000000u);
      var info2 = packet.Duration is > 0 ? checked((uint)packet.Duration.Value) : 1u;
      this._samples.Add(new(offset, writtenSize, info1, info2));
      ++this._videoOrdinal;
    } else {
      this._payloads.Write(packet.Data.Span);
      writtenSize = checked((uint)packet.Data.Length);
      this._samples.Add(new(offset, writtenSize, 0xFFFFFFFFu, 1u));
    }
  }

  public byte[] Finish() {
    if (this._finished)
      throw new InvalidOperationException("Sega FILM writer has already been finished.");
    if (this._samples.Count == 0)
      throw new InvalidDataException("Sega FILM requires at least one packet.");

    this._finished = true;

    var stabSize = checked((uint)(16 + this._samples.Count * 16));
    var headerSize = checked(16u + 32u + stabSize);
    var video = this._streams[this._videoIndex];
    var audio = this._audioIndex >= 0 ? this._streams[this._audioIndex] : null;

    using var ms = new MemoryStream(checked((int)(headerSize + this._payloads.Length)));

    // FILM chunk (16 bytes)
    _WriteU32Be(ms, SegaFilmContainer.TagFilm);
    _WriteU32Be(ms, headerSize);
    _WriteU32Be(ms, 0x312E3039u); // "1.09"
    _WriteU32Be(ms, 0);

    // FDSC chunk (32 bytes)
    _WriteU32Be(ms, SegaFilmContainer.TagFdsc);
    _WriteU32Be(ms, 32);
    _WriteU32Be(ms, this._isCinepak ? SegaFilmContainer.TagCvid : SegaFilmContainer.TagRaw);
    _WriteU32Be(ms, checked((uint)video.Height));
    _WriteU32Be(ms, checked((uint)video.Width));
    ms.WriteByte(24);
    if (audio != null) {
      ms.WriteByte((byte)Math.Max(1, audio.Channels));
      ms.WriteByte((byte)(audio.BitsPerSample > 0 ? audio.BitsPerSample : 16));
      ms.WriteByte(audio.Codec.EqualsIgnoringCase(CodecTag.FromCharacters("ADX ")) ? (byte)2 : (byte)0);
      _WriteU16Be(ms, checked((ushort)Math.Clamp(audio.SampleRate > 0 ? audio.SampleRate : 22050, 1, ushort.MaxValue)));
    } else {
      ms.Write(stackalloc byte[5]);
    }
    ms.Write(stackalloc byte[6]);

    // STAB chunk
    _WriteU32Be(ms, SegaFilmContainer.TagStab);
    _WriteU32Be(ms, stabSize);
    _WriteU32Be(ms, this._baseClock);
    _WriteU32Be(ms, checked((uint)this._samples.Count));
    foreach (var sample in this._samples) {
      _WriteU32Be(ms, sample.Offset);
      _WriteU32Be(ms, sample.Size);
      _WriteU32Be(ms, sample.Info1);
      _WriteU32Be(ms, sample.Info2);
    }

    this._payloads.TryGetBuffer(out var seg);
    ms.Write(seg.AsSpan());
    return ms.ToArray();
  }

  private static byte[] _ToSegaCinepak(ReadOnlySpan<byte> pkt) {
    if (pkt.Length < 10)
      throw new InvalidDataException("Cinepak packet is shorter than its 10-byte frame header.");

    var stated = (pkt[1] << 16) | (pkt[2] << 8) | pkt[3];
    if (stated != pkt.Length && pkt.Length % Math.Max(1, stated) != 0)
      return pkt.ToArray(); // already in Sega Cinepak form

    var sega = new byte[pkt.Length + 2];
    pkt[..10].CopyTo(sega);
    var adjusted = pkt.Length - 8 + 2;
    sega[1] = (byte)(adjusted >> 16);
    sega[2] = (byte)(adjusted >> 8);
    sega[3] = (byte)adjusted;
    sega[10] = 0;
    sega[11] = 0;
    pkt[10..].CopyTo(sega.AsSpan(12));
    return sega;
  }

  private static byte[] _BiRgbToTopDownRgb24(ReadOnlySpan<byte> src, int width, int height, int bpp, bool topDown, int srcStride) {
    var required = checked(srcStride * height);
    if (src.Length < required)
      throw new InvalidDataException($"Sega FILM raw frame needs {required} bytes; received {src.Length}.");

    var srcPxBytes = bpp / 8;
    var dst = new byte[checked(width * height * 3)];
    for (var y = 0; y < height; ++y) {
      var srcY = topDown ? y : (height - 1 - y);
      var sRow = src.Slice(srcY * srcStride, width * srcPxBytes);
      var dRow = dst.AsSpan(y * width * 3, width * 3);
      for (var x = 0; x < width; ++x) {
        dRow[x * 3] = sRow[x * srcPxBytes + 2];
        dRow[x * 3 + 1] = sRow[x * srcPxBytes + 1];
        dRow[x * 3 + 2] = sRow[x * srcPxBytes];
      }
    }

    return dst;
  }

  private static void _WriteU16Be(Stream s, ushort v) {
    Span<byte> b = stackalloc byte[2];
    BinaryPrimitives.WriteUInt16BigEndian(b, v);
    s.Write(b);
  }

  private static void _WriteU32Be(Stream s, uint v) {
    Span<byte> b = stackalloc byte[4];
    BinaryPrimitives.WriteUInt32BigEndian(b, v);
    s.Write(b);
  }
}
