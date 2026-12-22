using System;
using System.IO;
using FileFormat.Codecs.ConsoleTextures;

namespace FileFormat.Bntx;

/// <summary>Where each level and layer of a BNTX texture lies in its image data, and its untiling.</summary>
/// <remarks>
/// Levels follow one another inside a layer at the offsets of the mipmap table; a layer is padded
/// to whole blocks of GOBs (tegra_swizzle's surface layout). Each level has its own block height,
/// shrunk from the first level's while half of it still covers the level. Pitch-linear data rows
/// are padded to 32 bytes.
/// </remarks>
internal static class BntxLayout {

  /// <summary>The shape of one level: elements across and down, the block height, and its stored size.</summary>
  internal readonly record struct Level(int ElementsX, int ElementsY, int BytesPerElement, int BlockHeight, long Size);

  private static (int Bw, int Bh, int Bytes) _Shape(BntxTexture texture) {
    if (!BntxPixelFormat.TryDescribe(texture.Format, out var bw, out var bh, out var bytes, out var refusal))
      throw new InvalidDataException(refusal);

    return (bw, bh, bytes);
  }

  /// <summary>The block height of the first level, from the packaged layout when the texture has one.</summary>
  internal static int BlockHeightMip0(BntxTexture texture, int elementsY0)
    => (texture.Flags & 1) != 0 ? texture.LayoutBlockHeight : TextureSwizzle.TegraBlockHeight(elementsY0);

  internal static Level Describe(BntxTexture texture, int level) {
    var (bw, bh, bytes) = _Shape(texture);
    var elementsX = (Math.Max(1, texture.Width >> level) + bw - 1) / bw;
    var elementsY = (Math.Max(1, texture.Height >> level) + bh - 1) / bh;
    if (texture.TileMode == 1) {
      var pitch = ((long)elementsX * bytes + 31) & ~31L;
      return new(elementsX, elementsY, bytes, 0, pitch * elementsY);
    }

    var elementsY0 = (texture.Height + bh - 1) / bh;
    var mip0 = BlockHeightMip0(texture, elementsY0);
    var blockHeight = level == 0 ? _FirstLevelBlockHeight(elementsY, mip0) : TextureSwizzle.TegraMipBlockHeight(elementsY, mip0);
    return new(elementsX, elementsY, bytes, blockHeight, TextureSwizzle.TegraBlockLinearSize(elementsX, elementsY, bytes, blockHeight));
  }

  // The full-size level keeps the stored block height unless the texture is shorter than half a
  // block, then it uses half — BNTX-Editor's rule. A file whose stored height fits its texture, as
  // Nintendo's tools write them, is unaffected; jam-bntx writes 16 GOBs for every texture and its
  // short textures are only drawn correctly this way. Smaller levels follow the hardware rule.
  private static int _FirstLevelBlockHeight(int elementsY, int stored)
    => stored > 1 && TextureSwizzle.NextPowerOfTwo(elementsY) < stored * TextureSwizzle.TegraGobHeight ? stored / 2 : stored;

  /// <summary>Bytes from one array layer to the next.</summary>
  internal static long LayerStride(BntxTexture texture) {
    if (texture.ArrayLength <= 1)
      return 0;

    if (texture.TileMode == 1)
      return texture.Data.Length / texture.ArrayLength;

    var last = texture.MipCount - 1;
    var (_, bh, _) = _Shape(texture);
    var elementsY0 = (texture.Height + bh - 1) / bh;
    return TextureSwizzle.TegraAlignLayerSize(texture.MipOffsets[last] + Describe(texture, last).Size, elementsY0, BlockHeightMip0(texture, elementsY0));
  }

  /// <summary>Bytes every layer and level take together, as a writer lays them out.</summary>
  internal static long TotalSize(BntxTexture texture) {
    var layer = 0L;
    for (var level = 0; level < texture.MipCount; ++level)
      layer += Describe(texture, level).Size;

    if (texture.TileMode != 1) {
      var (_, bh, _) = _Shape(texture);
      var elementsY0 = (texture.Height + bh - 1) / bh;
      layer = TextureSwizzle.TegraAlignLayerSize(layer, elementsY0, BlockHeightMip0(texture, elementsY0));
    }

    return layer * Math.Max(1, texture.ArrayLength);
  }

  /// <summary>Checks that the first level of every layer lies inside the data, before anything is decoded.</summary>
  internal static void Validate(BntxTexture texture) {
    var first = Describe(texture, 0);
    var stride = LayerStride(texture);
    var end = (long)(Math.Max(1, texture.ArrayLength) - 1) * stride + texture.MipOffsets[0] + first.Size;
    if (end > texture.Data.Length)
      throw new InvalidDataException($"Texture '{texture.Name}', {texture.Width}x{texture.Height} with {texture.ArrayLength} layer(s), needs {end} bytes of image data; {texture.Data.Length} are stored.");
  }

  /// <summary>Copies one level of one layer out of the stored data into row order.</summary>
  internal static byte[] Untile(BntxTexture texture, int layer, int level, bool switch2) {
    if (texture.StorageDimension == 3 || texture.Depth > 1)
      throw new InvalidDataException($"Texture '{texture.Name}' is a 3D texture, which is not decoded.");

    ArgumentOutOfRangeException.ThrowIfNegative(layer);
    ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(layer, Math.Max(1, texture.ArrayLength));
    ArgumentOutOfRangeException.ThrowIfNegative(level);
    ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(level, texture.MipCount);

    var shape = Describe(texture, level);
    var start = layer * LayerStride(texture) + texture.MipOffsets[level];
    if (start < 0 || start > texture.Data.Length || shape.Size > texture.Data.Length - start)
      throw new InvalidDataException($"Level {level} of layer {layer} of texture '{texture.Name}' runs past the end of its {texture.Data.Length} bytes of image data.");

    var stored = texture.Data.AsSpan((int)start, (int)shape.Size);
    var rows = new byte[checked(shape.ElementsX * shape.ElementsY * shape.BytesPerElement)];
    if (texture.TileMode == 1) {
      var pitch = (int)(shape.Size / shape.ElementsY);
      var rowBytes = shape.ElementsX * shape.BytesPerElement;
      for (var y = 0; y < shape.ElementsY; ++y)
        stored.Slice(y * pitch, rowBytes).CopyTo(rows.AsSpan(y * rowBytes));

      return rows;
    }

    var (width, bytes, blockHeight) = (shape.ElementsX, shape.BytesPerElement, shape.BlockHeight);
    TextureSwizzle.ToRows(stored, rows, shape.ElementsX, shape.ElementsY, bytes,
      (x, y) => TextureSwizzle.TegraBlockLinearIndex(x, y, width, bytes, blockHeight, switch2));
    return rows;
  }

  /// <summary>Tiles a row-ordered single-level, single-layer picture into block-linear storage.</summary>
  internal static byte[] Tile(BntxTexture texture, ReadOnlySpan<byte> rows, bool switch2 = false) {
    var shape = Describe(texture, 0);
    var stored = new byte[TotalSize(texture with { MipOffsets = [0], ArrayLength = 1 })];
    var (width, bytes, blockHeight) = (shape.ElementsX, shape.BytesPerElement, shape.BlockHeight);
    TextureSwizzle.FromRows(rows, stored, shape.ElementsX, shape.ElementsY, bytes,
      (x, y) => TextureSwizzle.TegraBlockLinearIndex(x, y, width, bytes, blockHeight, switch2));
    return stored;
  }
}
