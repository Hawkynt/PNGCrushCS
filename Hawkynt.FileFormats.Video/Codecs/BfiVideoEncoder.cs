using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>
/// Encodes Brute Force &amp; Ignorance (<c>BFIV</c>) paletted video frames using all four BFI
/// compression opcodes (literal runs, dword LZ back-references, inter-frame unchanged skips, and
/// 2-byte word fills).
/// </summary>
/// <remarks>
/// Produces complete <c>IVAS</c> chunks carrying the 16-byte payload header, decompressed pixel count
/// and BFI bitstream matching <see cref="BfiVideoDecoder"/> and FFmpeg's LGPL-2.1-or-later
/// <c>libavcodec/bfi.c</c>.
/// </remarks>
[VerifiedBy(ConformanceOracle.FFmpeg)]
public sealed class BfiVideoEncoder : IVideoCodecEncoder<BfiVideoEncoder> {

  private static readonly CodecTag _TAG = CodecTag.FromCharacters("BFIV");
  private const int _PALETTE_BYTES = 768;
  private const int _IVAS_HEADER_LENGTH = 24;

  private readonly MediaStreamInfo _requested;
  private readonly int _width;
  private readonly int _height;
  private byte[]? _vgaPalette;
  private byte[]? _expandedPalette;
  private byte[]? _previous;
  private MediaStreamInfo? _stream;

  private BfiVideoEncoder(MediaStreamInfo stream) {
    this._requested = stream;
    this._width = stream.Width;
    this._height = stream.Height;
    if (stream.CodecPrivateData.Length == _PALETTE_BYTES)
      this._InstallVgaPalette(stream.CodecPrivateData.Span);
  }

  public static string CodecName => BfiVideoDecoder.CodecName;
  public static CodecTag Codec => _TAG;

  public static BfiVideoEncoder Create(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    if (stream.Kind != MediaStreamKind.Video)
      throw new NotSupportedException("BFI can only encode a video stream.");
    if (stream.Width is <= 0 or > 4096 || stream.Height is <= 0 or > 4096)
      throw new NotSupportedException(
        $"BFI requires frame dimensions in 1..4096; received {stream.Width}x{stream.Height}.");

    return new(stream);
  }

  public bool TryEncode(RawImage frame, long? presentationTimestamp, out CodedPacket packet) {
    ArgumentNullException.ThrowIfNull(frame);
    if (frame.Width != this._width || frame.Height != this._height)
      throw new InvalidDataException(
        $"BFI geometry is fixed at {this._width}x{this._height}; received {frame.Width}x{frame.Height}.");
    if (!frame.HasEnoughPixelData)
      throw new InvalidDataException("The source RawImage does not contain enough pixel data.");

    if (this._vgaPalette == null)
      this._InitPaletteFromFirstFrame(frame);

    var indices = this._QuantiseFrame(frame);
    var isKeyFrame = this._previous == null;
    var compressed = _Compress(indices, this._previous);
    this._previous = indices;

    var totalSize = checked(_IVAS_HEADER_LENGTH + 4 + compressed.Length);
    var chunk = new byte[totalSize];
    "IVAS"u8.CopyTo(chunk);
    BinaryPrimitives.WriteUInt32LittleEndian(chunk.AsSpan(4), (uint)totalSize);
    BinaryPrimitives.WriteUInt32LittleEndian(chunk.AsSpan(12), _IVAS_HEADER_LENGTH);
    BinaryPrimitives.WriteUInt32LittleEndian(chunk.AsSpan(20), _IVAS_HEADER_LENGTH);
    BinaryPrimitives.WriteUInt32LittleEndian(chunk.AsSpan(24), (uint)indices.Length);
    compressed.CopyTo(chunk.AsSpan(28));

    packet = new(
      StreamIndex: this._requested.Index,
      Data: chunk,
      PresentationTimestamp: presentationTimestamp,
      DecodeTimestamp: presentationTimestamp,
      IsKeyFrame: isKeyFrame);
    return true;
  }

