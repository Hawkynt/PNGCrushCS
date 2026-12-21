using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Numerics;
using FileFormat.Core;
using FileFormat.Gx2;

namespace FileFormat.Gtx;

public sealed partial record GtxFile {

  /// <summary>Creates a version 7.1 GTX with one lossless, linear-aligned RGBA8 texture.</summary>
  public static GtxFile FromRawImage(RawImage image) {
    ArgumentNullException.ThrowIfNull(image);
    var surface = new GtxSurface {
      Dimension = 1, Width = image.Width, Height = image.Height, Depth = 1,
      MipCount = 1, Format = 0x1A, Use = 1, TileMode = Gx2TileMode.LinearAligned,
    };
    _ValidateGeometry(surface);
    return new() { Surfaces = [FromLinearLevels(surface, [image.ToRgba32()])] };
  }

  /// <summary>Tiles tightly packed, slice-major mip levels using the supplied GX2 texture descriptor.</summary>
  /// <remarks>Block-compressed formats take compressed blocks. Level zero is the first entry.</remarks>
  public static GtxSurface FromLinearLevels(GtxSurface surface, IReadOnlyList<byte[]> levels) {
    ArgumentNullException.ThrowIfNull(levels);
    _CheckDecodable(surface);
    _ValidateGeometry(surface);
    if (levels.Count != surface.MipCount)
      throw new ArgumentException("Supply one byte array per mip level, including the base.", nameof(levels));
    if ((surface.Use & 4) != 0)
      throw new NotSupportedException("GTX tiling of depth surfaces is not supported.");

    var (blockSize, bits) = Gx2SurfaceDecoder.Element(surface.Format)!.Value;
    var (baseWidth, baseHeight) = Gx2SurfaceDecoder.LevelElements(surface.Width, surface.Height, 0, blockSize);
    var baseInfo = Gx2AddrLib.ComputeSurfaceInfo(surface.TileMode, bits, baseWidth, baseHeight,
      surface.SlicesAt(0), 0, surface.IsVolume, surface.IsCube);
    var baseData = _TileLevel(levels[0], baseWidth, baseHeight, surface.SlicesAt(0), baseInfo, bits, surface.Swizzle);
    var swizzle = surface.Swizzle & 0xFFFF;
    var stopLevel = 13;
    var offsets = new uint[13];

    using var mipData = new MemoryStream();
    for (var level = 1; level < levels.Count; ++level) {
      var (width, height) = Gx2SurfaceDecoder.LevelElements(surface.Width, surface.Height, level, blockSize);
      var slices = surface.SlicesAt(level);
      var info = Gx2AddrLib.ComputeSurfaceInfo(baseInfo.TileMode, bits, width, height, slices, level, surface.IsVolume, surface.IsCube);
      if (info.TileMode < Gx2TileMode.Tiled2DThin1)
        stopLevel = Math.Min(stopLevel, level);

      mipData.Position = _Align(mipData.Position, info.Alignment);
      offsets[level - 1] = level == 1 ? (uint)_Align(baseData.Length, info.Alignment) : (uint)mipData.Position;
      mipData.Write(_TileLevel(levels[level], width, height, slices, info, bits, swizzle));
    }

    if (baseInfo.TileMode is >= Gx2TileMode.Tiled2DThin1 and < Gx2TileMode.LinearSpecial)
      swizzle |= (uint)stopLevel << 16;
    return surface with {
      TileMode = baseInfo.TileMode, Pitch = baseInfo.Pitch, Alignment = baseInfo.Alignment, Swizzle = swizzle,
      MipOffsets = offsets, ImageData = baseData, MipData = mipData.ToArray(), TextureRegisters = null,
    };
  }

  private static byte[] _TileLevel(byte[] linear, int width, int height, int slices, Gx2AddrLib.SurfaceInfo info, int bits, uint swizzle) {
    if (linear.LongLength != (long)width * height * slices * (bits / 8))
      throw new ArgumentException("GTX level data must contain exactly the unpadded elements for every slice.", nameof(linear));

    var output = new byte[checked((int)info.Size)];
    Gx2AddrLib.Tile(linear, output, width, height, slices, info, bits, swizzle);
    return output;
  }

  /// <summary>Serializes one or more GX2 textures in the requested GTX dialect.</summary>
  public static byte[] ToBytes(GtxFile file) {
    ArgumentNullException.ThrowIfNull(file);
    var types = _BlockTypes(file.MajorVersion, file.MinorVersion)
      ?? throw new InvalidDataException($"GTX version {file.MajorVersion}.{file.MinorVersion} cannot be written.");
    if (file.Surfaces.Count == 0)
      throw new InvalidDataException("A GTX file must have at least one texture.");

    using var output = new MemoryStream();
    Span<byte> header = stackalloc byte[HeaderSize];
    _WriteWords(header, [0x47667832, HeaderSize, file.MajorVersion, file.MinorVersion, 2, file.AlignBlocks ? 1u : 0u, 0, 0]);
    output.Write(header);

    Span<byte> descriptor = stackalloc byte[SurfaceSize];
    foreach (var surface in file.Surfaces) {
      _WriteSurface(descriptor, surface);
      _WriteBlock(output, types.Surface, descriptor.Length);
      output.Write(descriptor);
      _WriteData(output, types.Image, surface.ImageData, file.AlignBlocks, surface.Alignment);
      if (surface.MipData.Length != 0)
        _WriteData(output, types.Mip, surface.MipData, file.AlignBlocks, surface.Alignment);
    }

    _WriteBlock(output, 1, 0);
    return output.ToArray();
  }

