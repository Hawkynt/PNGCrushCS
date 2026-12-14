using System;
using System.Buffers.Binary;
using System.IO;

namespace FileFormat.Sgi;

/// <summary>Reads SGI image files from bytes, streams, or file paths.</summary>
public static class SgiReader {

  public static SgiFile FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    if (!file.Exists)
      throw new FileNotFoundException("SGI file not found.", file.FullName);

    return FromBytes(File.ReadAllBytes(file.FullName));
  }

  public static SgiFile FromStream(Stream stream) => FromBytes(StreamBytes.ReadAll(stream));

  public static SgiFile FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return FromSpan(data);
  }

  public static SgiFile FromSpan(ReadOnlySpan<byte> data) {
    if (data.Length < SgiHeader.StructSize)
      throw new InvalidDataException("Data too small for a valid SGI file.");

    var header = SgiHeader.ReadFrom(data);
    if (header.Magic != 0x01DA)
      throw new InvalidDataException("Invalid SGI magic number.");

    var width = header.XSize;
    var height = header.YSize;
    var channels = header.ZSize;
    var bytesPerChannel = header.BytesPerChannel;
    var compression = (SgiCompression)header.Compression;
    var colorMode = (SgiColorMode)header.Colormap;

    // Dimension 1 means single scanline (height=1, channels=1)
    if (header.Dimension == 1) {
      height = 1;
      channels = 1;
    } else if (header.Dimension == 2)
      channels = 1;

    var scanlineSize = width * bytesPerChannel;
    var totalPixelBytes = scanlineSize * height * channels;

    // Stored samples are one byte each, and a run of RLE writes at most 127 of them from two, so a
    // header stating more than that of the file states a size it does not have; believing it
    // allocated half a gigabyte for a few hundred bytes.
    var stated = (long)width * bytesPerChannel * height * channels;
    var room = (compression == SgiCompression.Rle ? 128L : 2L) * data.Length + (1 << 20);
    if (width <= 0 || height <= 0 || channels <= 0 || bytesPerChannel <= 0 || stated > room)
      throw new InvalidDataException($"The SGI picture states {width} x {height} x {channels}, more than its {data.Length} bytes can hold.");

    byte[] pixelData;
    var dataArray = data.ToArray();
    if (compression == SgiCompression.Rle) {
      pixelData = _ReadRleData(dataArray, width, height, channels, bytesPerChannel);
    } else {
      pixelData = new byte[totalPixelBytes];
      var srcOffset = SgiHeader.StructSize;
      var available = Math.Min(totalPixelBytes, data.Length - srcOffset);
      if (available > 0)
        data.Slice(srcOffset, available).CopyTo(pixelData.AsSpan(0));
    }

    return new SgiFile {
      Width = width,
      Height = height,
      Channels = channels,
      BytesPerChannel = bytesPerChannel,
      Compression = compression,
      ColorMode = colorMode,
      ImageName = header.ImageName,
      PixelData = pixelData
    };
  }

  private static byte[] _ReadRleData(byte[] data, int width, int height, int channels, int bytesPerChannel) {
    var tableEntries = height * channels;
    var scanlineSize = width * bytesPerChannel;
    var totalPixelBytes = scanlineSize * height * channels;
    var pixelData = new byte[totalPixelBytes];

    // Read offset and length tables (big-endian int32)
    var tableOffset = SgiHeader.StructSize;
    var offsets = new int[tableEntries];
    var lengths = new int[tableEntries];

    for (var i = 0; i < tableEntries; ++i)
      offsets[i] = BinaryPrimitives.ReadInt32BigEndian(data.AsSpan(tableOffset + i * 4));

    var lengthTableOffset = tableOffset + tableEntries * 4;
    for (var i = 0; i < tableEntries; ++i)
      lengths[i] = BinaryPrimitives.ReadInt32BigEndian(data.AsSpan(lengthTableOffset + i * 4));

    // Decompress each scanline per channel
    for (var channel = 0; channel < channels; ++channel)
      for (var row = 0; row < height; ++row) {
        var tableIdx = channel * height + row;
        var decompressed = SgiRleCompressor.Decompress(data, offsets[tableIdx], lengths[tableIdx], scanlineSize);
        var destOffset = (channel * height + row) * scanlineSize;
        decompressed.AsSpan(0, scanlineSize).CopyTo(pixelData.AsSpan(destOffset));
      }

    return pixelData;
  }
}
