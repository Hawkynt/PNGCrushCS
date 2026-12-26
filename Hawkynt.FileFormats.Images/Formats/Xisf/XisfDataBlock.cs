using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Xml.Linq;
using FileFormat.Codecs.Zstd;
using FileFormat.Core;

namespace FileFormat.Xisf;

/// <summary>Locates, verifies, decompresses and encodes XISF data blocks (XISF 1.0 section 10).</summary>
internal static class XisfDataBlock {

  /// <summary>The largest data block this reader will materialise.</summary>
  internal const int MaximumBlockLength = 0x7FFF_FFC7;

  // Worst-case expansion of each codec: deflate cannot exceed about 1032:1, an LZ4 block 255:1 (one
  // 0xFF length byte per 255 match bytes), and a Zstandard RLE block turns 4 bytes into 128 KiB.
  private const long _ZLIB_RATIO = 1032;
  private const long _LZ4_RATIO = 255;
  private const long _ZSTD_RATIO = 32768;

  /// <summary>Reads the data block an element serialises, already decompressed, unshuffled and verified.</summary>
  /// <param name="element">The element with the <c>location</c> attribute.</param>
  /// <param name="file">The whole monolithic file, for attachments.</param>
  /// <param name="expectedLength">The decoded length the element's other attributes require, or -1 when they do not fix one.</param>
  /// <param name="codec">The compression codec name, without parameters, or <see langword="null"/>.</param>
  public static byte[] Read(XElement element, ReadOnlySpan<byte> file, long expectedLength, out string? codec) {
    var location = (string?)element.Attribute("location") ?? throw new InvalidDataException($"XISF <{element.Name.LocalName}> has no location attribute.");

    // For embedded blocks, compression and checksum live on the child Data element.
    var holder = element;
    ReadOnlySpan<byte> stored;
    byte[]? decodedText = null;
    if (location.StartsWith("attachment:", StringComparison.Ordinal)) {
      var parts = location.Split(':');
      if (parts.Length != 3 || !long.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var position) || !long.TryParse(parts[2], NumberStyles.None, CultureInfo.InvariantCulture, out var size))
        throw new InvalidDataException($"XISF attachment location '{location}' is malformed.");
      if (position < 16 || size > file.Length || position > file.Length - size)
        throw new InvalidDataException($"XISF attachment {position}+{size} lies outside the {file.Length}-byte file.");
      stored = file.Slice((int)position, (int)size);
    } else if (location.StartsWith("inline:", StringComparison.Ordinal)) {
      decodedText = _DecodeText(location["inline:".Length..], element.Value);
      stored = decodedText;
    } else if (location == "embedded") {
      XElement? data = null;
      foreach (var child in element.Elements())
        if (child.Name.LocalName == "Data") {
          data = child;
          break;
        }

      if (data == null)
        throw new InvalidDataException($"XISF embedded <{element.Name.LocalName}> has no Data child.");
      holder = data;
      decodedText = _DecodeText((string?)data.Attribute("encoding") ?? throw new InvalidDataException("XISF embedded Data element has no encoding."), data.Value);
      stored = decodedText;
    } else if (location.StartsWith("url(", StringComparison.Ordinal) || location.StartsWith("path(", StringComparison.Ordinal))
      throw new NotSupportedException($"XISF external data block '{location}' (distributed XISF unit) is not read: only monolithic files are.");
    else
      throw new InvalidDataException($"XISF data block location '{location}' is unknown.");

    if ((string?)holder.Attribute("checksum") is { } checksum)
      _Verify(checksum, stored);

    var compression = (string?)holder.Attribute("compression");
    if (compression == null) {
      codec = null;
      if (expectedLength >= 0 && stored.Length != expectedLength)
        throw new InvalidDataException($"XISF data block holds {stored.Length} bytes where {expectedLength} are required.");
      return decodedText ?? stored.ToArray();
    }

