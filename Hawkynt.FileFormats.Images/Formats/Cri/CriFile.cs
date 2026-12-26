using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using FileFormat.CameraRaw;
using FileFormat.Core;

namespace FileFormat.Cri;

/// <summary>A CRI metadata record, including records unknown to this decoder.</summary>
public sealed record CriTag(uint Id, byte[] Data);

/// <summary>One Cintel scanner RAW frame with its native Bayer samples and tagged metadata.</summary>
/// <remarks>
/// Cintel CRI is a frame-per-file format; sequences are numbered files, not multiple images per file. Where frames
/// were concatenated into one stream, the first is read, as FFmpeg's parser would hand it to the decoder.
/// Wire layout and decoder semantics follow FFmpeg's LGPL-2.1-or-later CRI decoder.
/// </remarks>
[FormatMagicBytes([1, 0, 0, 0, 4, 0, 0, 0, 0x44, 0x56, 0x43, 0x43])]
[FormatMimeType("image/x-cintel-raw")]
[VerifiedBy(ConformanceOracle.None)]
public sealed class CriFile : IImageFormatReader<CriFile>, IImageToRawImage<CriFile>,
  IImageFromRawImage<CriFile>, IImageFormatWriter<CriFile>, IImageInfoReader<CriFile> {

  private const int _MAX_SAMPLES = 64_000_000;
  private static readonly byte[] _SIGNATURE = [1, 0, 0, 0, 4, 0, 0, 0, 0x44, 0x56, 0x43, 0x43];

  static string IImageFormatMetadata<CriFile>.PrimaryExtension => ".cri";
  static string[] IImageFormatMetadata<CriFile>.FileExtensions => [".cri", ".dvcc"];

  public int Width { get; init; }
  public int Height { get; init; }
  public RawCfaPattern Pattern { get; init; } = RawCfaPattern.Grbg;
  public int DeclaredBitDepth { get; init; } = 16;
  public ushort[] SensorSamples { get; init; } = [];
  public bool IsCompressed { get; init; }
  public bool HorizontalFlip { get; init; }
  public bool VerticalFlip { get; init; }
  public float? FrameRate { get; init; }
  public CriTag[] MetadataTags { get; init; } = [];

  public static ImageInfo? ReadImageInfo(ReadOnlySpan<byte> header) {
    try {
      var parsed = _ParseTags(header, requirePayload: false);
      if (parsed.Width == 0)
        return null;
      // Model 45 is labelled 10-bit, but its unpacker yields 12-bit samples, as ToSensorRawImage reports them.
      return new(parsed.Width, parsed.Height, parsed.BitDepth == 10 ? 12 : parsed.BitDepth,
        parsed.Pattern.ToString(), parsed.Compressed ? "JPEG tiles" : "Uncompressed");
    } catch (InvalidDataException) {
      return null;
    } catch (NotSupportedException) {
      return null;
    }
  }

  public static CriFile FromSpan(ReadOnlySpan<byte> data) {
    var header = _ParseTags(data, requirePayload: true);
    var samples = header.Compressed
      ? _DecodeTiles(header.Payload, header.TileSizes, header.Width, header.Height, header.BitDepth)
      : _DecodePacked(header.Payload, header.Width, header.Height, header.Model, header.BitDepth);
    return new() {
      Width = header.Width, Height = header.Height, Pattern = header.Pattern,
      DeclaredBitDepth = header.BitDepth, SensorSamples = samples,
      IsCompressed = header.Compressed, HorizontalFlip = header.HFlip,
      VerticalFlip = header.VFlip, FrameRate = header.FrameRate,
      MetadataTags = header.Tags.ToArray(),
    };
  }

  /// <summary>The native mosaic in CFA16 form with right-justified samples and declared precision.</summary>
  public static RawImage ToRawImage(CriFile file) => ToSensorRawImage(file);

  /// <summary>Return right-justified CFA samples and the actual sample precision.</summary>
  public static RawImage ToSensorRawImage(CriFile file) {
    ArgumentNullException.ThrowIfNull(file);
    _ValidateGeometry(file.Width, file.Height);
    if (file.SensorSamples.Length != (long)file.Width * file.Height)
      throw new InvalidDataException("CRI sensor sample count does not match the frame geometry.");
    var pixels = new byte[file.SensorSamples.Length * 2];
    var bits = file.DeclaredBitDepth == 10 ? 12 : file.DeclaredBitDepth;
    var shift = 16 - bits;
    for (var i = 0; i < file.SensorSamples.Length; ++i)
      BinaryPrimitives.WriteUInt16LittleEndian(pixels.AsSpan(i * 2), (ushort)(file.SensorSamples[i] >> shift));
    return new() { Width = file.Width, Height = file.Height, Format = PixelFormat.Cfa16,
      CfaInfo = new(file.Pattern, bits), PixelData = pixels };
  }

  public static CriFile FromRawImage(RawImage image) {
    ArgumentNullException.ThrowIfNull(image);
    var count = _ValidateGeometry(image.Width, image.Height);
    if (!image.HasEnoughPixelData)
      throw new InvalidDataException("CRI source image does not contain enough pixel data.");

    var phase = image.CfaInfo?.Pattern ?? RawCfaPattern.Grbg;
    var depth = image.CfaInfo?.BitDepth ?? 16;
    var pixels = new ushort[count];

    if (image.Format == PixelFormat.Cfa16) {
      if (image.CfaInfo is null)
        throw new InvalidDataException("CRI CFA16 input requires an explicit Bayer phase and precision.");
      if (image.PixelData.Length != count * 2)
        throw new InvalidDataException("CRI CFA16 input has an invalid sample count.");
      for (var i = 0; i < count; ++i) {
        var value = BinaryPrimitives.ReadUInt16LittleEndian(image.PixelData.AsSpan(i * 2));
        if (depth < 16 && value >= 1u << depth)
          throw new InvalidDataException("CRI CFA sample exceeds its declared precision.");
        pixels[i] = (ushort)(value << (16 - depth));
      }
    } else {
      var rgb = image.ToRgb24();
      if (rgb.Length != count * 3)
        throw new InvalidDataException("CRI RGB conversion produced an invalid sample count.");
      for (var y = 0; y < image.Height; ++y)
      for (var x = 0; x < image.Width; ++x) {
        var i = y * image.Width + x;
        var channel = _ChannelAt(phase, x, y);
        var value = rgb[i * 3 + channel];
        pixels[i] = (ushort)((value << 8) | value);
      }
    }

    return new() { Width = image.Width, Height = image.Height, Pattern = phase,
      DeclaredBitDepth = 16, SensorSamples = pixels };
  }

  public static byte[] ToBytes(CriFile file) {
    ArgumentNullException.ThrowIfNull(file);
    var count = _ValidateGeometry(file.Width, file.Height);
    if (file.SensorSamples.Length != count)
      throw new InvalidDataException("CRI sensor sample count does not match its dimensions.");
    var model = file.Pattern switch {
      RawCfaPattern.Bggr => 88,
      RawCfaPattern.Gbrg => 89,
      RawCfaPattern.Rggb => 90,
      RawCfaPattern.Grbg => 91,
      _ => throw new NotSupportedException("Unsupported CRI Bayer phase."),
    };

    using var stream = new MemoryStream();
    using var writer = new BinaryWriter(stream, Encoding.ASCII, leaveOpen: true);
    void Tag(uint id, ReadOnlySpan<byte> payload) {
      writer.Write(id);
      writer.Write(payload.Length);
      writer.Write(payload);
    }

    Tag(1, "DVCC"u8);
    Span<byte> geometry = stackalloc byte[16];
    BinaryPrimitives.WriteUInt32LittleEndian(geometry, (uint)file.Width);
    BinaryPrimitives.WriteUInt32LittleEndian(geometry[4..], (uint)file.Height);
    BinaryPrimitives.WriteUInt32LittleEndian(geometry[8..], (uint)model);
    BinaryPrimitives.WriteUInt32LittleEndian(geometry[12..], 1);
    Tag(100, geometry);
    Tag(101, [0, 0, 0, 0]);

    foreach (var tag in file.MetadataTags) {
      if (tag.Id is 1 or 100 or 101 or 102 or 103 or 119)
        continue;
      if (tag.Id == 105 || tag.Id == 106 || tag.Id == 107)
        continue;
      Tag(tag.Id, tag.Data);
    }

    if (file.HorizontalFlip)
      Tag(105, [1]);
    if (file.VerticalFlip)
      Tag(106, [1]);
    if (file.FrameRate is { } fps) {
      if (!float.IsFinite(fps) || fps <= 0)
        throw new InvalidDataException("CRI frame rate must be a positive finite number.");
      Span<byte> rate = stackalloc byte[4];
      BinaryPrimitives.WriteUInt32LittleEndian(rate, BitConverter.SingleToUInt32Bits(fps));
      Tag(107, rate);
    }

    var payload = new byte[count * 2];
    for (var i = 0; i < count; ++i)
      BinaryPrimitives.WriteUInt16LittleEndian(payload.AsSpan(i * 2), file.SensorSamples[i]);
    Tag(103, payload);
    return stream.ToArray();
  }

  private static int _ChannelAt(RawCfaPattern pattern, int x, int y) {
    var offset = ((y & 1) << 1) | (x & 1);
    return pattern switch {
      RawCfaPattern.Rggb => new[] { 0, 1, 1, 2 }[offset],
      RawCfaPattern.Grbg => new[] { 1, 0, 2, 1 }[offset],
      RawCfaPattern.Gbrg => new[] { 1, 2, 0, 1 }[offset],
      _ => new[] { 2, 1, 1, 0 }[offset],
    };
  }

  private static int _ValidateGeometry(int width, int height) {
    var count = (long)width * height;
    if (width <= 0 || height <= 0 || count > _MAX_SAMPLES)
      throw new InvalidDataException("Invalid or oversized CRI sensor dimensions.");
    return (int)count;
  }

  private sealed class Header {
    public int Width, Height, Model, BitDepth;
    public RawCfaPattern Pattern;
    public bool Compressed, HFlip, VFlip;
    public float? FrameRate;
    public byte[] Payload = [];
    public ulong[] TileSizes = new ulong[4];
    public List<CriTag> Tags = [];
  }

  private static Header _ParseTags(ReadOnlySpan<byte> data, bool requirePayload) {
    if (!data.StartsWith(_SIGNATURE))
      throw new InvalidDataException("Invalid CRI/DVCC signature.");

    var header = new Header();
    var position = 0;
    var seen = new HashSet<uint>();
    while (position < data.Length) {
      if (data.Length - position < 8)
        throw new InvalidDataException("Truncated CRI tag header.");
      var id = BinaryPrimitives.ReadUInt32LittleEndian(data[position..]);
      var length = BinaryPrimitives.ReadUInt32LittleEndian(data[(position + 4)..]);
      position += 8;
      if (length > data.Length - position) {
        // A header prefix (thumbnails, info) ends inside the sensor payload; what came before it is all that is asked.
        if (!requirePayload && seen.Contains(1) && seen.Contains(100))
          break;
        throw new InvalidDataException($"CRI tag {id} extends beyond the file.");
      }
      var value = data.Slice(position, (int)length);

      // A second DVCC record starts the next frame, where FFmpeg's CRI parser splits a stream; the first frame is this file's.
      if (id == 1 && seen.Contains(1))
        break;
      position += (int)length;

      if (id is (1 or 100 or 101 or 102 or 103 or 105 or 106 or 107 or 119) && !seen.Add(id))
        throw new InvalidDataException($"Duplicate CRI tag {id}.");
      switch (id) {
        case 1:
          if (!value.SequenceEqual("DVCC"u8))
            throw new InvalidDataException("Invalid CRI DVCC marker.");
          break;
        case 100:
          if (value.Length < 16 || BinaryPrimitives.ReadUInt32LittleEndian(value[12..]) != 1)
            throw new InvalidDataException("Invalid CRI sensor geometry record.");
          var width = BinaryPrimitives.ReadUInt32LittleEndian(value);
          var height = BinaryPrimitives.ReadUInt32LittleEndian(value[4..]);
          if (width > int.MaxValue || height > int.MaxValue)
            throw new InvalidDataException("CRI dimensions exceed supported limits.");
          header.Width = (int)width;
          header.Height = (int)height;
          _ValidateGeometry(header.Width, header.Height);
          header.Model = (int)BinaryPrimitives.ReadUInt32LittleEndian(value[8..]);
          (header.Pattern, header.BitDepth) = header.Model switch {
            45 => (RawCfaPattern.Grbg, 10),
            76 => (RawCfaPattern.Bggr, 12),
            77 => (RawCfaPattern.Gbrg, 12),
            78 => (RawCfaPattern.Rggb, 12),
            79 => (RawCfaPattern.Grbg, 12),
            88 => (RawCfaPattern.Bggr, 16),
            89 => (RawCfaPattern.Gbrg, 16),
            90 => (RawCfaPattern.Rggb, 16),
            91 => (RawCfaPattern.Grbg, 16),
            _ => throw new NotSupportedException($"CRI color model {header.Model} is not supported."),
          };
          break;
        case 101:
          if (value.Length != 4 || BinaryPrimitives.ReadUInt32LittleEndian(value) != 0)
            throw new InvalidDataException("Invalid CRI tag 101.");
          break;
        case 102:
          if (!value.SequenceEqual("cintel_craw"u8) && !value.SequenceEqual("cintel_craw\0"u8))
            throw new NotSupportedException("Unsupported CRI compressed codec.");
          header.Compressed = true;
          break;
        case 103:
          if (requirePayload)
            header.Payload = value.ToArray();
          else
            header.Payload = [1];
          break;
        case 105:
          if (value.IsEmpty)
            throw new InvalidDataException("Invalid CRI horizontal flip.");
          header.HFlip = value[0] != 0;
          break;
        case 106:
          if (value.IsEmpty)
            throw new InvalidDataException("Invalid CRI vertical flip.");
          header.VFlip = value[0] != 0;
          break;
        case 107:
          if (value.Length != 4)
            throw new InvalidDataException("Invalid CRI frame rate.");
          var rate = BitConverter.UInt32BitsToSingle(BinaryPrimitives.ReadUInt32LittleEndian(value));
          if (!float.IsFinite(rate) || rate <= 0)
            throw new InvalidDataException("Invalid CRI frame rate value.");
          header.FrameRate = rate;
          break;
        case 119:
          if (value.Length != 32)
            throw new InvalidDataException("Invalid CRI compressed tile lengths.");
          for (var i = 0; i < 4; ++i)
            header.TileSizes[i] = BinaryPrimitives.ReadUInt64LittleEndian(value[(i * 8)..]);
          break;
      }
      if (id != 103)
        header.Tags.Add(new CriTag(id, value.ToArray()));
    }
    if (!seen.Contains(100) || !seen.Contains(1) || (requirePayload && !seen.Contains(103)))
      throw new InvalidDataException("Missing mandatory CRI geometry or payload record.");
    if (requirePayload && header.Compressed && !seen.Contains(119))
      throw new InvalidDataException("Missing CRI JPEG tile lengths.");
    return header;
  }

  private static ushort[] _DecodePacked(ReadOnlySpan<byte> payload, int width, int height, int model, int depth) {
    var count = _ValidateGeometry(width, height);
    var pixels = new ushort[count];
    if (model == 45) {
      var groups = (count + 8L) / 9;
      // FFmpeg reads only what the frame needs; padding after it is not an error.
      if (payload.Length < groups * 16)
        throw new InvalidDataException("CRI model 45 requires complete 16-byte nine-sample groups.");
      for (var i = 0; i < count; ++i) {
        var group = payload.Slice((i / 9) * 16, 16);
        var a = BinaryPrimitives.ReadUInt32LittleEndian(group);
        var b = BinaryPrimitives.ReadUInt32LittleEndian(group[4..]);
        var c = BinaryPrimitives.ReadUInt32LittleEndian(group[8..]);
        var d = BinaryPrimitives.ReadUInt32LittleEndian(group[12..]);
        uint v = (i % 9) switch {
          0 => ((a >> 1) & 0xE00) | (a & 0x1FF),
          1 => ((a >> 13) & 0x3F) | ((a >> 14) & 0xFC0),
          2 => ((a >> 26) & 7) | ((b & 0x1FF) << 3),
          3 => ((b >> 10) & 0x1FF) | ((b >> 11) & 0xE00),
          4 => ((b >> 23) & 0x3F) | ((c & 0x3F) << 6),
          5 => ((c >> 7) & 0xFF8) | ((c >> 6) & 7),
          6 => ((d & 7) << 9) | ((c >> 20) & 0x1FF),
          7 => ((d >> 4) & 0xFC0) | ((d >> 3) & 0x3F),
          _ => ((d >> 16) & 7) | ((d >> 17) & 0xFF8),
        };
        pixels[i] = (ushort)(v << 4);
      }
    } else {
      var bits = (long)count * depth;
      if (payload.Length < (bits + 7) / 8)
        throw new InvalidDataException("CRI packed sensor payload is truncated.");
      long bitPosition = 0;
      for (var i = 0; i < count; ++i) {
        uint sample = 0;
        for (var bit = 0; bit < depth; ++bit, ++bitPosition)
          sample |= (uint)((payload[(int)(bitPosition >> 3)] >> (int)(bitPosition & 7)) & 1) << bit;
        pixels[i] = (ushort)(sample << (16 - depth));
      }
    }
    return pixels;
  }

  private static ushort[] _DecodeTiles(ReadOnlySpan<byte> data, ulong[] sizes, int width, int height, int depth) {
    if ((width & 3) != 0 || (height & 1) != 0)
      throw new InvalidDataException("CRI JPEG mosaic must have width divisible by four and even height.");
    ulong total = 0;
    foreach (var size in sizes) {
      if (size == 0 || size > (ulong)data.Length || total > (ulong)data.Length - size)
        throw new InvalidDataException("Invalid CRI JPEG tile size.");
      total += size;
    }
    if (total != (ulong)data.Length)
      throw new InvalidDataException("CRI JPEG tile sizes do not match payload length.");
    var pixels = new ushort[_ValidateGeometry(width, height)];
    var pos = 0;
    for (var tile = 0; tile < 4; ++tile) {
      var length = (int)sizes[tile];
      var stream = data.Slice(pos, length).ToArray();
      pos += length;
      // The tile's own frame header is checked before decoding, so it cannot size the decoder's buffers itself.
      if (_TileFrame(stream) is not var (tileWidth, tileHeight, tileComponents) || tileWidth != width / 2 || tileHeight != height / 2 || tileComponents != 1)
        throw new InvalidDataException("CRI JPEG tile must be a half-size monochrome SOF3 JPEG.");
      LosslessJpegDecoder.DecodedImage jpeg;
      try {
        jpeg = LosslessJpegDecoder.Decode(stream);
      } catch (Exception ex) when (ex is not InvalidDataException and not NotSupportedException and not OutOfMemoryException) {
        throw new InvalidDataException($"CRI JPEG tile {tile} is broken: {ex.Message}", ex);
      }
      if (jpeg.ComponentCount != 1 || jpeg.Width != width / 2 || jpeg.Height != height / 2 || jpeg.Precision is < 9 or > 16)
        throw new NotSupportedException("CRI JPEG tile must be a half-size 9–16-bit monochrome SOF3 JPEG.");
      var shift = 16 - jpeg.Precision;
      var half = jpeg.Width / 2;
      if ((jpeg.Width & 1) != 0)
        throw new InvalidDataException("CRI JPEG tile width must be even.");
      for (var y = 0; y < jpeg.Height; ++y) {
        var dstEven = (2 * y) * width + tile * half;
        var dstOdd = (2 * y + 1) * width + tile * half;
        for (var x = 0; x < half; ++x) {
          pixels[dstEven + x] = (ushort)(jpeg.Samples[y * jpeg.Width + x] << shift);
          pixels[dstOdd + x] = (ushort)(jpeg.Samples[y * jpeg.Width + half + x] << shift);
        }
      }
    }
    return pixels;
  }

  /// <summary>Width, height and component count of a lossless JPEG's SOF3, or null where none precedes the scan.</summary>
  private static (int Width, int Height, int Components)? _TileFrame(ReadOnlySpan<byte> jpeg) {
    if (jpeg.Length < 4 || jpeg[0] != 0xFF || jpeg[1] != 0xD8)
      return null;
    var at = 2;
    while (at + 4 <= jpeg.Length) {
      if (jpeg[at] != 0xFF)
        return null;
      var marker = jpeg[at + 1];
      if (marker == 0xFF) {
        ++at;
        continue;
      }
      var length = BinaryPrimitives.ReadUInt16BigEndian(jpeg[(at + 2)..]);
      if (length < 2 || at + 2 + length > jpeg.Length)
        return null;
      if (marker == 0xC3)
        return length < 8 ? null : (BinaryPrimitives.ReadUInt16BigEndian(jpeg[(at + 7)..]), BinaryPrimitives.ReadUInt16BigEndian(jpeg[(at + 5)..]), jpeg[at + 9]);
      if (marker is 0xDA or (>= 0xC0 and <= 0xCF and not 0xC4 and not 0xC8 and not 0xCC))
        return null;
      at += 2 + length;
    }

    return null;
  }
}
