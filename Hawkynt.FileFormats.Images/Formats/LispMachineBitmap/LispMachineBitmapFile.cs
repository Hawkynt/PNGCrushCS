using System;
using System.Buffers.Binary;
using System.IO;
using System.Numerics;
using FileFormat.Core;

namespace FileFormat.LispMachineBitmap;

/// <summary>A Lisp Machine bit-array file with inverted, little-endian sample slots.</summary>
/// <remarks>Original packed samples and reserved bytes are retained, including 17–32-bit data that cannot
/// be represented losslessly by the interchange grayscale formats.</remarks>
public readonly record struct LispMachineBitmapFile
  : IImageFormatReader<LispMachineBitmapFile>, IImageToRawImage<LispMachineBitmapFile>,
    IImageFromRawImage<LispMachineBitmapFile>, IImageFormatWriter<LispMachineBitmapFile>,
    IImageInfoReader<LispMachineBitmapFile> {

  private const int _HEADER = 37;
  private const int _MAX_WIDTH = 32736;
  private const int _MAX_HEIGHT = 32767;
  private const int _MAX_PIXELS = 32_000_000;
  private static ReadOnlySpan<byte> _Magic => "This is a BitMap file"u8;

  static string IImageFormatMetadata<LispMachineBitmapFile>.PrimaryExtension => ".lispm";
  static string[] IImageFormatMetadata<LispMachineBitmapFile>.FileExtensions => [".lispm"];
  static VideoMode[] IImageFormatMetadata<LispMachineBitmapFile>.VideoModes => [
    new("Grayscale", [(new IntegerRange(1, _MAX_WIDTH), new IntegerRange(1, _MAX_HEIGHT))]),
  ];
  static bool? IImageFormatMetadata<LispMachineBitmapFile>.MatchesSignature(ReadOnlySpan<byte> header)
    => _TryHeader(header, out _, out _, out _, out _);

  public int Width { get; init; }
  public int Height { get; init; }
  /// <summary>Stored depth; zero is the historical one-bit encoding.</summary>
  public byte Depth { get; init; }
  /// <summary>The native inverted packed rows, including padding.</summary>
  public byte[] PackedData { get; init; }
  public byte[]? Reserved { get; init; }

  private static int _SlotBits(int depth) => (int)BitOperations.RoundUpToPowerOf2((uint)Math.Max(depth, 1));
  private static uint _Mask(int bits) => bits == 32 ? uint.MaxValue : (1u << bits) - 1;
  private static int _PaddedWidth(int width) => (width + 31) & ~31;

  private static bool _TrySize(int width, int height, int depth, out int size) {
    size = 0;
    if (width is < 1 or > _MAX_WIDTH || height is < 1 or > _MAX_HEIGHT || depth is < 0 or > 32
        || (long)width * height > _MAX_PIXELS)
      return false;
    size = checked(_PaddedWidth(width) * _SlotBits(depth) / 8 * height);
    return true;
  }

  private static bool _TryHeader(ReadOnlySpan<byte> data, out int width, out int height, out byte depth, out int size) {
    width = height = size = 0;
    depth = 0;
    if (data.Length < _HEADER || !data.StartsWith(_Magic))
      return false;
    width = BinaryPrimitives.ReadUInt16LittleEndian(data[21..]);
    height = BinaryPrimitives.ReadUInt16LittleEndian(data[23..]);
    depth = data[27];
    return _TrySize(width, height, depth, out size)
      && BinaryPrimitives.ReadUInt16LittleEndian(data[25..]) == _PaddedWidth(width);
  }

  public static ImageInfo? ReadImageInfo(ReadOnlySpan<byte> header)
    => _TryHeader(header, out var w, out var h, out var depth, out _)
      ? new ImageInfo(w, h, Math.Max((int)depth, 1), "Grayscale", "None") : null;

  public static LispMachineBitmapFile FromSpan(ReadOnlySpan<byte> data) {
    if (!_TryHeader(data, out var w, out var h, out var depth, out var size) || data.Length != _HEADER + size)
      throw new InvalidDataException("Invalid Lisp Machine bitmap header, padding or raster length.");
    return new() { Width = w, Height = h, Depth = depth, Reserved = data[28.._HEADER].ToArray(),
      PackedData = data[_HEADER..].ToArray() };
  }

  private static uint _Sample(ReadOnlySpan<byte> data, int bit, int slot) {
    var offset = bit >> 3;
    return slot switch {
      32 => ~BinaryPrimitives.ReadUInt32LittleEndian(data[offset..]),
      16 => (uint)(ushort)~BinaryPrimitives.ReadUInt16LittleEndian(data[offset..]),
      _ => ((uint)~data[offset] >> (bit & 7)) & _Mask(slot),
    };
  }

  public static RawImage ToRawImage(LispMachineBitmapFile file) {
    var depth = Math.Max((int)file.Depth, 1);
    var slot = _SlotBits(depth);
    var stride = _PaddedWidth(file.Width) * slot;
    var maximum = _Mask(depth);
    var wide = depth > 8;
    var pixels = new byte[file.Width * file.Height * (wide ? 2 : 1)];
    for (var y = 0; y < file.Height; ++y)
    for (var x = 0; x < file.Width; ++x) {
      // Some old files use the unused high bits of a slot; only declared sample bits are significant.
      var row = file.PackedData.AsSpan(y * (stride / 8), stride / 8);
      var value = _Sample(row, x * slot, slot) & maximum;
      var at = y * file.Width + x;
      if (wide)
        BinaryPrimitives.WriteUInt16BigEndian(pixels.AsSpan(at * 2), (ushort)(((ulong)value * 65535 + maximum / 2) / maximum));
      else
        pixels[at] = (byte)(((ulong)value * 255 + maximum / 2) / maximum);
    }
    return new() { Width = file.Width, Height = file.Height, Format = wide ? PixelFormat.Gray16 : PixelFormat.Gray8, PixelData = pixels };
  }

  public static LispMachineBitmapFile FromRawImage(RawImage image) {
    ArgumentNullException.ThrowIfNull(image);
    var depth = (byte)(image.Format == PixelFormat.Gray16 ? 16 : 8);
    if (!_TrySize(image.Width, image.Height, depth, out var size))
      throw new ArgumentException("Lisp Machine bitmap exceeds supported dimensions.", nameof(image));
    var gray = image.EnsureFormat(depth == 16 ? PixelFormat.Gray16 : PixelFormat.Gray8);
    if (!gray.HasEnoughPixelData)
      throw new ArgumentException("Incomplete grayscale raster.", nameof(image));
    var bytes = new byte[size];
    Array.Fill(bytes, (byte)255);
    var stride = _PaddedWidth(gray.Width) * (depth / 8);
    for (var y = 0; y < gray.Height; ++y)
    for (var x = 0; x < gray.Width; ++x) {
      var index = y * gray.Width + x;
      if (depth == 16) {
        var value = BinaryPrimitives.ReadUInt16BigEndian(gray.PixelData.AsSpan(index * 2));
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(y * stride + x * 2), (ushort)~value);
      } else
        bytes[y * stride + x] = (byte)~gray.PixelData[index];
    }
    return new() { Width = gray.Width, Height = gray.Height, Depth = depth, PackedData = bytes };
  }

  public static byte[] ToBytes(LispMachineBitmapFile file) {
    if (!_TrySize(file.Width, file.Height, file.Depth, out var size)
        || file.PackedData is null || file.PackedData.Length != size
        || file.Reserved is { Length: not 9 })
      throw new ArgumentException("Invalid Lisp Machine bitmap fields.", nameof(file));
    var result = new byte[_HEADER + size];
    _Magic.CopyTo(result);
    BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan(21), (ushort)file.Width);
    BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan(23), (ushort)file.Height);
    BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan(25), (ushort)_PaddedWidth(file.Width));
    result[27] = file.Depth;
    file.Reserved?.CopyTo(result, 28);
    file.PackedData.CopyTo(result, _HEADER);
    return result;
  }
}
