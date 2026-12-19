using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.IO.Hashing;
using FileFormat.Core;
using FileFormat.Png;

namespace FileFormat.Cgbi;

/// <summary>Reads Apple CgBI PNG files.</summary>
public static class CgbiReader {

  private static ReadOnlySpan<byte> _PngSignature => [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];

  /// <summary>The most raw deflate can expand: one 258-byte match per two bits plus block overhead.</summary>
  private const long _MAX_DEFLATE_RATIO = 1032;

  public static CgbiFile FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    if (!file.Exists)
      throw new FileNotFoundException("CgBI PNG not found.", file.FullName);

    return FromSpan(File.ReadAllBytes(file.FullName));
  }

  public static CgbiFile FromStream(Stream stream) => FromSpan(StreamBytes.ReadAll(stream));

  public static CgbiFile FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return FromSpan(data);
  }

  /// <summary>A PNG signature followed by a CgBI chunk as the very first chunk.</summary>
  public static bool IsCgbi(ReadOnlySpan<byte> header)
    => header.Length >= 16 && header.StartsWith(_PngSignature) && header.Slice(12, 4).SequenceEqual("CgBI"u8);

  public static ImageInfo? ReadImageInfo(ReadOnlySpan<byte> header) {
    if (!IsCgbi(header))
      return null;

    var flagsLength = BinaryPrimitives.ReadInt32BigEndian(header[8..]);
    var ihdr = 8 + 12 + (long)flagsLength;
    if (flagsLength < 0 || ihdr + 8 + 13 > header.Length || !header.Slice((int)ihdr + 4, 4).SequenceEqual("IHDR"u8))
      return null;

    var at = (int)ihdr + 8;
    var colorType = header[at + 9];
    return new(BinaryPrimitives.ReadInt32BigEndian(header[at..]), BinaryPrimitives.ReadInt32BigEndian(header[(at + 4)..]),
      header[at + 8] * (colorType == 6 ? 4 : 3), colorType == 6 ? "BGRA (premultiplied)" : "BGR", "Raw Deflate");
  }

  public static CgbiFile FromSpan(ReadOnlySpan<byte> data) {
    if (!IsCgbi(data))
      throw new InvalidDataException("Not a CgBI PNG: no CgBI chunk directly after the PNG signature.");

    byte[]? flags = null;
    byte[]? ihdr = null;
    var idat = new List<byte[]>();
    var chunks = new List<(PngChunk, bool)>();
    var offset = 8;
    var ended = false;
    while (!ended) {
      if (data.Length - offset < 12)
        throw new InvalidDataException("A CgBI PNG ends without its IEND chunk.");

      var length = BinaryPrimitives.ReadInt32BigEndian(data[offset..]);
      if (length < 0 || length > data.Length - offset - 12)
        throw new InvalidDataException("A CgBI PNG chunk runs past the end of the file.");

      var typeBytes = data.Slice(offset + 4, 4);
      var type = System.Text.Encoding.ASCII.GetString(typeBytes);
      var body = data.Slice(offset + 8, length);
      var critical = (typeBytes[0] & 0x20) == 0;
      var crcMatches = Crc32.HashToUInt32(data.Slice(offset + 4, length + 4)) == BinaryPrimitives.ReadUInt32BigEndian(data[(offset + 8 + length)..]);
      offset += length + 12;
      if (!crcMatches) {
        if (critical)
          throw new InvalidDataException($"CgBI PNG {type} chunk fails its CRC check.");
        continue;
      }

      switch (type) {
        case "CgBI":
          flags = flags == null ? body.ToArray() : throw new InvalidDataException("A CgBI PNG holds a second CgBI chunk.");
          break;
        case "IHDR":
          ihdr = ihdr == null && length == PngIhdr.StructSize ? body.ToArray() : throw new InvalidDataException("A CgBI PNG has a missing, repeated or malformed IHDR chunk.");
          break;
        case "IDAT":
          idat.Add(body.ToArray());
          break;
        case "IEND":
          ended = true;
          break;
        case "iDOT":
          // Apple's index of IDAT offsets for parallel decoding: stale once the image data is rewritten.
          break;
        default:
          if (critical)
            throw new InvalidDataException($"CgBI PNG critical chunk {type} is not supported.");
          chunks.Add((new PngChunk(type, body.ToArray()), idat.Count == 0));
          break;
      }

      if (ihdr == null && type != "CgBI")
        throw new InvalidDataException($"CgBI PNG {type} chunk appears before IHDR.");
    }

    var header = PngIhdr.ReadFrom(ihdr!);
    if (header.BitDepth != 8 || header.ColorType is not (2 or 6))
      throw new InvalidDataException($"CgBI PNG of colour type {header.ColorType} at {header.BitDepth} bits is not supported: only 8-bit BGR and BGRA are known.");
    if (header.Width <= 0 || header.Height <= 0 || header.CompressionMethod != 0 || header.FilterMethod != 0 || header.InterlaceMethod > 1)
      throw new InvalidDataException("CgBI PNG IHDR is invalid.");
    if (idat.Count == 0)
      throw new InvalidDataException("A CgBI PNG has no IDAT chunk.");

    var bytesPerPixel = header.ColorType == 6 ? 4 : 3;
    var filtered = _FilteredSize(header.Width, header.Height, bytesPerPixel, header.InterlaceMethod == 1);
    var compressed = new MemoryStream();
    foreach (var part in idat)
      compressed.Write(part);
    if (filtered > Array.MaxLength || filtered > compressed.Length * _MAX_DEFLATE_RATIO)
      throw new InvalidDataException($"{compressed.Length} bytes of image data cannot hold a {header.Width}x{header.Height} picture.");

    var raw = new byte[filtered];
    compressed.Position = 0;
    using (var inflater = new DeflateStream(compressed, CompressionMode.Decompress)) {
      var read = 0;
      try {
        int n;
        while (read < raw.Length && (n = inflater.Read(raw, read, raw.Length - read)) > 0)
          read += n;
      } catch (InvalidDataException exception) {
        throw new InvalidDataException("CgBI PNG image data is not a valid raw deflate stream.", exception);
      }

      if (read != raw.Length)
        throw new InvalidDataException($"CgBI PNG image data inflates to {read} bytes where {raw.Length} were expected.");
    }

    // Rebuild an ordinary PNG of the same picture and let the PNG reader unfilter and de-interlace it.
    var png = new MemoryStream();
    png.Write(_PngSignature);
    PngWriter.WriteChunk(png, "IHDR", ihdr!);
    var zlib = new MemoryStream();
    using (var deflater = new ZLibStream(zlib, CompressionLevel.NoCompression, leaveOpen: true))
      deflater.Write(raw);
    PngWriter.WriteChunk(png, "IDAT", zlib.ToArray());
    PngWriter.WriteChunk(png, "IEND", []);
    var decoded = PngReader.FromSpan(png.ToArray());

    var pixels = new byte[(long)header.Width * header.Height * bytesPerPixel];
    var stride = header.Width * bytesPerPixel;
    for (var y = 0; y < header.Height; ++y)
      decoded.PixelData![y].AsSpan(0, stride).CopyTo(pixels.AsSpan(y * stride));

    return new() {
      Width = header.Width, Height = header.Height, ColorType = (PngColorType)header.ColorType,
      Flags = flags!, PixelData = pixels, Chunks = chunks,
    };
  }

  /// <summary>The filtered scanline bytes; <see cref="long.MaxValue"/> when that does not fit a long.</summary>
  private static long _FilteredSize(int width, int height, int bytesPerPixel, bool interlaced) {
    // Up to 2^31 rows of 1 + 2^31 · 4 bytes overflows a long; no array could hold it anyway.
    if ((double)height * (1 + (double)width * bytesPerPixel) > Array.MaxLength)
      return long.MaxValue;
    if (!interlaced)
      return (long)height * (1 + (long)width * bytesPerPixel);

    long total = 0;
    for (var pass = 0; pass < 7; ++pass) {
      var (w, h) = Adam7.GetPassDimensions(pass, width, height);
      if (w > 0 && h > 0)
        total += (long)h * (1 + (long)w * bytesPerPixel);
    }

    return total;
  }
}
