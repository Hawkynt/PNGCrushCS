using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Text;
using FileFormat.Bmp;
using FileFormat.Core;

namespace FileFormat.SerVideo;

/// <summary>Parses 178-byte SER headers, uncompressed frames and optional 64-bit UTC timestamp trailers.</summary>
internal static class SerVideoReader {

  internal const int HeaderLength = 178;
  internal const int ColorMono = 0;
  internal const int ColorBayerRggb = 8;
  internal const int ColorBayerGrbg = 9;
  internal const int ColorBayerGbrg = 10;
  internal const int ColorBayerBggr = 11;
  internal const int ColorBayerCyym = 16;
  internal const int ColorBayerYcmy = 17;
  internal const int ColorBayerYmcy = 18;
  internal const int ColorBayerMyyc = 19;
  internal const int ColorRgb = 100;
  internal const int ColorBgr = 101;

  internal static readonly CodecTag RawSerCodec = CodecTag.FromCharacters("SERR");

  internal static bool LooksLikeSer(ReadOnlySpan<byte> header) {
    if (header.Length < 42)
      return false;

    if (!header[..14].SequenceEqual("LUCAM-RECORDER"u8))
      return false;

    var colorId = BinaryPrimitives.ReadInt32LittleEndian(header[18..]);
    var width = BinaryPrimitives.ReadInt32LittleEndian(header[26..]);
    var height = BinaryPrimitives.ReadInt32LittleEndian(header[30..]);
    var depth = BinaryPrimitives.ReadInt32LittleEndian(header[34..]);
    var frames = BinaryPrimitives.ReadInt32LittleEndian(header[38..]);

    return _IsKnownColorId(colorId)
      && width is > 0 and <= 32_768
      && height is > 0 and <= 32_768
      && depth is >= 1 and <= 16
      && frames >= 0;
  }

  internal static SerVideoContainer FromSpan(ReadOnlySpan<byte> data)
    => _Open(data.ToArray());