    return _Decompress(compression, (string?)holder.Attribute("subblocks"), stored, expectedLength, out codec);
  }

  private static byte[] _DecodeText(string encoding, string text) {
    switch (encoding) {
      case "base64": {
        var compact = _StripWhiteSpace(text);
        try {
          return Convert.FromBase64String(compact);
        } catch (FormatException exception) {
          throw new InvalidDataException("XISF Base64 data block is malformed.", exception);
        }
      }
      case "hex":
      case "base16": {
        var compact = _StripWhiteSpace(text);
        if (compact.Length % 2 != 0)
          throw new InvalidDataException("XISF hexadecimal data block has an odd digit count.");
        try {
          return Convert.FromHexString(compact);
        } catch (FormatException exception) {
          throw new InvalidDataException("XISF hexadecimal data block is malformed.", exception);
        }
      }
      default:
        throw new NotSupportedException($"XISF data block encoding '{encoding}' is not one of base64 or hex.");
    }
  }

  private static string _StripWhiteSpace(string text) {
    var buffer = new char[text.Length];
    var count = 0;
    foreach (var c in text)
      if (!char.IsWhiteSpace(c))
        buffer[count++] = c;
    return new(buffer, 0, count);
  }

  private static void _Verify(string checksum, ReadOnlySpan<byte> stored) {
    var colon = checksum.IndexOf(':');
    if (colon < 0)
      throw new InvalidDataException($"XISF checksum '{checksum}' has no algorithm prefix.");

    var algorithm = checksum[..colon].ToLowerInvariant();
    var expected = checksum[(colon + 1)..].Trim();
    var actual = algorithm switch {
      "sha1" or "sha-1" => SHA1.HashData(stored),
      "sha256" or "sha-256" => SHA256.HashData(stored),
      "sha512" or "sha-512" => SHA512.HashData(stored),
      "sha3-256" when SHA3_256.IsSupported => SHA3_256.HashData(stored),
      "sha3-512" when SHA3_512.IsSupported => SHA3_512.HashData(stored),
      "sha3-256" or "sha3-512" => throw new NotSupportedException($"XISF checksum algorithm {algorithm} is not available on this platform."),
      _ => throw new NotSupportedException($"XISF checksum algorithm '{algorithm}' is unknown."),
    };

    if (!string.Equals(Convert.ToHexString(actual), expected, StringComparison.OrdinalIgnoreCase))
      throw new InvalidDataException($"XISF data block fails its {algorithm} checksum.");
  }

  private static byte[] _Decompress(string compression, string? subblocks, ReadOnlySpan<byte> stored, long expectedLength, out string codec) {
    var parts = compression.Split(':');
    codec = parts[0];
    var shuffled = codec.EndsWith("+sh", StringComparison.Ordinal);
    var baseCodec = shuffled ? codec[..^3] : codec;
    if (parts.Length != (shuffled ? 3 : 2) || !long.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var uncompressedLength))
      throw new InvalidDataException($"XISF compression attribute '{compression}' is malformed.");

    var itemSize = 1;
    if (shuffled && (!int.TryParse(parts[2], NumberStyles.None, CultureInfo.InvariantCulture, out itemSize) || itemSize < 1))
      throw new InvalidDataException($"XISF compression attribute '{compression}' has an invalid item size.");

    var ratio = baseCodec switch {
      "zlib" => _ZLIB_RATIO,
      "lz4" or "lz4hc" => _LZ4_RATIO,
      "zstd" => _ZSTD_RATIO,
      _ => throw new NotSupportedException($"XISF compression codec '{baseCodec}' is not supported."),
    };

    if (expectedLength >= 0 && uncompressedLength != expectedLength)
      throw new InvalidDataException($"XISF compressed block declares {uncompressedLength} bytes where {expectedLength} are required.");
    if (uncompressedLength > MaximumBlockLength)
      throw new InvalidDataException($"XISF data block of {uncompressedLength} bytes is too large.");

    var blocks = _Subblocks(subblocks, stored.Length, uncompressedLength);
    long compressedTotal = 0, uncompressedTotal = 0;
    foreach (var (c, u) in blocks) {
      if (c < u && u > c * ratio + 64)
        throw new InvalidDataException($"XISF {baseCodec} subblock cannot expand {c} bytes to {u}.");
      compressedTotal += c;
      uncompressedTotal += u;
    }

    if (compressedTotal != stored.Length || uncompressedTotal != uncompressedLength)
      throw new InvalidDataException("XISF subblock lengths do not add up to the data block.");

    var output = new byte[uncompressedLength];
    var source = 0;
    var target = 0;
    foreach (var (c, u) in blocks) {
      var input = stored.Slice(source, (int)c);
      var destination = output.AsSpan(target, (int)u);
      if (c == u && !_TryDecode(baseCodec, input, destination))
        input.CopyTo(destination);
      else if (c != u)
        _Decode(baseCodec, input, destination);

      source += (int)c;
      target += (int)u;
    }

    if (shuffled && itemSize > 1)
      output = Unshuffle(output, itemSize);

    return output;
  }

  private static List<(long Compressed, long Uncompressed)> _Subblocks(string? subblocks, int storedLength, long uncompressedLength) {
    var result = new List<(long, long)>();
    if (subblocks == null) {
      result.Add((storedLength, uncompressedLength));
      return result;
    }

    foreach (var pair in subblocks.Split(':', StringSplitOptions.RemoveEmptyEntries)) {
      var comma = pair.Split(',');
      if (comma.Length != 2
          || !long.TryParse(comma[0], NumberStyles.None, CultureInfo.InvariantCulture, out var c)
          || !long.TryParse(comma[1], NumberStyles.None, CultureInfo.InvariantCulture, out var u))
        throw new InvalidDataException($"XISF subblocks attribute '{subblocks}' is malformed.");
      if (c > storedLength || u > uncompressedLength)
        throw new InvalidDataException($"XISF subblock {c},{u} exceeds its data block.");
      result.Add((c, u));
      if (result.Count > storedLength + 1)
        throw new InvalidDataException("XISF subblocks attribute lists more subblocks than the block has bytes.");
    }

    return result;
  }

  /// <summary>Equal compressed and uncompressed lengths: decompress if that works exactly, otherwise copy (spec revision 2).</summary>
  private static bool _TryDecode(string codec, ReadOnlySpan<byte> input, Span<byte> destination) {
    try {
      _Decode(codec, input, destination);
      return true;
    } catch (InvalidDataException) {
      return false;
    }
  }

  private static void _Decode(string codec, ReadOnlySpan<byte> input, Span<byte> destination) {
    switch (codec) {
      case "zlib": {
        using var stream = new ZLibStream(new MemoryStream(input.ToArray(), false), CompressionMode.Decompress);
        var total = 0;
        try {
          while (total < destination.Length) {
            var read = stream.Read(destination[total..]);
            if (read == 0)
              break;
            total += read;
          }

          if (total != destination.Length || stream.ReadByte() >= 0)
            throw new InvalidDataException($"XISF zlib subblock does not inflate to exactly {destination.Length} bytes.");
        } catch (InvalidDataException) {
          throw;
        } catch (Exception exception) when (exception is IOException or InvalidOperationException) {
          throw new InvalidDataException("XISF zlib subblock is damaged.", exception);
        }

        break;
      }
      case "lz4":
      case "lz4hc":
        Lz4Block.Unpack(input, destination.Length).CopyTo(destination);
        break;
      case "zstd":
        ZstdCodec.Decompress(input, destination.Length).CopyTo(destination);
        break;
      default:
        throw new NotSupportedException($"XISF compression codec '{codec}' is not supported.");
    }
  }

  /// <summary>The byte-shuffling transform of XISF 1.0 section 10.6.3; trailing bytes of an incomplete item stay in place.</summary>
  public static byte[] Shuffle(ReadOnlySpan<byte> input, int itemSize) {
    var output = new byte[input.Length];
    var items = input.Length / itemSize;
    var s = 0;
    for (var j = 0; j < itemSize; ++j)
      for (var i = 0; i < items; ++i)
        output[s++] = input[i * itemSize + j];
    input[(items * itemSize)..].CopyTo(output.AsSpan(s));
    return output;
  }

  /// <summary>The reverse of <see cref="Shuffle"/>.</summary>
  public static byte[] Unshuffle(ReadOnlySpan<byte> input, int itemSize) {
    var output = new byte[input.Length];
    var items = input.Length / itemSize;
    var s = 0;
    for (var j = 0; j < itemSize; ++j)
      for (var i = 0; i < items; ++i)
        output[i * itemSize + j] = input[s++];
    input[s..].CopyTo(output.AsSpan(items * itemSize));
    return output;
  }

  /// <summary>Compresses a block for the writer, returning the stored bytes and the <c>compression</c> attribute value.</summary>
  public static (byte[] Stored, string? Attribute) Encode(byte[] data, XisfCompression compression, int itemSize) {
    if (compression == XisfCompression.None || data.Length == 0)
      return (data, null);

    var shuffle = compression is XisfCompression.ZlibShuffled or XisfCompression.ZstdShuffled && itemSize > 1;
    var input = shuffle ? Shuffle(data, itemSize) : data;
    byte[] packed;
    string name;
    if (compression is XisfCompression.Zlib or XisfCompression.ZlibShuffled) {
      using var buffer = new MemoryStream();
      using (var zlib = new ZLibStream(buffer, CompressionLevel.Optimal, true))
        zlib.Write(input);
      packed = buffer.ToArray();
      name = "zlib";
    } else {
      packed = ZstdCodec.Compress(input);
      name = "zstd";
    }

    // Spec revision 2: a block that does not shrink is stored without compression.
    if (packed.Length >= data.Length)
      return (data, null);

    return shuffle
      ? (packed, $"{name}+sh:{data.Length.ToString(CultureInfo.InvariantCulture)}:{itemSize.ToString(CultureInfo.InvariantCulture)}")
      : (packed, $"{name}:{data.Length.ToString(CultureInfo.InvariantCulture)}");
  }

  /// <summary>The <c>checksum</c> attribute value the writer stores: SHA-1, the algorithm every encoder must offer.</summary>
  public static string Checksum(ReadOnlySpan<byte> stored) => "sha1:" + Convert.ToHexString(SHA1.HashData(stored)).ToLowerInvariant();
}
