using System;
using System.Buffers.Binary;
using System.IO;
using System.IO.Compression;
using FileFormat.Core;

namespace FileFormat.DxpImage;

/// <summary>Dexter DXP1 bitmap, in RGB24 or little-endian RGB565, raw or zlib-compressed.</summary>
/// <remarks>Format layout follows Deark's dxp_image module; see the accompanying attribution.</remarks>
public readonly record struct DxpImageFile
  : IImageFormatReader<DxpImageFile>, IImageToRawImage<DxpImageFile>,
    IImageFromRawImage<DxpImageFile>, IImageFormatWriter<DxpImageFile>, IImageInfoReader<DxpImageFile> {

  private const int _HEADER_SIZE = 16;
  private const int _MAX_SIDE = ushort.MaxValue;
  private const int _MAX_RASTER_BYTES = 192_000_000;
  private static ReadOnlySpan<byte> _Magic => [0x44, 0x58, 0x50, 0x31, 1];

  static string IImageFormatMetadata<DxpImageFile>.PrimaryExtension => ".dxp";
  static string[] IImageFormatMetadata<DxpImageFile>.FileExtensions => [".dxp"];
  static VideoMode[] IImageFormatMetadata<DxpImageFile>.VideoModes => [
    new("RGB", [(new IntegerRange(1, _MAX_SIDE), new IntegerRange(1, _MAX_SIDE))]),
  ];
  static bool? IImageFormatMetadata<DxpImageFile>.MatchesSignature(ReadOnlySpan<byte> header)
    => _TryHeader(header, out _, out _, out _, out _, out _);

  public int Width { get; init; }
  public int Height { get; init; }
  public int BitsPerPixel { get; init; }
  public bool Compressed { get; init; }
  /// <summary>The native raster bytes, including the original RGB565 words when applicable.</summary>
  public byte[] PixelData { get; init; }
  /// <summary>The sixth header byte, not interpreted by the reference reader.</summary>
  public byte HeaderFlags { get; init; }

  private static bool _TrySize(int width, int height, int depth, out int size) {
    size = 0;
    if (width is < 1 or > _MAX_SIDE || height is < 1 or > _MAX_SIDE || depth is not (16 or 24))
      return false;
    var length = (long)width * height * (depth / 8);
    if (length > _MAX_RASTER_BYTES)
      return false;
    size = (int)length;
    return true;
  }

  private static bool _TryHeader(ReadOnlySpan<byte> data, out int width, out int height, out int depth, out bool compressed, out int size) {
    width = height = depth = size = 0;
    compressed = false;
    if (data.Length < _HEADER_SIZE || !data[..5].SequenceEqual(_Magic) || data[11] > 1)
      return false;
    width = BinaryPrimitives.ReadUInt16BigEndian(data[6..]);
    height = BinaryPrimitives.ReadUInt16BigEndian(data[8..]);
    depth = data[10];
    compressed = data[11] == 1;
    var length = BinaryPrimitives.ReadUInt32BigEndian(data[12..]);
    return _TrySize(width, height, depth, out size)
      && length == data.Length - _HEADER_SIZE && (compressed ? length >= 6 : length == size);
  }

  public static ImageInfo? ReadImageInfo(ReadOnlySpan<byte> header)
    => _TryHeader(header, out var w, out var h, out var depth, out var compressed, out _)
      ? new ImageInfo(w, h, depth, depth == 16 ? "RGB565" : "RGB", compressed ? "Zlib" : "None") : null;

  public static DxpImageFile FromSpan(ReadOnlySpan<byte> data) {
    if (!_TryHeader(data, out var width, out var height, out var depth, out var compressed, out var size))
      throw new InvalidDataException("Invalid DXP1 header, raster size, compression or bit depth.");

    byte[] pixels;
    if (compressed) {
      pixels = new byte[size];
      using var input = new MemoryStream(data[_HEADER_SIZE..].ToArray(), writable: false);
      using var zlib = new ZLibStream(input, CompressionMode.Decompress);
      var count = 0;
      while (count < pixels.Length) {
        var read = zlib.Read(pixels.AsSpan(count));
        if (read == 0)
          throw new InvalidDataException("DXP zlib raster ended before its declared dimensions.");
        count += read;
      }
      if (zlib.ReadByte() != -1)
        throw new InvalidDataException("DXP zlib raster exceeds its declared dimensions.");
    } else
      pixels = data[_HEADER_SIZE..].ToArray();

    return new() { Width = width, Height = height, BitsPerPixel = depth, Compressed = compressed,
      PixelData = pixels, HeaderFlags = data[5] };
  }

  public static RawImage ToRawImage(DxpImageFile file) {
    if (file.BitsPerPixel == 24)
      return new() { Width = file.Width, Height = file.Height, Format = PixelFormat.Rgb24, PixelData = file.PixelData[..] };

    // Deark scales 5/6-bit components to nearest, not by truncation or bit replication.
    var rgb = new byte[file.Width * file.Height * 3];
    for (var i = 0; i < file.Width * file.Height; ++i) {
      var word = BinaryPrimitives.ReadUInt16LittleEndian(file.PixelData.AsSpan(i * 2));
      rgb[i * 3] = (byte)(((word >> 11) * 255 + 15) / 31);
      rgb[i * 3 + 1] = (byte)((((word >> 5) & 63) * 255 + 31) / 63);
      rgb[i * 3 + 2] = (byte)(((word & 31) * 255 + 15) / 31);
    }
    return new() { Width = file.Width, Height = file.Height, Format = PixelFormat.Rgb24, PixelData = rgb };
  }

  public static DxpImageFile FromRawImage(RawImage image) {
    ArgumentNullException.ThrowIfNull(image);
    var depth = image.Format == PixelFormat.Rgb565 ? 16 : 24;
    if (!_TrySize(image.Width, image.Height, depth, out _))
      throw new ArgumentException("DXP image exceeds supported raster bounds.", nameof(image));
    var pixels = depth == 16 ? image.PixelData[..] : image.ToRgb24()[..];
    return new() { Width = image.Width, Height = image.Height, BitsPerPixel = depth, Compressed = true, PixelData = pixels };
  }

  public static byte[] ToBytes(DxpImageFile file) {
    if (!_TrySize(file.Width, file.Height, file.BitsPerPixel, out var size) || file.PixelData is null || file.PixelData.Length != size)
      throw new ArgumentException("Invalid DXP raster dimensions, depth or pixel length.", nameof(file));
    var payload = file.PixelData;
    if (file.Compressed) {
      using var stream = new MemoryStream();
      using (var zlib = new ZLibStream(stream, CompressionLevel.Optimal, leaveOpen: true))
        zlib.Write(payload);
      payload = stream.ToArray();
    }
    var result = new byte[_HEADER_SIZE + payload.Length];
    _Magic.CopyTo(result);
    result[5] = file.HeaderFlags;
    BinaryPrimitives.WriteUInt16BigEndian(result.AsSpan(6), (ushort)file.Width);
    BinaryPrimitives.WriteUInt16BigEndian(result.AsSpan(8), (ushort)file.Height);
    result[10] = (byte)file.BitsPerPixel;
    result[11] = (byte)(file.Compressed ? 1 : 0);
    BinaryPrimitives.WriteUInt32BigEndian(result.AsSpan(12), (uint)payload.Length);
    payload.CopyTo(result, _HEADER_SIZE);
    return result;
  }
}