  internal static SerVideoContainer FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return _Open(data);
  }

  internal static IEnumerable<CodedPacket> ReadPackets(SerVideoContainer container) {
    var h = container.Header;
    var rawFrameBytes = h.RawFrameBytes;
    var isDirectRawVideo = _IsDirectBiRgb(h);
    var timestamps = container.Timestamps;
    var baseTick = timestamps is { Count: > 0 } ? timestamps[0] : 0L;

    for (var i = 0; i < h.FrameCount; ++i) {
      var offset = HeaderLength + i * rawFrameBytes;
      var pts = timestamps != null && i < timestamps.Count
        ? (timestamps[i] - baseTick) / 10L // microseconds relative to frame 0
        : i;

      ReadOnlyMemory<byte> payload;
      if (!isDirectRawVideo) {
        payload = container.Data.Slice(offset, rawFrameBytes);
      } else {
        payload = _ConvertToBiRgb(container.Data.Span.Slice(offset, rawFrameBytes), h);
      }

      yield return new(
        StreamIndex: 0,
        Data: payload,
        PresentationTimestamp: pts,
        DecodeTimestamp: pts,
        IsKeyFrame: true);
    }
  }

  private static SerVideoContainer _Open(ReadOnlyMemory<byte> data) {
    var span = data.Span;
    if (span.Length < HeaderLength || !LooksLikeSer(span))
      throw new InvalidDataException("The stream does not begin with a valid 178-byte SER ('LUCAM-RECORDER') header.");

    var header = new SerHeader(
      LuId: BinaryPrimitives.ReadInt32LittleEndian(span[14..]),
      ColorId: BinaryPrimitives.ReadInt32LittleEndian(span[18..]),
      RawLittleEndianFlag: BinaryPrimitives.ReadInt32LittleEndian(span[22..]),
      Width: BinaryPrimitives.ReadInt32LittleEndian(span[26..]),
      Height: BinaryPrimitives.ReadInt32LittleEndian(span[30..]),
      PixelDepthPerPlane: BinaryPrimitives.ReadInt32LittleEndian(span[34..]),
      FrameCount: BinaryPrimitives.ReadInt32LittleEndian(span[38..]),
      Observer: _ReadFixedAscii(span.Slice(42, 40)),
      Instrument: _ReadFixedAscii(span.Slice(82, 40)),
      Telescope: _ReadFixedAscii(span.Slice(122, 40)),
      DateTimeLocalTicks: BinaryPrimitives.ReadInt64LittleEndian(span[162..]),
      DateTimeUtcTicks: BinaryPrimitives.ReadInt64LittleEndian(span[170..]));

    var frameDataBytes = (long)header.RawFrameBytes * header.FrameCount;
    if (HeaderLength + frameDataBytes > span.Length)
      throw new InvalidDataException(
        $"SER header declares {header.FrameCount} frames ({frameDataBytes} bytes), exceeding the {span.Length - HeaderLength} bytes present.");

    long[]? timestamps = null;
    var trailerOffset = (int)(HeaderLength + frameDataBytes);
    var expectedTrailer = (long)header.FrameCount * 8L;
    if (header.FrameCount > 0 && span.Length - trailerOffset >= expectedTrailer) {
      timestamps = new long[header.FrameCount];
      for (var i = 0; i < header.FrameCount; ++i)
        timestamps[i] = BinaryPrimitives.ReadInt64LittleEndian(span[(trailerOffset + i * 8)..]);
    }

    var timeBase = timestamps != null ? new Rational(1, 1_000_000) : new Rational(1, 25);
    Rational frameRate = default;
    if (timestamps is { Length: >= 2 } && timestamps[^1] > timestamps[0]) {
      var avgTicks = (timestamps[^1] - timestamps[0]) / (timestamps.Length - 1);
      if (avgTicks > 0) {
        var fps = (int)Math.Clamp(Math.Round(10_000_000.0 / avgTicks), 1, 1000);
        frameRate = new Rational(fps, 1);
      }
    }

    MediaStreamInfo stream;
    if (_IsDirectBiRgb(header)) {
      var bpp = header.Planes * 8;
      var bih = _BuildBiRgbPrivateData(header.Width, header.Height, bpp);
      stream = new() {
        Index = 0,
        Kind = MediaStreamKind.Video,
        Codec = CodecTag.None,
        Handler = CodecTag.FromCharacters("DIB "),
        CodecId = "V_MS/VFW/FOURCC",
        Width = header.Width,
        Height = header.Height,
        BitsPerPixel = bpp,
        TimeBase = timeBase,
        FrameRate = frameRate,
        DeclaredFrameCount = header.FrameCount,
        CodecPrivateData = bih,
      };
    } else {
      stream = new() {
        Index = 0,
        Kind = MediaStreamKind.Video,
        Codec = RawSerCodec,
        CodecId = "ser",
        Width = header.Width,
        Height = header.Height,
        BitsPerPixel = header.Planes * header.PixelDepthPerPlane,
        TimeBase = timeBase,
        FrameRate = frameRate,
        DeclaredFrameCount = header.FrameCount,
        CodecPrivateData = span[..HeaderLength].ToArray(),
      };
    }

    var textEntries = new List<TextMetadataEntry> {
      new("color_id", _ColorName(header.ColorId)),
      new("pixel_depth", header.PixelDepthPerPlane.ToString()),
      new("little_endian_samples", header.IsLittleEndianSamples ? "1" : "0"),
    };
    if (header.Observer.Length > 0) textEntries.Add(new("observer", header.Observer));
    if (header.Instrument.Length > 0) textEntries.Add(new("instrument", header.Instrument));
    if (header.Telescope.Length > 0) textEntries.Add(new("telescope", header.Telescope));

    DateTimeOffset? creation = null;
    if (header.DateTimeUtcTicks > 0 && header.DateTimeUtcTicks <= DateTime.MaxValue.Ticks)
      creation = new DateTimeOffset(new DateTime(header.DateTimeUtcTicks, DateTimeKind.Utc));

    var metadata = new VideoMetadata {
      Artist = header.Observer.Length > 0 ? header.Observer : null,
      EncodedBy = header.Instrument.Length > 0 ? header.Instrument : null,
      CreationTime = creation,
      TextEntries = textEntries,
      Streams = [new(0, MediaStreamKind.Video, stream.Codec)],
    };

    return new(data, header, timestamps, stream, metadata);
  }

  private static bool _IsDirectBiRgb(SerHeader h)
    => h.PixelDepthPerPlane <= 8 && h.ColorId is ColorMono or ColorRgb or ColorBgr;

  private static byte[] _BuildBiRgbPrivateData(int width, int height, int bpp) {
    var paletteBytes = bpp == 8 ? 256 * 4 : 0;
    var result = new byte[BitmapInfoHeader.StructSize + paletteBytes];
    var rowStride = (((width * bpp + 7) / 8) + 3) & ~3;
    new BitmapInfoHeader(
      HeaderSize: BitmapInfoHeader.StructSize,
      Width: width,
      Height: -height, // top-down
      Planes: 1,
      BitsPerPixel: (short)bpp,
      Compression: 0,
      ImageSize: checked(rowStride * height),
      XPixelsPerMeter: 0,
      YPixelsPerMeter: 0,
      ColorsUsed: bpp == 8 ? 256 : 0,
      ImportantColors: 0).WriteTo(result);

    if (bpp == 8) {
      for (var i = 0; i < 256; ++i) {
        var o = BitmapInfoHeader.StructSize + i * 4;
        result[o] = (byte)i;
        result[o + 1] = (byte)i;
        result[o + 2] = (byte)i;
        result[o + 3] = 0;
      }
    }

    return result;
  }

  private static byte[] _ConvertToBiRgb(ReadOnlySpan<byte> raw, SerHeader h) {
    var bpp = h.Planes * 8;
    var srcRowBytes = h.Width * h.Planes;
    var dstStride = (srcRowBytes + 3) & ~3;
    var output = new byte[checked(dstStride * h.Height)];

    if (h.ColorId == ColorRgb) {
      for (var y = 0; y < h.Height; ++y) {
        var srcRow = raw.Slice(y * srcRowBytes, srcRowBytes);
        var dstRow = output.AsSpan(y * dstStride, srcRowBytes);
        for (var x = 0; x < srcRowBytes; x += 3) {
          dstRow[x] = srcRow[x + 2];     // B
          dstRow[x + 1] = srcRow[x + 1]; // G
          dstRow[x + 2] = srcRow[x];     // R
        }
      }
    } else if (srcRowBytes == dstStride) {
      raw.CopyTo(output);
    } else {
      for (var y = 0; y < h.Height; ++y)
        raw.Slice(y * srcRowBytes, srcRowBytes).CopyTo(output.AsSpan(y * dstStride, srcRowBytes));
    }

    return output;
  }

  private static string _ReadFixedAscii(ReadOnlySpan<byte> field) {
    var end = field.Length;
    while (end > 0 && (field[end - 1] == 0 || field[end - 1] == (byte)' '))
      --end;
    return end == 0 ? string.Empty : Encoding.ASCII.GetString(field[..end]);
  }

  private static bool _IsKnownColorId(int colorId)
    => colorId is ColorMono
      or ColorBayerRggb or ColorBayerGrbg or ColorBayerGbrg or ColorBayerBggr
      or ColorBayerCyym or ColorBayerYcmy or ColorBayerYmcy or ColorBayerMyyc
      or ColorRgb or ColorBgr;

  private static string _ColorName(int colorId) => colorId switch {
    ColorMono => "MONO",
    ColorBayerRggb => "BAYER_RGGB",
    ColorBayerGrbg => "BAYER_GRBG",
    ColorBayerGbrg => "BAYER_GBRG",
    ColorBayerBggr => "BAYER_BGGR",
    ColorBayerCyym => "BAYER_CYYM",
    ColorBayerYcmy => "BAYER_YCMY",
    ColorBayerYmcy => "BAYER_YMCY",
    ColorBayerMyyc => "BAYER_MYYC",
    ColorRgb => "RGB",
    ColorBgr => "BGR",
    _ => colorId.ToString(),
  };
}