  private static void _WriteSurface(Span<byte> destination, GtxSurface surface) {
    _ValidateGeometry(surface);
    if (surface.ImageData.Length == 0 || surface.MipCount > 1 && surface.MipData.Length == 0)
      throw new InvalidDataException("GTX texture is missing its image or mip data.");
    if (surface.Pitch <= 0 || !BitOperations.IsPow2(surface.Alignment) || surface.Alignment > int.MaxValue)
      throw new InvalidDataException("GTX texture requires a positive pitch and power-of-two alignment.");
    if (surface.MipOffsets.Length != 13 || surface.ComponentSelectors.Length != 4 || surface.TextureRegisters is { Length: not 5 })
      throw new InvalidDataException("GTX texture requires 13 mip offsets, four selectors and five texture registers.");
    for (var level = 1; level < surface.MipCount; ++level)
      if (LevelData(surface, level).IsEmpty)
        throw new InvalidDataException($"GTX texture has no data for mip level {level}.");

    _WriteWords(destination, [surface.Dimension, (uint)surface.Width, (uint)surface.Height, (uint)surface.Depth,
      (uint)surface.MipCount, surface.Format, surface.AntiAliasing, surface.Use, (uint)surface.ImageData.Length,
      0, (uint)surface.MipData.Length, 0, (uint)surface.TileMode, surface.Swizzle, surface.Alignment, (uint)surface.Pitch]);
    _WriteWords(destination[0x40..], surface.MipOffsets);
    var view = surface.View ?? new(0, (uint)surface.MipCount, 0, (uint)surface.SlicesAt(0));
    _WriteWords(destination[0x74..], [view.FirstMip, view.MipCount, view.FirstSlice, view.SliceCount]);
    surface.ComponentSelectors.CopyTo(destination[0x84..]);
    _WriteWords(destination[0x88..], surface.TextureRegisters ?? _TextureRegisters(surface, view));
  }

  private static uint[] _TextureRegisters(GtxSurface surface, GtxTextureView view) {
    // Latte SQ_TEX_RESOURCE words 0, 1, 4, 5 and 6.
    var format = surface.Format & 0x3F;
    var pixelPitch = (uint)surface.Pitch * (format is >= 0x31 and <= 0x35 ? 4u : 1u);
    var depth = surface.Dimension switch {
      3 => (uint)(surface.SlicesAt(0) / 6 - 1),
      2 or 4 or 5 or 7 => (uint)(surface.Depth - 1),
      _ => 0u,
    };
    var first = surface.Dimension | (((uint)surface.TileMode & 15) << 3) | ((surface.Use & 4) << 5)
      | (((Math.Max(1, pixelPitch / 8) - 1) & 0x7FF) << 8) | ((uint)(surface.Width - 1) << 19);
    var second = (uint)(surface.Height - 1) | (depth << 13) | (format << 26);
    var component = 0x8000u | (view.FirstMip << 28);
    component |= (surface.Format & 0x200) != 0 ? 0x55u : 0u;
    component |= (surface.Format & 0x800) != 0 ? 0x200u : surface.Format & 0x100;
    component |= (surface.Format & 0x400) << 1;
    for (var channel = 0; channel < 4; ++channel)
      component |= (surface.ComponentSelectors[channel] & 7u) << (16 + 3 * channel);

    var lastMip = surface.AntiAliasing is >= 1 and <= 3 ? surface.AntiAliasing : view.FirstMip + Math.Max(1, view.MipCount) - 1;
    var lastSlice = view.FirstSlice + Math.Max(1, view.SliceCount) - 1;
    var range = (lastMip & 15) | ((view.FirstSlice & 0x1FFF) << 4) | ((lastSlice & 0x1FFF) << 17);
    if (surface.IsCube && depth != 0)
      range |= 1u << 30;
    return [first, second, component, range, 0x800000F0];
  }

  private static void _WriteWords(Span<byte> destination, ReadOnlySpan<uint> words) {
    foreach (var word in words) {
      BinaryPrimitives.WriteUInt32BigEndian(destination, word);
      destination = destination[4..];
    }
  }

  private static void _WriteData(MemoryStream output, uint type, byte[] bytes, bool aligned, uint alignment) {
    if (aligned) {
      var start = output.Position + 2 * BlockHeaderSize;
      var padding = (int)(_Align(start, alignment) - start);
      _WriteBlock(output, 2, padding);
      output.Position += padding;
    }

    _WriteBlock(output, type, bytes.Length);
    output.Write(bytes);
  }

  private static long _Align(long offset, uint alignment) => (offset + alignment - 1) & -(long)alignment;

  private static void _WriteBlock(Stream output, uint type, int size) {
    Span<byte> header = stackalloc byte[BlockHeaderSize];
    _WriteWords(header, [0x424C4B7B, BlockHeaderSize, 1, 0, type, (uint)size, 0, 0]);
    output.Write(header);
  }
}
