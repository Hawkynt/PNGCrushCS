using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FileFormat.Codecs.Zstd;
using FileFormat.Core;
using FileFormat.Jpeg;
using FileFormat.JpegXr;
using FileFormat.Tiff;

namespace FileFormat.ZeissCzi;

/// <summary>A Carl Zeiss ZEN image (CZI): a ZISRAW segment file of sub-blocks (tiles of planes), a directory and XML metadata.</summary>
/// <remarks>
/// <para>
/// Pages are planes composed from the full-resolution sub-blocks: every index combination of the
/// dimensions other than X, Y and M (C, Z, T, S, ...), the first listed in a directory entry varying
/// fastest. Each page spans the bounding box of all full-resolution sub-blocks, mosaic tiles placed at
/// their X/Y start, higher tile indices on top; places no tile covers stay zero. Pyramid levels are
/// skipped.
/// </para>
/// <para>
/// Gray8 and Gray16 come out as Gray8 and Gray16 (stored value kept), Gray32Float, Gray32 and Gray64
/// as GrayF32, Gray64ComplexFloat as its GrayF32 magnitude, Bgr24/Bgr48/Bgr96Float/Bgra32 as
/// Rgb24/Rgb48/RgbF32/Rgba32. Sub-blocks may be uncompressed, zstd (plain or with libCZI's header and
/// hi/lo byte packing), LZW, JPEG or JPEG XR.
/// </para>
/// </remarks>
[FormatMagicBytes([0x5A, 0x49, 0x53, 0x52, 0x41, 0x57, 0x46, 0x49, 0x4C, 0x45])]
[FormatMimeType("image/x-czi")]
public sealed class ZeissCziFile :
  IImageFormatReader<ZeissCziFile>, IImageToRawImage<ZeissCziFile>,
  IImageFromRawImage<ZeissCziFile>, IImageFormatWriter<ZeissCziFile>,
  IImageInfoReader<ZeissCziFile>, IMultiImageFileFormat<ZeissCziFile> {

  static string IImageFormatMetadata<ZeissCziFile>.PrimaryExtension => ".czi";
  static string[] IImageFormatMetadata<ZeissCziFile>.FileExtensions => [".czi"];
  static FormatCapability IImageFormatMetadata<ZeissCziFile>.Capabilities => FormatCapability.MultiImage;
  static ZeissCziFile IImageFormatReader<ZeissCziFile>.FromSpan(ReadOnlySpan<byte> data) => ZeissCziReader.FromSpan(data);
  static byte[] IImageFormatWriter<ZeissCziFile>.ToBytes(ZeissCziFile file) => ZeissCziWriter.ToBytes(file);

  /// <summary>The largest page this reader composes; bigger mosaics are refused rather than allocated.</summary>
  internal const long MaximumPageBytes = 1L << 28;

  public (int Major, int Minor) Version { get; init; } = (1, 0);

  /// <summary>The document's XML metadata (<c>ImageDocument</c>).</summary>
  public string Metadata { get; init; } = string.Empty;

  /// <summary>Every sub-block in directory order, pyramid levels included.</summary>
  public IReadOnlyList<ZeissCziSubBlock> SubBlocks { get; init; } = [];

  public int Width => this._Layout().Width;
  public int Height => this._Layout().Height;

  private sealed record Layout(int X, int Y, int Width, int Height, int PixelType, (string Name, int Start, int Count)[] Planes, ZeissCziSubBlock[] Blocks) {
    public long PageCount {
      get {
        long count = 1;
        foreach (var plane in this.Planes)
          count *= plane.Count;
        return count;
      }
    }
  }

  private Layout? _layout;

  private Layout _Layout() {
    if (this._layout != null)
      return this._layout;

    var blocks = this.SubBlocks.Where(static b => b.IsFullResolution).ToArray();
    if (blocks.Length == 0)
      throw new InvalidDataException("CZI file holds no full-resolution sub-block.");

    var pixelType = blocks[0].PixelType;
    if (blocks.Any(b => b.PixelType != pixelType))
      throw new NotSupportedException("CZI sub-blocks of different pixel types in one file are not supported.");
    if (ZeissCziSubBlock.BytesPerPixel(pixelType) == 0 || pixelType == 11)
      throw new NotSupportedException($"CZI {ZeissCziSubBlock.NameOf(pixelType)} pixels are not supported.");

    long left = long.MaxValue, top = long.MaxValue, right = long.MinValue, bottom = long.MinValue;
    var order = new List<string>();
    var ranges = new Dictionary<string, (long Low, long High)>(StringComparer.Ordinal);
    foreach (var block in blocks) {
      var x = block.Dimension("X")!;
      var y = block.Dimension("Y")!;
      left = Math.Min(left, x.Start);
      top = Math.Min(top, y.Start);
      right = Math.Max(right, (long)x.Start + x.Size);
      bottom = Math.Max(bottom, (long)y.Start + y.Size);
      foreach (var dimension in block.Dimensions) {
        if (dimension.Dimension is "X" or "Y" or "M")
          continue;
        if (!ranges.TryGetValue(dimension.Dimension, out var range)) {
          order.Add(dimension.Dimension);
          range = (long.MaxValue, long.MinValue);
        }

        ranges[dimension.Dimension] = (Math.Min(range.Low, dimension.Start), Math.Max(range.High, (long)dimension.Start + Math.Max(1, dimension.Size)));
      }
    }

    var width = right - left;
    var height = bottom - top;
    if (width < 1 || height < 1 || width * height * ZeissCziSubBlock.BytesPerPixel(pixelType) > MaximumPageBytes)
      throw new NotSupportedException($"CZI plane of {width}x{height} pixels is too large to compose.");

    var planes = order.Select(name => (name, (int)ranges[name].Low, (int)(ranges[name].High - ranges[name].Low))).ToArray();
    long pages = 1;
    foreach (var plane in planes) {
      pages *= plane.Item3;
      if (plane.Item3 < 1 || pages > int.MaxValue)
        throw new InvalidDataException("CZI dimensions describe too many planes.");
    }

    // Tiles are composed in mosaic order, so a higher M index lands on top.
    var sorted = blocks.OrderBy(static b => b.Dimension("M")?.Start ?? 0).ToArray();
    return this._layout = new((int)left, (int)top, (int)width, (int)height, pixelType, planes, sorted);
  }

  public static ImageInfo? ReadImageInfo(ReadOnlySpan<byte> header) {
    try {
      var file = ZeissCziReader.FromSpan(header);
      var layout = file._Layout();
      var compression = file.SubBlocks[0].Compression switch { 0 => "none", 1 => "JPEG", 2 => "LZW", 4 => "JPEG XR", 5 or 6 => "zstd", var c => $"{c}" };
      return new(layout.Width, layout.Height, ZeissCziSubBlock.BytesPerPixel(layout.PixelType) * 8, ZeissCziSubBlock.NameOf(layout.PixelType), compression, (int)layout.PageCount);
    } catch (Exception exception) when (exception is InvalidDataException or NotSupportedException) {
      return null;
    }
  }

  public static int ImageCount(ZeissCziFile file) {
    ArgumentNullException.ThrowIfNull(file);
    return (int)file._Layout().PageCount;
  }

  public static RawImage ToRawImage(ZeissCziFile file) => ToRawImage(file, 0);

  public static RawImage ToRawImage(ZeissCziFile file, int index) {
    ArgumentNullException.ThrowIfNull(file);
    var layout = file._Layout();
    if (index < 0 || index >= layout.PageCount)
      throw new ArgumentOutOfRangeException(nameof(index), index, $"CZI file has {layout.PageCount} pages.");

    // The page's coordinate in each plane dimension, first dimension fastest.
    var coordinate = new Dictionary<string, int>(StringComparer.Ordinal);
    var rest = index;
    foreach (var (name, start, count) in layout.Planes) {
      coordinate[name] = start + rest % count;
      rest /= count;
    }

    var blocks = new List<ZeissCziSubBlock>();
    foreach (var block in layout.Blocks) {
      var inPlane = true;
      foreach (var dimension in block.Dimensions)
        if (coordinate.TryGetValue(dimension.Dimension, out var wanted) && (wanted < dimension.Start || wanted >= dimension.Start + Math.Max(1, dimension.Size))) {
          inPlane = false;
          break;
        }

      if (inPlane) {
        _CheckTile(block);
        blocks.Add(block);
      }
    }

    // Only once every tile of the page is known to fit its data is the page allocated.
    var format = _OutputFormat(layout.PixelType);
    var size = RawImage.BytesPerPixel(format);
    var output = new byte[checked(layout.Width * layout.Height * size)];
    foreach (var block in blocks) {
      var x = block.Dimension("X")!;
      var y = block.Dimension("Y")!;
      var tile = DecodeTile(block);
      var rowBytes = x.Size * size;
      for (var row = 0; row < y.Size; ++row)
        tile.AsSpan(row * rowBytes, rowBytes).CopyTo(output.AsSpan(((y.Start - layout.Y + row) * layout.Width + x.Start - layout.X) * size));
    }

    return new() { Width = layout.Width, Height = layout.Height, Format = format, PixelData = output };
  }

  private static PixelFormat _OutputFormat(int pixelType) => pixelType switch {
    0 => PixelFormat.Gray8,
    1 => PixelFormat.Gray16,
    3 => PixelFormat.Rgb24,
    4 => PixelFormat.Rgb48,
    8 => PixelFormat.RgbF32,
    9 => PixelFormat.Rgba32,
    _ => PixelFormat.GrayF32,
  };

  /// <summary>Decodes one full-resolution sub-block into the page's pixel format, row by row.</summary>
  public static byte[] DecodeTile(ZeissCziSubBlock block) {
    ArgumentNullException.ThrowIfNull(block);
    var x = block.Dimension("X") ?? throw new InvalidDataException("CZI sub-block has no X dimension.");
    var y = block.Dimension("Y") ?? throw new InvalidDataException("CZI sub-block has no Y dimension.");
    var format = _OutputFormat(block.PixelType);
    var stored = ZeissCziSubBlock.BytesPerPixel(block.PixelType);
    var pixels = checked(x.StoredSize * y.StoredSize);
    var length = checked(pixels * stored);

    if (block.Compression is 1 or 4) {
      var picture = block.Compression == 1
        ? JpegFile.ToRawImage(JpegReader.FromBytes(block.Data))
        : JpegXrFile.ToRawImage(JpegXrReader.FromBytes(block.Data));
      if (picture.Width != x.StoredSize || picture.Height != y.StoredSize)
        throw new InvalidDataException($"CZI sub-block decodes to {picture.Width}x{picture.Height}, its entry says {x.StoredSize}x{y.StoredSize}.");
      var converted = picture.EnsureFormat(format);
      return converted.PixelData.AsSpan(0, pixels * RawImage.BytesPerPixel(format)).ToArray();
    }

    var raw = block.Compression switch {
      0 => block.Data.Length >= length ? block.Data : throw new InvalidDataException($"CZI sub-block holds {block.Data.Length} bytes; {x.StoredSize}x{y.StoredSize} {ZeissCziSubBlock.NameOf(block.PixelType)} needs {length}."),
      2 => _Lzw(block.Data, length),
      5 => _Zstd(block.Data, length),
      6 => _ZstdWithHeader(block.Data, length, stored, block.PixelType),
      _ => throw new NotSupportedException($"CZI compression {block.Compression} is not supported."),
    };

    return _Convert(raw, pixels, block.PixelType);
  }

  /// <summary>Refuses a tile whose data cannot hold, or expand to, the pixels its entry states.</summary>
  private static void _CheckTile(ZeissCziSubBlock block) {
    var x = block.Dimension("X")!;
    var y = block.Dimension("Y")!;
    var length = (long)x.StoredSize * y.StoredSize * ZeissCziSubBlock.BytesPerPixel(block.PixelType);
    var limit = block.Compression switch {
      0 => block.Data.LongLength,
      2 => block.Data.LongLength * 2731 + 64,
      5 or 6 => block.Data.LongLength * 32768 + 64,
      _ => long.MaxValue,
    };
    if (length > limit)
      throw new InvalidDataException($"CZI sub-block of {block.Data.Length} bytes cannot hold {x.StoredSize}x{y.StoredSize} {ZeissCziSubBlock.NameOf(block.PixelType)} pixels.");
  }

  private static byte[] _Lzw(byte[] data, int length) {
    if (length > data.Length * 2731L + 64)
      throw new InvalidDataException("CZI LZW sub-block cannot expand to its stated size.");
    return TiffLzwCompressor.Decompress(data, length);
  }

  private static byte[] _Zstd(ReadOnlySpan<byte> data, int length) {
    if (length > data.Length * 32768L + 64)
      throw new InvalidDataException("CZI zstd sub-block cannot expand to its stated size.");
    try {
      var output = ZstdCodec.Decompress(data, length);
      if (output.Length < length)
        throw new InvalidDataException($"CZI zstd sub-block inflates to {output.Length} bytes, not {length}.");
      return output;
    } catch (Exception exception) when (exception is not InvalidDataException and not OutOfMemoryException) {
      throw new InvalidDataException("CZI zstd sub-block is damaged.", exception);
    }
  }

  /// <summary>libCZI's "zstd1": a header (its size first; 3 means one chunk of type 1 whose bit 0 asks for hi/lo byte unpacking), then the zstd frame.</summary>
  private static byte[] _ZstdWithHeader(byte[] data, int length, int bytesPerPixel, int pixelType) {
    if (data.Length < 1 || data[0] < 1 || data[0] > data.Length)
      throw new InvalidDataException("CZI zstd1 sub-block header is damaged.");

    var headerSize = data[0];
    var packed = false;
    for (var at = 1; at < headerSize;) {
      if (data[at] == 1 && at + 1 < headerSize) {
        packed = (data[at + 1] & 1) != 0;
        at += 2;
      } else
        throw new NotSupportedException($"CZI zstd1 header chunk {data[at]} is not supported.");
    }

    var raw = _Zstd(data.AsSpan(headerSize), length);
    if (!packed || pixelType is not (1 or 4))
      return raw;

    // Hi/lo packing stores every 16-bit sample's low byte in the first half, its high byte in the second.
    var half = length / 2;
    var output = new byte[length];
    for (var i = 0; i < half; ++i) {
      output[i * 2] = raw[i];
      output[i * 2 + 1] = raw[half + i];
    }

    return output;
  }

  /// <summary>Turns stored samples (little-endian, blue first) into the page format.</summary>
  private static byte[] _Convert(byte[] raw, int pixels, int pixelType) {
    switch (pixelType) {
      case 0:
        return raw.Length == pixels ? raw : raw.AsSpan(0, pixels).ToArray();
      case 1: {
        var output = new byte[pixels * 2];
        for (var i = 0; i < pixels; ++i)
          BinaryPrimitives.WriteUInt16BigEndian(output.AsSpan(i * 2), BinaryPrimitives.ReadUInt16LittleEndian(raw.AsSpan(i * 2)));
        return output;
      }
      case 3: {
        var output = new byte[pixels * 3];
        for (var i = 0; i < pixels; ++i) {
          output[i * 3] = raw[i * 3 + 2];
          output[i * 3 + 1] = raw[i * 3 + 1];
          output[i * 3 + 2] = raw[i * 3];
        }

        return output;
      }
      case 4: {
        var output = new byte[pixels * 6];
        for (var i = 0; i < pixels; ++i)
          for (var c = 0; c < 3; ++c)
            BinaryPrimitives.WriteUInt16BigEndian(output.AsSpan(i * 6 + c * 2), BinaryPrimitives.ReadUInt16LittleEndian(raw.AsSpan(i * 6 + (2 - c) * 2)));
        return output;
      }
      case 8: {
        var output = new byte[pixels * 12];
        for (var i = 0; i < pixels; ++i)
          for (var c = 0; c < 3; ++c)
            raw.AsSpan(i * 12 + (2 - c) * 4, 4).CopyTo(output.AsSpan(i * 12 + c * 4));
        return output;
      }
      case 9: {
        var output = new byte[pixels * 4];
        for (var i = 0; i < pixels; ++i) {
          output[i * 4] = raw[i * 4 + 2];
          output[i * 4 + 1] = raw[i * 4 + 1];
          output[i * 4 + 2] = raw[i * 4];
          output[i * 4 + 3] = raw[i * 4 + 3];
        }

        return output;
      }
      default: {
        var output = new byte[pixels * 4];
        for (var i = 0; i < pixels; ++i) {
          var value = pixelType switch {
            2 => BinaryPrimitives.ReadSingleLittleEndian(raw.AsSpan(i * 4)),
            12 => BinaryPrimitives.ReadInt32LittleEndian(raw.AsSpan(i * 4)),
            13 => BinaryPrimitives.ReadInt64LittleEndian(raw.AsSpan(i * 8)),
            _ => MathF.Sqrt(MathF.Pow(BinaryPrimitives.ReadSingleLittleEndian(raw.AsSpan(i * 8)), 2) + MathF.Pow(BinaryPrimitives.ReadSingleLittleEndian(raw.AsSpan(i * 8 + 4)), 2)),
          };
          BinaryPrimitives.WriteSingleLittleEndian(output.AsSpan(i * 4), value);
        }

        return output;
      }
    }
  }

  /// <summary>Writes a picture as a one-plane, uncompressed CZI.</summary>
  /// <remarks>Gray8, Gray16, GrayF32, Rgb24, Rgb48, RgbF32 and Rgba32 map to Gray8, Gray16, Gray32Float, Bgr24, Bgr48, Bgr96Float and Bgra32; other formats are converted to the nearest of these.</remarks>
  public static ZeissCziFile FromRawImage(RawImage image) {
    ArgumentNullException.ThrowIfNull(image);
    var (format, pixelType) = image.Format switch {
      PixelFormat.Gray8 => (PixelFormat.Gray8, 0),
      PixelFormat.Gray16 or PixelFormat.Gray10 or PixelFormat.GrayAlpha32 => (PixelFormat.Gray16, 1),
      PixelFormat.GrayF32 or PixelFormat.GrayF16 or PixelFormat.GrayAlphaF32 or PixelFormat.GrayAlphaF16 => (PixelFormat.GrayF32, 2),
      PixelFormat.Rgb48 or PixelFormat.Rgba64 => (PixelFormat.Rgb48, 4),
      PixelFormat.RgbF32 or PixelFormat.RgbF16 or PixelFormat.RgbaF32 or PixelFormat.RgbaF16 => (PixelFormat.RgbF32, 8),
      _ when image.HasAlpha => (PixelFormat.Rgba32, 9),
      _ => (PixelFormat.Rgb24, 3),
    };
    var source = image.EnsureFormat(format);
    var pixels = checked(image.Width * image.Height);
    var data = source.PixelData.AsSpan(0, pixels * RawImage.BytesPerPixel(format)).ToArray();

    // Back to the stored layout: little-endian samples, blue first.
    switch (pixelType) {
      case 1:
        for (var i = 0; i < data.Length; i += 2)
          (data[i], data[i + 1]) = (data[i + 1], data[i]);
        break;
      case 3:
        for (var i = 0; i < data.Length; i += 3)
          (data[i], data[i + 2]) = (data[i + 2], data[i]);
        break;
      case 9:
        for (var i = 0; i < data.Length; i += 4)
          (data[i], data[i + 2]) = (data[i + 2], data[i]);
        break;
      case 4: {
        var copy = data.ToArray();
        for (var i = 0; i < pixels; ++i)
          for (var c = 0; c < 3; ++c)
            BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(i * 6 + (2 - c) * 2), BinaryPrimitives.ReadUInt16BigEndian(copy.AsSpan(i * 6 + c * 2)));
        break;
      }
      case 8: {
        var copy = data.ToArray();
        for (var i = 0; i < pixels; ++i)
          for (var c = 0; c < 3; ++c)
            copy.AsSpan(i * 12 + c * 4, 4).CopyTo(data.AsSpan(i * 12 + (2 - c) * 4));
        break;
      }
    }

    ZeissCziDimension[] dimensions = [
      new("X", 0, image.Width, image.Width),
      new("Y", 0, image.Height, image.Height),
      new("C", 0, 1, 1),
      new("Z", 0, 1, 1),
      new("T", 0, 1, 1),
      new("S", 0, 1, 1),
      new("M", 0, 1, 1),
    ];
    return new() {
      SubBlocks = [new() { PixelType = pixelType, Compression = 0, Dimensions = dimensions, Data = data }],
    };
  }
}
