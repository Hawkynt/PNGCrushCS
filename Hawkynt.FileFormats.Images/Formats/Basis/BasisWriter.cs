using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace FileFormat.Basis;

/// <summary>Writes Basis Universal (.basis) files, laid out as basisu's own <c>basisu_file::init</c> lays them out.</summary>
/// <remarks>
/// Header, key/value section, slice descriptors, then (ETC1S only) the endpoint codebook, the
/// selector codebook and the Huffman tables, then the slices in image order, each image's levels
/// largest first, an ETC1S alpha slice straight after its colour slice. Both CRC-16s are filled in.
/// UASTC LDR 4x4 and ETC1S are written; the HDR and supercompressed 2.x formats are refused by name.
/// </remarks>
public static class BasisWriter {

  public static byte[] ToBytes(BasisFile file) {
    if (file.Images is not { Count: > 0 })
      throw new ArgumentException("A Basis file needs at least one image.", nameof(file));

    var levels = new List<(int Image, int Level, BasisLevel Data)>();
    for (var i = 0; i < file.Images.Count; ++i) {
      var chain = file.Images[i].Levels;
      if (chain.Length == 0)
        throw new ArgumentException($"Basis image {i} has no levels.", nameof(file));
      for (var l = 0; l < chain.Length; ++l) {
        var level = chain[l];
        if (level.Rgba == null)
          throw new NotSupportedException("Writing HDR .basis files (UASTC HDR 4x4, ASTC HDR 6x6) is not supported: no HDR block encoder is implemented here.");
        if (level.Width is <= 0 or > 0xFFFF * 4 || level.Height is <= 0 or > 0xFFFF * 4 || level.Rgba.Length != level.Width * level.Height * 4)
          throw new ArgumentException($"Basis image {i} level {l} has an invalid size.", nameof(file));
        levels.Add((i, l, level));
      }
    }

    if (file.TextureType == BasisTextureType.CubemapArray && file.Images.Count % 6 != 0)
      throw new ArgumentException("A cubemap .basis file holds six faces per cube.", nameof(file));

    var isEtc1s = file.Format switch {
      BasisTextureFormat.Etc1s => true,
      BasisTextureFormat.UastcLdr4x4 => false,
      _ => throw new NotSupportedException($"Writing {file.Format} .basis files is not supported; UASTC LDR 4x4 and ETC1S are."),
    };

    var isVideo = file.TextureType == BasisTextureType.VideoFrames;
    // ETC1S stores alpha as a second slice; UASTC keeps it in the block and only flags the slice.
    var hasAlpha = levels.Any(static l => _HasAlpha(l.Data.Rgba!));

    // Slices, in file order.
    var descriptors = new List<(int Image, int Level, int Width, int Height, bool Alpha)>();
    foreach (var (image, level, data) in levels) {
      descriptors.Add((image, level, data.Width, data.Height, hasAlpha && !isEtc1s));
      if (hasAlpha && isEtc1s)
        descriptors.Add((image, level, data.Width, data.Height, true));
    }

    byte[][] sliceData;
    byte[] endpointCodebook = [], selectorCodebook = [], tables = [];
    int endpointCount = 0, selectorCount = 0;
    if (isEtc1s) {
      var sources = new List<BasisEtc1sSliceSource>();
      foreach (var (image, level, data) in levels) {
        sources.Add(new BasisEtc1sSliceSource(data.Rgba!, data.Width, data.Height, AlphaSlice: false));
        if (hasAlpha)
          sources.Add(new BasisEtc1sSliceSource(data.Rgba!, data.Width, data.Height, AlphaSlice: true));
      }

      var encoded = BasisEtc1sEncoder.Encode(sources, isVideo);
      endpointCodebook = encoded.EndpointCodebook;
      endpointCount = encoded.EndpointCount;
      selectorCodebook = encoded.SelectorCodebook;
      selectorCount = encoded.SelectorCount;
      tables = encoded.Tables;
      sliceData = encoded.Slices;
    } else
      sliceData = levels.Select(static l => BasisUastcEncoder.EncodeImage(l.Data.Rgba!, l.Data.Width, l.Data.Height)).ToArray();

    var keyValues = _KeyValueSection(file.KeyValues);

    var sliceTableOffset = BasisHeader.Size + keyValues.Length;
    var endpointOffset = sliceTableOffset + descriptors.Count * BasisSliceDescriptor.Size;
    var selectorOffset = endpointOffset + endpointCodebook.Length;
    var tablesOffset = selectorOffset + selectorCodebook.Length;
    var firstSliceOffset = tablesOffset + tables.Length;
    var total = (long)firstSliceOffset + sliceData.Sum(static s => (long)s.Length);
    if (total >= 0xFFFF0000L)
      throw new NotSupportedException("The .basis file would be larger than its 32-bit offsets can address.");

    var output = new byte[total];
    keyValues.CopyTo(output.AsSpan(BasisHeader.Size));
    endpointCodebook.CopyTo(output.AsSpan(endpointOffset));
    selectorCodebook.CopyTo(output.AsSpan(selectorOffset));
    tables.CopyTo(output.AsSpan(tablesOffset));

    var offset = firstSliceOffset;
    for (var i = 0; i < descriptors.Count; ++i) {
      var (image, level, width, height, alpha) = descriptors[i];
      var flags = (alpha ? BasisSliceDescriptor.FlagHasAlpha : 0)
                  | (isVideo && image == 0 ? BasisSliceDescriptor.FlagIsIFrame : 0);
      new BasisSliceDescriptor(image, level, flags, width, height, (width + 3) / 4, (height + 3) / 4,
        (uint)offset, (uint)sliceData[i].Length, BasisCrc16.Compute(sliceData[i]))
        .Write(output.AsSpan(sliceTableOffset + i * BasisSliceDescriptor.Size));
      sliceData[i].CopyTo(output.AsSpan(offset));
      offset += sliceData[i].Length;
    }

    var headerFlags = (isEtc1s ? BasisHeaderFlags.Etc1s : 0)
                      | (file.YFlipped ? BasisHeaderFlags.YFlipped : 0)
                      | (hasAlpha ? BasisHeaderFlags.HasAlphaSlices : 0)
                      | (file.Srgb ? BasisHeaderFlags.Srgb : 0);
    var dataSize = (uint)(total - BasisHeader.Size);
    var header = new BasisHeader(
      BasisHeader.SignatureValue, BasisHeader.SupportedVersion, BasisHeader.Size, 0,
      dataSize, BasisCrc16.Compute(output.AsSpan(BasisHeader.Size)),
      descriptors.Count, file.Images.Count,
      (int)file.Format, (int)headerFlags, (int)file.TextureType, Math.Clamp(file.MicrosecondsPerFrame, 0, 0xFFFFFF),
      0, file.UserData0, file.UserData1,
      endpointCount, isEtc1s ? (uint)endpointOffset : 0, endpointCodebook.Length,
      selectorCount, isEtc1s ? (uint)selectorOffset : 0, selectorCodebook.Length,
      isEtc1s ? (uint)tablesOffset : 0, (uint)tables.Length,
      (uint)sliceTableOffset,
      keyValues.Length > 0 ? (uint)BasisHeader.Size : 0, (uint)keyValues.Length);
    header.Write(output);
    BasisHeader.WritePacked(output, 6, 2, BasisCrc16.Compute(output.AsSpan(BasisHeader.CrcCoveredStart, BasisHeader.Size - BasisHeader.CrcCoveredStart)));
    return output;
  }

