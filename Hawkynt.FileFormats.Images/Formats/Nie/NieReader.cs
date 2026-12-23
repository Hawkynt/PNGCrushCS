using System;
using System.IO;

namespace FileFormat.Nie;

/// <summary>Reads NIE (Wuffs Naive Image) files from bytes, streams, or file paths.</summary>
public static class NieReader {

  public static NieFile FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    if (!file.Exists)
      throw new FileNotFoundException("NIE file not found.", file.FullName);

    return FromBytes(File.ReadAllBytes(file.FullName));
  }

  public static NieFile FromStream(Stream stream) => FromBytes(StreamBytes.ReadAll(stream));

  public static NieFile FromSpan(ReadOnlySpan<byte> data) {
    if (data.Length < NieFile.HeaderSize)
      throw new InvalidDataException("Data too small for a valid NIE file.");

    if (!data[..4].SequenceEqual(NieFile.MagicBytes))
      throw new InvalidDataException("Invalid NIE magic bytes.");

    if (NieConfiguration.Parse(data[4..16]) is not { } header)
      throw new InvalidDataException($"Not a version-1 NIE configuration: {Convert.ToHexString(data[4..8])}.");

    var size = NieConfiguration.PayloadSize(header.Config, header.Width, header.Height, data.Length - NieFile.HeaderSize);
    return new() {
      Width = header.Width,
      Height = header.Height,
      PixelConfig = header.Config,
      PixelData = NieConfiguration.ReadPixels(data.Slice(NieFile.HeaderSize, size), header.Config, header.RgbaOrder),
    };
  }

  public static NieFile FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return FromSpan(data);
  }
}
