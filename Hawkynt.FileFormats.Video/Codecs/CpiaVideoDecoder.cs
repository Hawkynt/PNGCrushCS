using System;
using System.Buffers.Binary;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>Decodes original CPiA webcam packets into native planar YUV pictures.</summary>
/// <remarks>
/// Adapted from FFmpeg's LGPL-2.1-or-later cpia.c, copyright 2010 Hans de Goede.
/// See Cpia.md and THIRD-PARTY-NOTICE.Cpia.txt for format details and provenance.
/// </remarks>
public sealed class CpiaVideoDecoder : IVideoCodecDecoder<CpiaVideoDecoder> {

  private static readonly CodecTag _Tag = CodecTag.FromCharacters("CPIA");
  private readonly int _width;
  private readonly int _height;
  private byte[]? _previous;
  private bool _previous422;

  private CpiaVideoDecoder(int width, int height) {
    this._width = width;
    this._height = height;
  }

  public static string CodecName => "CPiA webcam video";

  public static bool Accepts(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    return stream.Kind == MediaStreamKind.Video && stream.Codec.EqualsIgnoringCase(_Tag);
  }

  internal static void ValidateGeometry(MediaStreamInfo stream) {
    if (stream.Width is < 2 or > 352 || stream.Height is < 2 or > 288
        || (stream.Width & 1) != 0 || (stream.Height & 1) != 0)
      throw new NotSupportedException($"CPiA requires even dimensions within 352x288; received {stream.Width}x{stream.Height}.");
  }

  public static CpiaVideoDecoder Create(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    if (!Accepts(stream))
      throw new NotSupportedException("CPiA requires a CPIA video stream.");
    ValidateGeometry(stream);
    return new(stream.Width, stream.Height);
  }

  public bool TryDecode(CodedPacket packet, out RawImage frame) {
    var data = packet.Data.Span;
    if (data.IsEmpty) {
      if (this._previous == null)
        throw new InvalidDataException("A CPiA repeat packet requires a previous picture.");
      frame = this._Image(this._previous, this._previous422);
      return true;
    }

    if (data.Length < 64 || data[0] != 0x19 || data[1] != 0x68)
      throw new InvalidDataException("Invalid CPiA frame header.");
    if (data[17] > 1 || data[18] > 1 || data[28] > 1 || data[29] > 1)
      throw new InvalidDataException("Invalid CPiA subsampling, byte order, compression or decimation flag.");

    var is422 = data[17] == 1;
    var uyvy = data[18] == 1;
    var delta = data[28] == 1;
    var decimated = data[29] == 1;
    var luma = this._width * this._height;
    var chroma = is422 ? luma / 2 : luma / 4;
    var hasReference = delta && this._previous != null && this._previous422 == is422;
    var pixels = hasReference ? (byte[])this._previous!.Clone() : new byte[luma + chroma * 2];
    data = data[64..];

    for (var y = 0; y < this._height; y += decimated ? 2 : 1) {
      if (data.Length < 2)
        throw new InvalidDataException("Truncated CPiA row length.");
      var length = BinaryPrimitives.ReadUInt16LittleEndian(data);
      data = data[2..];
      if (length == 0 || length > data.Length || data[length - 1] != 0xfd)
        throw new InvalidDataException("Invalid CPiA row length or end marker.");

      var row = data[..(length - 1)];
      data = data[length..];
      var hasChroma = is422 || (y & 1) == 0;
      var cRow = is422 ? y : y / 2;
      var x = 0;
      while (!row.IsEmpty) {
        if (delta && (row[0] & 1) != 0) {
          var skip = row[0] >> 1;
          if (!hasReference || skip == 0 || skip > this._width - x || (skip & 1) != 0)
            throw new InvalidDataException("Invalid CPiA skip or missing matching reference picture.");
          x += skip;
          row = row[1..];
          continue;
        }

        if (!hasChroma) {
          // Camera implementations treat compressed luma-only rows as pairs, too.
          // Only the first byte can be an escape; the second is an unrestricted sample.
          if (row.Length < 2 || x > this._width - 2)
            throw new InvalidDataException("Truncated or overlong CPiA luma pair.");
          row[..2].CopyTo(pixels.AsSpan(y * this._width + x, 2));
          x += 2;
          row = row[2..];
          continue;
        }

        if (row.Length < 4 || x > this._width - 2)
          throw new InvalidDataException("Truncated or overlong CPiA chroma-bearing row.");
        var yi = y * this._width + x;
        var ci = cRow * (this._width / 2) + x / 2;
        pixels[yi] = row[uyvy ? 1 : 0];
        pixels[yi + 1] = row[uyvy ? 3 : 2];
        pixels[luma + ci] = row[uyvy ? 0 : 1];
        pixels[luma + chroma + ci] = row[uyvy ? 2 : 3];
        x += 2;
        row = row[4..];
      }

      if (x != this._width)
        throw new InvalidDataException("CPiA row does not cover its width.");
    }

    if (!data.IsEmpty && (data.Length < 4 || BinaryPrimitives.ReadUInt32LittleEndian(data) != uint.MaxValue
        || data[4..].IndexOfAnyExcept((byte)0) >= 0))
      throw new InvalidDataException("Invalid CPiA end-of-image marker.");

    if (decimated) {
      _Interpolate(pixels.AsSpan(0, luma), this._width, this._height);
      if (is422) {
        _Interpolate(pixels.AsSpan(luma, chroma), this._width / 2, this._height);
        _Interpolate(pixels.AsSpan(luma + chroma, chroma), this._width / 2, this._height);
      }
    }

    this._previous = pixels;
    this._previous422 = is422;
    frame = this._Image(pixels, is422);
    return true;
  }

  private static void _Interpolate(Span<byte> plane, int width, int height) {
    for (var y = 1; y < height; y += 2) {
      var above = plane.Slice((y - 1) * width, width);
      var below = y + 1 < height ? plane.Slice((y + 1) * width, width) : above;
      var target = plane.Slice(y * width, width);
      for (var x = 0; x < width; ++x)
        target[x] = (byte)((above[x] + below[x]) / 2);
    }
  }

  private RawImage _Image(byte[] pixels, bool is422) => new() {
    Width = this._width,
    Height = this._height,
    Format = is422 ? PixelFormat.Yuv422P8 : PixelFormat.Yuv420P8,
    PixelData = (byte[])pixels.Clone(),
  };
}
