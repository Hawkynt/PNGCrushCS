using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using FileFormat.Basis;

namespace FileFormat.Ktx;

/// <summary>One BasisLZ image descriptor: where an image's ETC1S colour and alpha slices lie within its level.</summary>
internal readonly record struct Ktx2BasisLzImageDesc(uint Flags, uint RgbOffset, uint RgbLength, uint AlphaOffset, uint AlphaLength) {

  /// <summary>ETC1S_P_FRAME: the image is a video P-frame that copies blocks from the previous frame.</summary>
  public const uint FlagPFrame = 2;

  public const int Size = 20;
}

/// <summary>
/// The BasisLZ supercompression global data of a KTX2 file (KTX 2.0 specification, section "BasisLZ Global
/// Data"): the shared ETC1S endpoint and selector codebooks, the Huffman tables and one descriptor per image.
/// </summary>
internal sealed record Ktx2BasisLz(
  int EndpointCount,
  int SelectorCount,
  byte[] Endpoints,
  byte[] Selectors,
  byte[] Tables,
  byte[] Extended,
  Ktx2BasisLzImageDesc[] Images
) {

  private const int _HEADER_SIZE = 20;

  /// <summary>Parses the global data; <paramref name="imageCount"/> is the total of images over all levels.</summary>
  public static Ktx2BasisLz Parse(ReadOnlySpan<byte> sgd, int imageCount) {
    if (sgd.Length < _HEADER_SIZE)
      throw new InvalidDataException("KTX2 BasisLZ global data is shorter than its header.");

    var endpointCount = BinaryPrimitives.ReadUInt16LittleEndian(sgd);
    var selectorCount = BinaryPrimitives.ReadUInt16LittleEndian(sgd[2..]);
    var endpointsLength = BinaryPrimitives.ReadUInt32LittleEndian(sgd[4..]);
    var selectorsLength = BinaryPrimitives.ReadUInt32LittleEndian(sgd[8..]);
    var tablesLength = BinaryPrimitives.ReadUInt32LittleEndian(sgd[12..]);
    var extendedLength = BinaryPrimitives.ReadUInt32LittleEndian(sgd[16..]);

    var expected = _HEADER_SIZE + (long)imageCount * Ktx2BasisLzImageDesc.Size + endpointsLength + selectorsLength + tablesLength + extendedLength;
    if (expected != sgd.Length)
      throw new InvalidDataException($"KTX2 BasisLZ global data is {sgd.Length} bytes; its header and {imageCount} images call for {expected}.");
    if (endpointCount == 0 || selectorCount == 0 || endpointsLength == 0 || selectorsLength == 0 || tablesLength == 0)
      throw new InvalidDataException("KTX2 BasisLZ global data lacks codebooks or tables.");

    var images = new Ktx2BasisLzImageDesc[imageCount];
    var offset = _HEADER_SIZE;
    for (var i = 0; i < imageCount; ++i, offset += Ktx2BasisLzImageDesc.Size) {
      var d = sgd.Slice(offset, Ktx2BasisLzImageDesc.Size);
      images[i] = new Ktx2BasisLzImageDesc(
        BinaryPrimitives.ReadUInt32LittleEndian(d),
        BinaryPrimitives.ReadUInt32LittleEndian(d[4..]),
        BinaryPrimitives.ReadUInt32LittleEndian(d[8..]),
        BinaryPrimitives.ReadUInt32LittleEndian(d[12..]),
        BinaryPrimitives.ReadUInt32LittleEndian(d[16..]));
    }

    var endpoints = sgd.Slice(offset, (int)endpointsLength).ToArray();
    offset += (int)endpointsLength;
    var selectors = sgd.Slice(offset, (int)selectorsLength).ToArray();
    offset += (int)selectorsLength;
    var tables = sgd.Slice(offset, (int)tablesLength).ToArray();
    offset += (int)tablesLength;
    var extended = sgd.Slice(offset, (int)extendedLength).ToArray();
    return new Ktx2BasisLz(endpointCount, selectorCount, endpoints, selectors, tables, extended, images);
  }

  public byte[] ToBytes() {
    var result = new byte[_HEADER_SIZE + this.Images.Length * Ktx2BasisLzImageDesc.Size + this.Endpoints.Length + this.Selectors.Length + this.Tables.Length + this.Extended.Length];
    var span = result.AsSpan();
    BinaryPrimitives.WriteUInt16LittleEndian(span, (ushort)this.EndpointCount);
    BinaryPrimitives.WriteUInt16LittleEndian(span[2..], (ushort)this.SelectorCount);
    BinaryPrimitives.WriteUInt32LittleEndian(span[4..], (uint)this.Endpoints.Length);
    BinaryPrimitives.WriteUInt32LittleEndian(span[8..], (uint)this.Selectors.Length);
    BinaryPrimitives.WriteUInt32LittleEndian(span[12..], (uint)this.Tables.Length);
    BinaryPrimitives.WriteUInt32LittleEndian(span[16..], (uint)this.Extended.Length);
    var offset = _HEADER_SIZE;
    foreach (var image in this.Images) {
      BinaryPrimitives.WriteUInt32LittleEndian(span[offset..], image.Flags);
      BinaryPrimitives.WriteUInt32LittleEndian(span[(offset + 4)..], image.RgbOffset);
      BinaryPrimitives.WriteUInt32LittleEndian(span[(offset + 8)..], image.RgbLength);
      BinaryPrimitives.WriteUInt32LittleEndian(span[(offset + 12)..], image.AlphaOffset);
      BinaryPrimitives.WriteUInt32LittleEndian(span[(offset + 16)..], image.AlphaLength);
      offset += Ktx2BasisLzImageDesc.Size;
    }

    foreach (var part in (byte[][])[this.Endpoints, this.Selectors, this.Tables, this.Extended]) {
      part.CopyTo(span[offset..]);
      offset += part.Length;
    }

    return result;
  }

  /// <summary>
  /// Decodes the images of one level to RGBA32, in storage order. In a video (a file with KTXanimData, as
  /// basisu's KTX2 transcoder decides) P-frames take their unchanged blocks from the previous image of the
  /// same level, so the level is always decoded from its first image on.
  /// </summary>
  public byte[][] DecodeLevel(ReadOnlySpan<byte> levelData, int firstImage, int imageCount, int width, int height, bool hasAlpha, bool isVideo, int stopAfter = int.MaxValue) {
    var codec = BasisEtc1sCodec.Decode(this.Endpoints, this.EndpointCount, this.Selectors, this.SelectorCount, this.Tables);
    var blocksX = (width + 3) / 4;
    var blocksY = (height + 3) / 4;
    var colourState = isVideo ? new BasisEtc1sFrameState() : null;
    var alphaState = isVideo ? new BasisEtc1sFrameState() : null;
    var count = Math.Min(imageCount, stopAfter + 1);
    var result = new byte[count][];
    for (var i = 0; i < count; ++i) {
      var desc = this.Images[firstImage + i];
      var isPFrame = (desc.Flags & Ktx2BasisLzImageDesc.FlagPFrame) != 0;
      if (isPFrame && (!isVideo || i == 0))
        throw new InvalidDataException("KTX2 BasisLZ image is a P-frame without a video frame before it to copy from.");

      var padded = new byte[blocksX * 4 * blocksY * 4 * 4];
      codec.DecodeSlice(_Slice(levelData, desc.RgbOffset, desc.RgbLength, "colour"), blocksX, blocksY, padded, alphaSlice: false, colourState);
      if (hasAlpha) {
        if (desc.AlphaLength == 0)
          throw new InvalidDataException("KTX2 BasisLZ image lacks the alpha slice its descriptor calls for.");
        codec.DecodeSlice(_Slice(levelData, desc.AlphaOffset, desc.AlphaLength, "alpha"), blocksX, blocksY, padded, alphaSlice: true, alphaState);
      }

      result[i] = BasisPayload.Crop(padded, blocksX * 4, width, height);
    }

    return result;
  }

  private static ReadOnlySpan<byte> _Slice(ReadOnlySpan<byte> levelData, uint offset, uint length, string what) {
    if (length == 0 || offset + (long)length > levelData.Length)
      throw new InvalidDataException($"KTX2 BasisLZ {what} slice lies outside its level.");
    return levelData.Slice((int)offset, (int)length);
  }

  /// <summary>
  /// ETC1S-encodes images given level by level (each level's images in storage order) into level payloads and
  /// the global data. <paramref name="isVideo"/> lets later images of a level reuse blocks of the one before.
  /// </summary>
  public static (byte[][] Levels, Ktx2BasisLz GlobalData) Encode(IReadOnlyList<IReadOnlyList<(byte[] Rgba, int Width, int Height)>> levels, bool hasAlpha, bool isVideo) {
    var sources = new List<BasisEtc1sSliceSource>();
    foreach (var level in levels)
      foreach (var (rgba, width, height) in level) {
        sources.Add(new BasisEtc1sSliceSource(rgba, width, height, AlphaSlice: false));
        if (hasAlpha)
          sources.Add(new BasisEtc1sSliceSource(rgba, width, height, AlphaSlice: true));
      }

    var encoded = BasisEtc1sEncoder.Encode(sources, isVideo);
    var slices = encoded.Slices;
    var descs = new List<Ktx2BasisLzImageDesc>();
    var levelData = new byte[levels.Count][];
    var s = 0;
    for (var l = 0; l < levels.Count; ++l) {
      var buffer = new List<byte>();
      for (var i = 0; i < levels[l].Count; ++i) {
        var rgb = slices[s++];
        var rgbOffset = (uint)buffer.Count;
        buffer.AddRange(rgb);
        uint alphaOffset = 0, alphaLength = 0;
        if (hasAlpha) {
          var alpha = slices[s++];
          alphaOffset = (uint)buffer.Count;
          alphaLength = (uint)alpha.Length;
          buffer.AddRange(alpha);
        }

        var flags = isVideo && i > 0 ? Ktx2BasisLzImageDesc.FlagPFrame : 0;
        descs.Add(new Ktx2BasisLzImageDesc(flags, rgbOffset, (uint)rgb.Length, alphaOffset, alphaLength));
      }

      levelData[l] = buffer.ToArray();
    }

    var global = new Ktx2BasisLz(encoded.EndpointCount, encoded.SelectorCount, encoded.EndpointCodebook, encoded.SelectorCodebook, encoded.Tables, [], descs.ToArray());
    return (levelData, global);
  }
}