  private static bool _HasAlpha(byte[] rgba) {
    for (var i = 3; i < rgba.Length; i += 4)
      if (rgba[i] != 255)
        return true;
    return false;
  }

  /// <summary><c>basisu_file::create_key_value_data</c>.</summary>
  private static byte[] _KeyValueSection(IReadOnlyList<BasisKeyValue>? keyValues) {
    if (keyValues is not { Count: > 0 })
      return [];

    using var body = new MemoryStream();
    foreach (var (key, value) in keyValues) {
      var keyBytes = Encoding.UTF8.GetBytes(key);
      if (keyBytes.Length is 0 or > 255)
        throw new ArgumentException($"A .basis key must be 1 to 255 bytes long: \"{key}\".");
      body.WriteByte((byte)keyBytes.Length);
      Span<byte> size = stackalloc byte[4];
      BasisHeader.WritePacked(size, 0, 4, (uint)value.Length);
      body.Write(size);
      body.Write(keyBytes);
      body.Write(value);
    }

    var bytes = body.ToArray();
    var section = new byte[8 + bytes.Length];
    BasisHeader.WritePacked(section, 0, 2, 0x564B);
    BasisHeader.WritePacked(section, 2, 4, (uint)keyValues.Count);
    BasisHeader.WritePacked(section, 6, 2, BasisCrc16.Compute(bytes));
    bytes.CopyTo(section, 8);
    return section;
  }
}
