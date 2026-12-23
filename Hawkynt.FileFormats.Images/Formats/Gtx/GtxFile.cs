using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;
using FileFormat.Gx2;

namespace FileFormat.Gtx;

/// <summary>A Wii U GX2 texture file (GTX / GFD): a <c>Gfx2</c> header and <c>BLK{</c> blocks holding tiled surfaces.</summary>
/// <remarks>
/// Each slice of each surface's base level is one image; mip
/// levels are decoded through <see cref="DecodeLevel"/>. See SPEC.md for the layout and sources.
/// </remarks>
[FormatMagicBytes([0x47, 0x66, 0x78, 0x32])]
[FormatMimeType("image/x-nintendo-gtx")]
public sealed partial record GtxFile : IImageFormatReader<GtxFile>, IImageToRawImage<GtxFile>, IImageInfoReader<GtxFile>,
  IMultiImageFileFormat<GtxFile>, IImageFromRawImage<GtxFile>, IImageFormatWriter<GtxFile> {

  internal const int HeaderSize = 0x20;
  internal const int BlockHeaderSize = 0x20;
  internal const int SurfaceSize = 0x9C;

  /// <summary>The largest surface side GX2 allows.</summary>
  public const int MaxDimension = 8192;

  /// <summary>The most slices a surface may have here.</summary>
  public const int MaxSlices = 2048;

  static string IImageFormatMetadata<GtxFile>.PrimaryExtension => ".gtx";
  static string[] IImageFormatMetadata<GtxFile>.FileExtensions => [".gtx"];
  static FormatCapability IImageFormatMetadata<GtxFile>.Capabilities => FormatCapability.MultiImage;

  /// <summary>Major version of the file header (6 or 7).</summary>
  public uint MajorVersion { get; init; } = 7;

  /// <summary>Minor version of the file header.</summary>
  public uint MinorVersion { get; init; } = 1;

  /// <summary>Whether image and mip block payloads are aligned in the file.</summary>
  public bool AlignBlocks { get; init; } = true;

  /// <summary>The textures, in file order.</summary>
  public IReadOnlyList<GtxSurface> Surfaces { get; init; } = [];

  /// <summary>The block types for surface, image and mip data; version 6.0 numbers them one lower.</summary>
  private static (uint Surface, uint Image, uint Mip)? _BlockTypes(uint major, uint minor) => (major, minor) switch {
    (6, 0) => (0x0A, 0x0B, 0x0C),
    (6, _) or (7, _) => (0x0B, 0x0C, 0x0D),
    _ => null,
  };

  public static ImageInfo? ReadImageInfo(ReadOnlySpan<byte> header) {
    if (header.Length < HeaderSize || !header.StartsWith("Gfx2"u8))
      return null;

    var types = _BlockTypes(BinaryPrimitives.ReadUInt32BigEndian(header[8..]), BinaryPrimitives.ReadUInt32BigEndian(header[12..]));
    if (types == null)
      return null;

    var position = (int)Math.Min(BinaryPrimitives.ReadUInt32BigEndian(header[4..]), int.MaxValue);
    while (position >= HeaderSize && position + BlockHeaderSize <= header.Length && header[position..].StartsWith("BLK{"u8)) {
      var block = header[position..];
      var type = BinaryPrimitives.ReadUInt32BigEndian(block[0x10..]);
      var size = BinaryPrimitives.ReadUInt32BigEndian(block[0x14..]);
      var dataAt = position + (int)BinaryPrimitives.ReadUInt32BigEndian(block[4..]);
      if (type == types.Value.Surface) {
        if (dataAt + 0x18 > header.Length)
          return null;

        var surface = header[dataAt..];
        var format = BinaryPrimitives.ReadUInt32BigEndian(surface[0x14..]);
        var bits = Gx2SurfaceDecoder.Element(format) is { } element ? element.BitsPerElement / (element.BlockSize * element.BlockSize) : 0;
        return new((int)BinaryPrimitives.ReadUInt32BigEndian(surface[4..]), (int)BinaryPrimitives.ReadUInt32BigEndian(surface[8..]),
          bits == 0 ? 32 : bits, "RGBA", Gx2SurfaceDecoder.Name(format));
      }

      if (size > (uint)(header.Length - dataAt))
        return null;
      position = dataAt + (int)size;
    }

    return null;
  }

  public static GtxFile FromSpan(ReadOnlySpan<byte> data) {
    if (data.Length < HeaderSize || !data.StartsWith("Gfx2"u8))
      throw new InvalidDataException("Not a GTX file: the Gfx2 signature is missing.");

    var headerSize = BinaryPrimitives.ReadUInt32BigEndian(data[4..]);
    var major = BinaryPrimitives.ReadUInt32BigEndian(data[8..]);
    var minor = BinaryPrimitives.ReadUInt32BigEndian(data[12..]);
    var gpu = BinaryPrimitives.ReadUInt32BigEndian(data[16..]);
    var types = _BlockTypes(major, minor) ?? throw new InvalidDataException($"GTX version {major}.{minor} is not supported (6.x and 7.x are).");
    if (gpu != 2)
      throw new InvalidDataException($"GTX GPU version {gpu} is not the Wii U's (2).");
    if (headerSize < HeaderSize || headerSize > data.Length)
      throw new InvalidDataException("GTX header size lies outside the file.");

    var surfaces = new List<GtxSurface>();
    GtxSurface? pending = null;
    var position = (int)headerSize;
    while (position < data.Length) {
      if (position + BlockHeaderSize > data.Length || !data[position..].StartsWith("BLK{"u8))
        throw new InvalidDataException($"GTX block at {position} is missing its BLK{{ header.");

      var block = data[position..];
      var blockHeaderSize = BinaryPrimitives.ReadUInt32BigEndian(block[4..]);
      var type = BinaryPrimitives.ReadUInt32BigEndian(block[0x10..]);
      var size = BinaryPrimitives.ReadUInt32BigEndian(block[0x14..]);
      if (blockHeaderSize < BlockHeaderSize || blockHeaderSize > data.Length - position || size > data.Length - position - blockHeaderSize)
        throw new InvalidDataException($"GTX block at {position} runs past the end of the file.");

      var payload = data.Slice(position + (int)blockHeaderSize, (int)size);
      position += (int)(blockHeaderSize + size);

      if (type == 1) // end of file
        break;

      if (type == types.Surface) {
        if (pending != null)
          surfaces.Add(_Complete(pending));
        pending = _ReadSurface(payload);
      } else if (type == types.Image) {
        if (pending == null || pending.ImageData.Length != 0)
          throw new InvalidDataException("GTX image data block without a surface block before it.");
        pending = pending with { ImageData = payload.ToArray() };
      } else if (type == types.Mip) {
        if (pending == null || pending.ImageData.Length == 0 || pending.MipData.Length != 0)
          throw new InvalidDataException("GTX mip data block without a surface and image before it.");
        pending = pending with { MipData = payload.ToArray() };
      }
      // Other blocks (padding, shaders, user data) carry nothing for an image.
    }

    if (pending != null)
      surfaces.Add(_Complete(pending));
    if (surfaces.Count == 0)
      throw new InvalidDataException("GTX file holds no texture.");

    return new() { MajorVersion = major, MinorVersion = minor, AlignBlocks = BinaryPrimitives.ReadUInt32BigEndian(data[20..]) != 0, Surfaces = surfaces };
  }

  private static GtxSurface _Complete(GtxSurface surface)
    => surface.ImageData.Length == 0 ? throw new InvalidDataException("GTX surface block has no image data block.") : surface;

  private static GtxSurface _ReadSurface(ReadOnlySpan<byte> payload) {
    if (payload.Length < SurfaceSize)
      throw new InvalidDataException($"GTX surface block holds {payload.Length} bytes, fewer than the {SurfaceSize} of a GX2Texture.");

    var words = new uint[SurfaceSize / 4];
    for (var i = 0; i < words.Length; ++i)
      words[i] = BinaryPrimitives.ReadUInt32BigEndian(payload[(i * 4)..]);

    uint U32(int index) => words[index];

    var surface = new GtxSurface {
      Dimension = U32(0),
      Width = (int)Math.Min(U32(1), int.MaxValue),
      Height = (int)Math.Min(U32(2), int.MaxValue),
      Depth = (int)Math.Min(U32(3), int.MaxValue),
      MipCount = (int)Math.Min(U32(4), int.MaxValue),
      Format = U32(5),
      AntiAliasing = U32(6),
      Use = U32(7),
      TileMode = (Gx2TileMode)U32(12),
      Swizzle = U32(13),
      Alignment = U32(14),
      Pitch = (int)Math.Min(U32(15), int.MaxValue),
      MipOffsets = words[16..29],
      View = new(U32(29), U32(30), U32(31), U32(32)),
      ComponentSelectors = payload.Slice(0x84, 4).ToArray(),
      TextureRegisters = words[34..],
    };

    _ValidateGeometry(surface);
    return surface;
  }

  private static void _ValidateGeometry(GtxSurface surface) {
    if (surface.Width is <= 0 or > MaxDimension || surface.Height is <= 0 or > MaxDimension)
      throw new InvalidDataException($"GTX surface of {surface.Width}x{surface.Height} is outside 1..{MaxDimension}.");
    if (surface.Dimension > 7)
      throw new InvalidDataException($"GTX surface dimension {surface.Dimension} is not defined.");
    if (surface.Depth is < 1 or > MaxSlices)
      throw new InvalidDataException($"GTX surface depth {surface.Depth} is outside 1..{MaxSlices}.");
    if (surface.MipCount is < 1 or > 14)
      throw new InvalidDataException($"GTX surface has {surface.MipCount} mip levels; 1..14 are possible.");
    if (surface.TileMode is < Gx2TileMode.LinearGeneral or > Gx2TileMode.LinearSpecial)
      throw new InvalidDataException($"GTX tile mode {(int)surface.TileMode} is not defined.");

  }

  /// <summary>The bytes of one tiled mip level as stored.</summary>
  public static ReadOnlySpan<byte> LevelData(GtxSurface surface, int level) {
    ArgumentNullException.ThrowIfNull(surface);
    if (level < 0 || level >= surface.MipCount)
      throw new ArgumentOutOfRangeException(nameof(level));
    if (level == 0)
      return surface.ImageData;

    // Mip 1 opens the mip data; later offsets count from there.
    var start = level == 1 ? 0u : surface.MipOffsets[level - 1];
    var end = level + 1 < surface.MipCount && surface.MipOffsets[level] != 0 ? surface.MipOffsets[level] : (uint)surface.MipData.Length;
    if (start > end || end > surface.MipData.Length)
      throw new InvalidDataException($"GTX mip level {level} lies outside the mip data.");

    return surface.MipData.AsSpan((int)start, (int)(end - start));
  }

  /// <summary>Untiles one mip level of a surface into linear, slice-major elements (blocks for BC formats).</summary>
  public static byte[] UntileLevel(GtxSurface surface, int level) {
    _CheckDecodable(surface);
    return Gx2SurfaceDecoder.UntileLevel(LevelData(surface, level), surface.Format, surface.TileMode, surface.Swizzle,
      surface.Width, surface.Height, surface.SlicesAt(level), level, surface.IsVolume, surface.IsCube);
  }

  /// <summary>Decodes one slice of one mip level to top-down RGBA32, component selectors applied.</summary>
  public static RawImage DecodeLevel(GtxSurface surface, int level, int slice = 0) {
    var linear = UntileLevel(surface, level);
    var slices = surface.SlicesAt(level);
    if ((uint)slice >= (uint)slices)
      throw new ArgumentOutOfRangeException(nameof(slice));

    var width = Math.Max(1, surface.Width >> level);
    var height = Math.Max(1, surface.Height >> level);
    var sliceBytes = linear.Length / slices;
    var rgba = Gx2SurfaceDecoder.ToRgba(linear.AsSpan(slice * sliceBytes, sliceBytes), surface.Format, width, height);
    Gx2SurfaceDecoder.ApplyComponentSelectors(rgba, surface.ComponentSelectors);
    return new() { Width = width, Height = height, Format = PixelFormat.Rgba32, PixelData = rgba };
  }

  private static void _CheckDecodable(GtxSurface surface) {
    ArgumentNullException.ThrowIfNull(surface);
    if (surface.AntiAliasing != 0)
      throw new NotSupportedException($"GTX multisampled surfaces (AA mode {surface.AntiAliasing}) are not supported.");
    if (Gx2SurfaceDecoder.Element(surface.Format) == null)
      throw new NotSupportedException($"GTX surface format {Gx2SurfaceDecoder.Name(surface.Format)} is not supported.");
  }

  public static int ImageCount(GtxFile file) {
    ArgumentNullException.ThrowIfNull(file);
    var count = 0;
    foreach (var surface in file.Surfaces)
      count += surface.SlicesAt(0);

    return count;
  }

  /// <summary>Decodes the base level of the slice counted across all surfaces.</summary>
  public static RawImage ToRawImage(GtxFile file, int index) {
    ArgumentNullException.ThrowIfNull(file);
    foreach (var surface in file.Surfaces) {
      var slices = surface.SlicesAt(0);
      if (index < slices && index >= 0)
        return DecodeLevel(surface, 0, index);
      index -= slices;
    }

    throw new ArgumentOutOfRangeException(nameof(index));
  }

  public static RawImage ToRawImage(GtxFile file) => ToRawImage(file, 0);
}
