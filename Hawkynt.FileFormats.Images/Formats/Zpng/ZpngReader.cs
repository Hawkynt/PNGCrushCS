using System;
using System.Buffers.Binary;
using System.IO;
using FileFormat.Codecs.Zstd;
using FileFormat.Core;

namespace FileFormat.Zpng;

/// <summary>Reads Zpng images.</summary>
public static class ZpngReader {

  /// <summary>The magic word, 0xFBF8, little-endian on disk.</summary>
  public const ushort Magic = 0xFBF8;

  /// <summary>Magic, width, height, channels, bytes per channel.</summary>
  public const int HeaderSize = 8;

  /// <summary>The most a Zstandard block can expand: a four-byte RLE block yields 128 KiB.</summary>
  /// <remarks>Lets a corrupt size be refused from the payload length before anything is allocated.</remarks>
  private const long _MAX_EXPANSION = 32768;

  public static ZpngFile FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    if (!file.Exists)
      throw new FileNotFoundException("Zpng file not found.", file.FullName);

    return FromSpan(File.ReadAllBytes(file.FullName));
  }

  public static ZpngFile FromStream(Stream stream) => FromSpan(StreamBytes.ReadAll(stream));

  public static ZpngFile FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return FromSpan(data);
  }

  private static (int Width, int Height, int Channels, int BytesPerChannel)? _Header(ReadOnlySpan<byte> data) {
    if (data.Length < HeaderSize || BinaryPrimitives.ReadUInt16LittleEndian(data) != Magic)
      return null;

    int width = BinaryPrimitives.ReadUInt16LittleEndian(data[2..]);
    int height = BinaryPrimitives.ReadUInt16LittleEndian(data[4..]);
    return (width, height, data[6], data[7]);
  }

  /// <summary>The two magic bytes are weak; a sane header and a Zstandard frame behind it must agree.</summary>
  public static bool? MatchesHeader(ReadOnlySpan<byte> header) {
    if (_Header(header) is not { } parsed)
      return false;

    if (parsed.Width == 0 || parsed.Height == 0 || parsed.Channels is < 1 or > 4 || parsed.BytesPerChannel is < 1 or > 2)
      return false;

    return header.Length >= HeaderSize + 4 && BinaryPrimitives.ReadUInt32LittleEndian(header[HeaderSize..]) == ZstdCodec.FrameMagic;
  }

  public static ImageInfo? ReadImageInfo(ReadOnlySpan<byte> header) {
    if (MatchesHeader(header) != true)
      return null;

    var parsed = _Header(header)!.Value;
    var mode = parsed.Channels switch { 1 => "Grayscale", 2 => "Grayscale+Alpha", 3 => "RGB", _ => "RGBA" };
    return new(parsed.Width, parsed.Height, parsed.Channels * parsed.BytesPerChannel * 8, mode, "Zstandard");
  }

  public static ZpngFile FromSpan(ReadOnlySpan<byte> data) {
    if (_Header(data) is not { } header)
      throw new InvalidDataException(data.Length < HeaderSize ? $"Data too small for a Zpng header ({data.Length} bytes)." : "Invalid Zpng magic.");

    var (width, height, channels, bytesPerChannel) = header;
    if (width == 0 || height == 0)
      throw new InvalidDataException($"Zpng image of {width}x{height} has no pixels.");

    // The format's own code would accept up to eight bytes a pixel in any split, but only these
    // say what the channels are.
    if (channels is < 1 or > 4)
      throw new InvalidDataException($"Zpng channel count {channels} is not grey, grey+alpha, RGB or RGBA.");
    if (bytesPerChannel is < 1 or > 2)
      throw new InvalidDataException($"Zpng sample size of {bytesPerChannel} bytes is not 8 or 16 bits.");

    var pixelBytes = channels * bytesPerChannel;
    var byteCount = (long)width * height * pixelBytes;
    var payload = data[HeaderSize..];
    if (byteCount > payload.Length * _MAX_EXPANSION || byteCount > Array.MaxLength)
      throw new InvalidDataException($"A {payload.Length}-byte Zstandard payload cannot hold a {width}x{height} image of {pixelBytes} bytes a pixel.");

    var packed = ZstdCodec.Decompress(payload, (int)byteCount);
    var pixels = new byte[byteCount];
    ZpngFilter.Unfilter(packed, pixels, width, height, pixelBytes);
    return new() { Width = width, Height = height, Channels = channels, BytesPerChannel = bytesPerChannel, PixelData = pixels };
  }
}