  public MediaStreamInfo DescribeStream() {
    if (this._vgaPalette == null)
      this._InstallDefaultPalette();

    return this._stream ??= new() {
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
      CodecPrivateData = this._vgaPalette!,
      Language = this._requested.Language,
      Name = this._requested.Name,
    };
  }

  private void _InstallVgaPalette(ReadOnlySpan<byte> vga) {
    this._vgaPalette = vga.ToArray();
    this._expandedPalette = new byte[_PALETTE_BYTES];
    for (var i = 0; i < _PALETTE_BYTES; ++i)
      this._expandedPalette[i] = ChannelScaling.Expand6(vga[i]);
  }

  private void _InstallDefaultPalette() {
    var vga = new byte[_PALETTE_BYTES];
    var idx = 0;
    // 6x7x6 uniform 6-bit VGA cube (252 entries) + 4 grayscale steps = 256 entries.
    for (var r = 0; r < 6; ++r)
      for (var g = 0; g < 7; ++g)
        for (var b = 0; b < 6; ++b) {
          vga[idx * 3] = (byte)(r * 63 / 5);
          vga[idx * 3 + 1] = (byte)(g * 63 / 6);
          vga[idx * 3 + 2] = (byte)(b * 63 / 5);
          ++idx;
        }
    for (var i = 0; i < 4; ++i) {
      var gray = (byte)(i * 63 / 3);
      vga[idx * 3] = gray;
      vga[idx * 3 + 1] = gray;
      vga[idx * 3 + 2] = gray;
      ++idx;
    }

    this._InstallVgaPalette(vga);
  }

  private void _InitPaletteFromFirstFrame(RawImage frame) {
    if (frame.Format == PixelFormat.Indexed8 && frame.Palette is { Length: >= 3 }) {
      var vga = new byte[_PALETTE_BYTES];
      var count = Math.Min(256, frame.Palette.Length / 3);
      for (var i = 0; i < count * 3; ++i)
        vga[i] = (byte)(frame.Palette[i] >> 2);
      this._InstallVgaPalette(vga);
      return;
    }

    var rgb = frame.ToRgb24();
    var unique = new Dictionary<int, int>(256);
    var vgaCustom = new byte[_PALETTE_BYTES];
    var tooMany = false;
    for (var i = 0; i < rgb.Length; i += 3) {
      var r6 = rgb[i] >> 2;
      var g6 = rgb[i + 1] >> 2;
      var b6 = rgb[i + 2] >> 2;
      var key = (r6 << 12) | (g6 << 6) | b6;
      if (!unique.ContainsKey(key)) {
        if (unique.Count >= 256) {
          tooMany = true;
          break;
        }
        var slot = unique.Count;
        unique[key] = slot;
        vgaCustom[slot * 3] = (byte)r6;
        vgaCustom[slot * 3 + 1] = (byte)g6;
        vgaCustom[slot * 3 + 2] = (byte)b6;
      }
    }

    if (!tooMany && unique.Count > 0)
      this._InstallVgaPalette(vgaCustom);
    else
      this._InstallDefaultPalette();
  }

  private byte[] _QuantiseFrame(RawImage frame) {
    var pixelCount = this._width * this._height;
    if (frame.Format == PixelFormat.Indexed8 && frame.PixelData.Length >= pixelCount && this._previous == null) {
      var copy = new byte[pixelCount];
      frame.PixelData.AsSpan(0, pixelCount).CopyTo(copy);
      return copy;
    }

    var rgb = frame.ToRgb24();
    var pal = this._expandedPalette!;
    var indices = new byte[pixelCount];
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
          var dr = r - pal[i * 3];
          var dg = g - pal[i * 3 + 1];
          var db = b - pal[i * 3 + 2];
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

    return indices;
  }

