using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace FileFormat.Basis;

/// <summary>Reads Basis Universal (.basis) files.</summary>
/// <remarks>
/// The checks follow upstream's <c>basisu_transcoder::validate_header</c>,
/// <c>validate_file_checksums</c> (both CRC-16s are verified, the data one over the whole payload)
/// and <c>get_key_values</c>, so a file the reference transcoder would reject is rejected here too,
/// with the reason in the message.
/// </remarks>
public static class BasisReader {

  public static BasisFile FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    if (!file.Exists)
      throw new FileNotFoundException("Basis file not found.", file.FullName);

    return FromBytes(File.ReadAllBytes(file.FullName));
  }

  public static BasisFile FromStream(Stream stream) {
    ArgumentNullException.ThrowIfNull(stream);
    using var buffer = new MemoryStream();
    stream.CopyTo(buffer);
    return FromBytes(buffer.ToArray());
  }

  public static BasisFile FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return FromSpan(data);
  }

  /// <summary>Whether the bytes start like a .basis header: the "sB" signature, version 0x13 and a 77-byte header.</summary>
  public static bool HasSignature(ReadOnlySpan<byte> data)
    => data.Length >= 6 && data[0] == 0x73 && data[1] == 0x42
       && BasisHeader.ReadPacked(data, 4, 2) == BasisHeader.Size;

  /// <summary>Reads and checks the header and slice table, without decoding any pixels.</summary>
  internal static (BasisHeader Header, BasisSliceDescriptor[] Slices) ReadStructure(ReadOnlySpan<byte> data, bool verifyDataCrc) {
    if (data.Length <= BasisHeader.Size)
      throw new InvalidDataException("Data too small for a Basis Universal file.");

    var header = BasisHeader.Read(data);
    if (header.Signature != BasisHeader.SignatureValue)
      throw new InvalidDataException("Not a Basis Universal file: the \"sB\" signature is missing.");
    if (header.HeaderSize != BasisHeader.Size)
      throw new InvalidDataException($"Basis header size is {header.HeaderSize}, not {BasisHeader.Size}.");
    if (header.Version != BasisHeader.SupportedVersion)
      throw new NotSupportedException($"Basis file version 0x{header.Version:X} is not supported; only version 0x{BasisHeader.SupportedVersion:X} (basisu 1.16 and later) is.");
    if (BasisHeader.Size + (long)header.DataSize > data.Length)
      throw new InvalidDataException($"Basis file is truncated: the header announces {BasisHeader.Size + (long)header.DataSize} bytes, {data.Length} are present.");
    if (BasisCrc16.Compute(data[BasisHeader.CrcCoveredStart..BasisHeader.Size]) != header.HeaderCrc16)
      throw new InvalidDataException("Basis header CRC-16 does not match: the header is corrupt.");
    if (verifyDataCrc && BasisCrc16.Compute(data.Slice(BasisHeader.Size, (int)header.DataSize)) != header.DataCrc16)
      throw new InvalidDataException("Basis data CRC-16 does not match: the file is corrupt.");
    if (header.TotalImages == 0 || header.TotalSlices == 0)
      throw new InvalidDataException("Basis file has no images or no slices.");
    if (header.TotalImages > header.TotalSlices)
      throw new InvalidDataException("Basis file announces more images than slices.");

    var format = (BasisTextureFormat)header.TextureFormat;
    var isEtc1s = format == BasisTextureFormat.Etc1s;
    if (isEtc1s != ((header.Flags & (int)BasisHeaderFlags.Etc1s) != 0))
      throw new InvalidDataException("Basis header's ETC1S flag disagrees with its texture format.");
    if (isEtc1s && (header.Flags & (int)BasisHeaderFlags.HasAlphaSlices) != 0 && (header.TotalSlices & 1) != 0)
      throw new InvalidDataException("Basis ETC1S file with alpha slices has an odd number of slices.");
    if (header.TextureType > (int)BasisTextureType.Volume)
      throw new InvalidDataException($"Basis texture type {header.TextureType} is not defined.");

    var sliceTableEnd = header.SliceDescriptorsOffset + (long)BasisSliceDescriptor.Size * header.TotalSlices;
    if (header.SliceDescriptorsOffset >= data.Length || sliceTableEnd > data.Length)
      throw new InvalidDataException("Basis slice descriptor table lies outside the file.");

    var (bw, bh) = BasisPayload.BlockSize(format);
    var slices = new BasisSliceDescriptor[header.TotalSlices];
    var totalPixels = 0L;
    for (var i = 0; i < slices.Length; ++i) {
      var slice = BasisSliceDescriptor.Read(data[(int)(header.SliceDescriptorsOffset + i * BasisSliceDescriptor.Size)..]);
      if (slice.ImageIndex >= header.TotalImages)
        throw new InvalidDataException($"Basis slice {i} names image {slice.ImageIndex} of {header.TotalImages}.");
      if (slice.OriginalWidth == 0 || slice.OriginalHeight == 0)
        throw new InvalidDataException($"Basis slice {i} is empty.");
      if (slice.BlocksX != (slice.OriginalWidth + bw - 1) / bw || slice.BlocksY != (slice.OriginalHeight + bh - 1) / bh)
        throw new InvalidDataException($"Basis slice {i} block count {slice.BlocksX}x{slice.BlocksY} disagrees with its {slice.OriginalWidth}x{slice.OriginalHeight} size.");
      if (slice.FileOffset + (long)slice.FileSize > data.Length || slice.FileSize == 0)
        throw new InvalidDataException($"Basis slice {i} data lies outside the file.");

      totalPixels += (long)slice.BlocksX * bw * slice.BlocksY * bh;
      if (totalPixels > BasisPayload.MaxTotalPixels)
        throw new InvalidDataException($"Basis file decodes to more than {BasisPayload.MaxTotalPixels} pixels; refusing to allocate that much.");
      slices[i] = slice;
    }

    return (header, slices);
  }

  public static BasisFile FromSpan(ReadOnlySpan<byte> data) {
    var (header, slices) = ReadStructure(data, verifyDataCrc: true);
    var format = (BasisTextureFormat)header.TextureFormat;
    BasisPayload.EnsureSupported(format);

    var flags = (BasisHeaderFlags)header.Flags;
    var srgb = (flags & BasisHeaderFlags.Srgb) != 0;
    var textureType = (BasisTextureType)header.TextureType;
    var keyValues = _ReadKeyValues(data, header);

    // Images in index order, each with its levels in order; an ETC1S alpha slice follows its colour slice.
    var levels = new Dictionary<(int Image, int Level), BasisLevel>();
    if (format == BasisTextureFormat.Etc1s)
      _DecodeEtc1s(data, header, slices, textureType == BasisTextureType.VideoFrames, levels);
    else
      foreach (var slice in slices) {
        if (!levels.TryAdd((slice.ImageIndex, slice.LevelIndex), BasisPayload.DecodeRawBlocks(format, data.Slice((int)slice.FileOffset, (int)slice.FileSize), slice.OriginalWidth, slice.OriginalHeight, srgb)))
          throw new InvalidDataException($"Basis file holds image {slice.ImageIndex} level {slice.LevelIndex} twice.");
      }

    var images = new BasisImage[header.TotalImages];
    for (var i = 0; i < images.Length; ++i) {
      var chain = new List<BasisLevel>();
      for (var level = 0; levels.TryGetValue((i, level), out var decoded); ++level)
        chain.Add(decoded);
      if (chain.Count == 0)
        throw new InvalidDataException($"Basis image {i} has no level 0 slice.");
      images[i] = new BasisImage { Levels = [.. chain] };
    }

    if (levels.Count != images.Sum(static image => image.Levels.Length))
      throw new InvalidDataException("Basis file has a mip level whose predecessor is missing.");

    return new BasisFile {
      Format = format,
      TextureType = textureType,
      Srgb = srgb,
      YFlipped = (flags & BasisHeaderFlags.YFlipped) != 0,
      MicrosecondsPerFrame = header.MicrosecondsPerFrame,
      UserData0 = header.UserData0,
      UserData1 = header.UserData1,
      Images = images,
      KeyValues = keyValues,
    };
  }

  private static void _DecodeEtc1s(ReadOnlySpan<byte> data, BasisHeader header, BasisSliceDescriptor[] slices, bool isVideo, Dictionary<(int, int), BasisLevel> levels) {
    if ((header.Flags & (int)BasisHeaderFlags.UsesGlobalCodebook) != 0)
      throw new NotSupportedException("This ETC1S .basis file takes its codebooks from another file (global codebook flag), which is not available.");

    var codec = BasisEtc1sCodec.Decode(
      _Section(data, header.EndpointCodebookOffset, (uint)header.EndpointCodebookSize, "endpoint codebook"), header.TotalEndpoints,
      _Section(data, header.SelectorCodebookOffset, (uint)header.SelectorCodebookSize, "selector codebook"), header.TotalSelectors,
      _Section(data, header.TablesOffset, header.TablesSize, "Huffman tables"));

    var hasAlpha = (header.Flags & (int)BasisHeaderFlags.HasAlphaSlices) != 0;
    var step = hasAlpha ? 2 : 1;
    var videoStates = new Dictionary<(int Level, bool Alpha), BasisEtc1sFrameState>();

    for (var i = 0; i < slices.Length; i += step) {
      var colour = slices[i];
      if (colour.IsAlpha)
        throw new InvalidDataException($"Basis slice {i} should hold colour but is marked as alpha.");

      var paddedWidth = colour.BlocksX * 4;
      var padded = new byte[paddedWidth * colour.BlocksY * 4 * 4];
      codec.DecodeSlice(data.Slice((int)colour.FileOffset, (int)colour.FileSize), colour.BlocksX, colour.BlocksY, padded, alphaSlice: false,
        isVideo ? _State(videoStates, colour.LevelIndex, false) : null);

      if (hasAlpha) {
        var alpha = slices[i + 1];
        if (!alpha.IsAlpha || alpha.ImageIndex != colour.ImageIndex || alpha.LevelIndex != colour.LevelIndex || alpha.BlocksX != colour.BlocksX || alpha.BlocksY != colour.BlocksY)
          throw new InvalidDataException($"Basis slice {i + 1} is not the alpha slice of slice {i}.");
        codec.DecodeSlice(data.Slice((int)alpha.FileOffset, (int)alpha.FileSize), alpha.BlocksX, alpha.BlocksY, padded, alphaSlice: true,
          isVideo ? _State(videoStates, alpha.LevelIndex, true) : null);
      }

      var level = new BasisLevel {
        Width = colour.OriginalWidth,
        Height = colour.OriginalHeight,
        Rgba = BasisPayload.Crop(padded, paddedWidth, colour.OriginalWidth, colour.OriginalHeight),
      };
      if (!levels.TryAdd((colour.ImageIndex, colour.LevelIndex), level))
        throw new InvalidDataException($"Basis file holds image {colour.ImageIndex} level {colour.LevelIndex} twice.");
    }
  }

  private static BasisEtc1sFrameState _State(Dictionary<(int, bool), BasisEtc1sFrameState> states, int level, bool alpha) {
    if (!states.TryGetValue((level, alpha), out var state))
      states[(level, alpha)] = state = new BasisEtc1sFrameState();
    return state;
  }

  private static ReadOnlySpan<byte> _Section(ReadOnlySpan<byte> data, uint offset, uint size, string what) {
    if (size == 0 || offset + (long)size > data.Length)
      throw new InvalidDataException($"Basis {what} lies outside the file.");
    return data.Slice((int)offset, (int)size);
  }

  /// <summary>The extended section: a signature, a count, a CRC-16, then per entry a key length byte, a 32-bit value length, key and value.</summary>
  private static BasisKeyValue[] _ReadKeyValues(ReadOnlySpan<byte> data, BasisHeader header) {
    if (header.ExtendedSize == 0)
      return [];
    if (header.ExtendedSize < 8 || header.ExtendedOffset + (long)header.ExtendedSize > data.Length)
      throw new InvalidDataException("Basis key/value section lies outside the file.");

    var section = data.Slice((int)header.ExtendedOffset, (int)header.ExtendedSize);
    if (BasisHeader.ReadPacked(section, 0, 2) != 0x564B)
      throw new InvalidDataException("Basis key/value section signature is wrong.");

    var count = (uint)BasisHeader.ReadPacked(section, 2, 4);
    var body = section[8..];
    if (BasisCrc16.Compute(body) != BasisHeader.ReadPacked(section, 6, 2))
      throw new InvalidDataException("Basis key/value section CRC-16 does not match.");
    if (count > (uint)body.Length / 6)
      throw new InvalidDataException("Basis key/value section announces more entries than it can hold.");

    var result = new BasisKeyValue[count];
    var offset = 0;
    for (var i = 0; i < count; ++i) {
      if (offset + 5 > body.Length)
        throw new InvalidDataException("Basis key/value section is truncated.");
      var keySize = body[offset];
      var valueSize = (uint)BasisHeader.ReadPacked(body, offset + 1, 4);
      offset += 5;
      if (keySize == 0 || offset + keySize + (long)valueSize > body.Length)
        throw new InvalidDataException("Basis key/value entry is corrupt.");
      var key = Encoding.UTF8.GetString(body.Slice(offset, keySize));
      offset += keySize;
      result[i] = new BasisKeyValue(key, body.Slice(offset, (int)valueSize).ToArray());
      offset += (int)valueSize;
    }

    return result;
  }
}