  /// <summary>
  /// Encodes an 8-bit indexed frame using BFI opcodes: 0=literal, 1=dword back-ref, 2=skip unchanged, 3=word fill.
  /// </summary>
  private static byte[] _Compress(ReadOnlySpan<byte> pixels, byte[]? previous) {
    using var ms = new MemoryStream(pixels.Length + 16);
    Span<byte> buf = stackalloc byte[4];
    var i = 0;
    var n = pixels.Length;
    var litStart = -1;

    static void FlushLiteral(MemoryStream ms, ReadOnlySpan<byte> pixels, Span<byte> buf, ref int litStart, int end) {
      if (litStart < 0)
        return;

      var pos = litStart;
      while (pos < end) {
        var chunk = Math.Min(end - pos, 65_535);
        if (chunk <= 63) {
          ms.WriteByte((byte)chunk);
        } else {
          ms.WriteByte(0x00);
          BinaryPrimitives.WriteUInt16LittleEndian(buf, (ushort)chunk);
          ms.Write(buf[..2]);
        }

        ms.Write(pixels.Slice(pos, chunk));
        pos += chunk;
      }

      litStart = -1;
    }

    while (i < n) {
      // 1. Inter-frame unchanged run (code 2).
      if (previous != null && pixels[i] == previous[i]) {
        var run = 1;
        while (i + run < n && run < 65_535 && pixels[i + run] == previous[i + run])
          ++run;
        if (run >= 3 || (litStart < 0 && run >= 1)) {
          FlushLiteral(ms, pixels, buf, ref litStart, i);
          if (run <= 63) {
            ms.WriteByte((byte)(0x80 | run));
          } else {
            ms.WriteByte(0x80);
            BinaryPrimitives.WriteUInt16LittleEndian(buf, (ushort)run);
            ms.Write(buf[..2]);
          }
          i += run;
          continue;
        }
      }

      // 2. 2-byte word fill run (code 3): repeats (lo, hi) pair.
      if (i + 3 < n) {
        var lo = pixels[i];
        var hi = pixels[i + 1];
        var words = 1;
        while (i + (words + 1) * 2 <= n && words < 65_535
               && pixels[i + words * 2] == lo && pixels[i + words * 2 + 1] == hi)
          ++words;
        if (words >= 3) {
          FlushLiteral(ms, pixels, buf, ref litStart, i);
          if (words <= 63) {
            ms.WriteByte((byte)(0xC0 | words));
          } else {
            ms.WriteByte(0xC0);
            BinaryPrimitives.WriteUInt16LittleEndian(buf, (ushort)words);
            ms.Write(buf[..2]);
          }
          ms.WriteByte(lo);
          ms.WriteByte(hi);
          i += words * 2;
          continue;
        }
      }

      // 3. 4-byte dword LZ back-reference (code 1) within 255-byte short window.
      if (i >= 4 && i + 8 <= n) {
        var bestDwords = 0;
        var bestOffset = 0;
        var maxOff = Math.Min(i, 255);
        for (var off = 1; off <= maxOff; ++off) {
          if (pixels[i] != pixels[i - off] || pixels[i + 1] != pixels[i - off + 1]
              || pixels[i + 2] != pixels[i - off + 2] || pixels[i + 3] != pixels[i - off + 3])
            continue;

          var matched = 4;
          var limit = Math.Min(n - i, 63 * 4);
          while (matched < limit && pixels[i + matched] == pixels[i + matched - off])
            ++matched;

          var dwords = matched / 4;
          if (dwords > bestDwords) {
            bestDwords = dwords;
            bestOffset = off;
            if (dwords == 63)
              break;
          }
        }

        if (bestDwords >= 2) {
          FlushLiteral(ms, pixels, buf, ref litStart, i);
          ms.WriteByte((byte)(0x40 | bestDwords));
          ms.WriteByte((byte)bestOffset);
          i += bestDwords * 4;
          continue;
        }
      }

      // 4. Accumulate literal byte (code 0).
      if (litStart < 0)
        litStart = i;
      ++i;
    }

    FlushLiteral(ms, pixels, buf, ref litStart, n);
    return ms.ToArray();
  }
}
