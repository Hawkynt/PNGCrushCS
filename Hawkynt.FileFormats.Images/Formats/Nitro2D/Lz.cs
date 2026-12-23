using System;
using System.Buffers.Binary;
using System.IO;

namespace FileFormat.Nitro2D;

/// <summary>The LZ77 variants of the DS BIOS (type 0x10) and of later NITRO tools (type 0x11).</summary>
/// <remarks>
/// A four-byte header gives the type in the low byte and the unpacked size in the upper three; a size
/// of nought in an LZ11 header is followed by a 32-bit size. Each flag byte, highest bit first, marks
/// the next eight items as a literal byte (0) or a back-reference (1). LZ10 references are two bytes:
/// four bits of length minus three and twelve bits of distance minus one. LZ11 references start with a
/// nibble selecting the form: 0 for an eight-bit length plus 0x11, 1 for a sixteen-bit length plus
/// 0x111, anything else for that nibble plus one; a twelve-bit distance minus one follows. As described
/// in GBATEK and implemented by nitrogfx (MIT) and NitroPaint (BSD-2-Clause).
/// </remarks>
internal static class Lz {

  /// <summary>Unpacks up to <paramref name="limit"/> bytes; a stream that unpacks to more is refused, unless only a prefix was asked for.</summary>
  /// <exception cref="InvalidDataException">The stream is no LZ10/LZ11 stream, ends early or refers before its start.</exception>
  public static byte[] Decompress(ReadOnlySpan<byte> data, int limit) {
    if (data.Length < 4 || data[0] is not (0x10 or 0x11))
      throw new InvalidDataException("Not an LZ10 or LZ11 stream.");

    var extended = data[0] == 0x11;
    long size = data[1] | data[2] << 8 | data[3] << 16;
    var at = 4;
    if (size == 0 && extended) {
      if (data.Length < 8)
        throw new InvalidDataException("The LZ11 stream ends inside its size.");

      size = BinaryPrimitives.ReadUInt32LittleEndian(data[4..8]);
      at = 8;
    }

    if (size == 0)
      throw new InvalidDataException("The LZ stream unpacks to nothing.");

    var prefix = limit < NitroG2d.MaxUnpackedSize;
    if (size > limit && !prefix)
      throw new InvalidDataException($"The LZ stream claims {size} bytes, more than the {limit} accepted.");

    // Every input byte yields at most 0x10110 output bytes, so a claim beyond that is a lie.
    if (size > (long)(data.Length - at) * 0x10110 / 2 + 8)
      throw new InvalidDataException("The LZ stream claims far more bytes than it could hold.");

    var output = new byte[Math.Min(size, limit)];
    var written = 0;
    while (written < output.Length) {
      if (at >= data.Length)
        throw new InvalidDataException("The LZ stream ends early.");

      var flags = data[at++];
      for (var bit = 7; bit >= 0 && written < output.Length; --bit) {
        if ((flags >> bit & 1) == 0) {
          if (at >= data.Length)
            throw new InvalidDataException("The LZ stream ends early.");

          output[written++] = data[at++];
          continue;
        }

        int length, distance;
        if (!extended) {
          if (at + 2 > data.Length)
            throw new InvalidDataException("The LZ stream ends early.");

          length = (data[at] >> 4) + 3;
          distance = ((data[at] & 0xF) << 8 | data[at + 1]) + 1;
          at += 2;
        } else {
          if (at >= data.Length)
            throw new InvalidDataException("The LZ stream ends early.");

          var form = data[at] >> 4;
          var need = form switch { 0 => 3, 1 => 4, _ => 2 };
          if (at + need > data.Length)
            throw new InvalidDataException("The LZ stream ends early.");

          switch (form) {
            case 0:
              length = ((data[at] & 0xF) << 4 | data[at + 1] >> 4) + 0x11;
              distance = ((data[at + 1] & 0xF) << 8 | data[at + 2]) + 1;
              break;
            case 1:
              length = ((data[at] & 0xF) << 12 | data[at + 1] << 4 | data[at + 2] >> 4) + 0x111;
              distance = ((data[at + 2] & 0xF) << 8 | data[at + 3]) + 1;
              break;
            default:
              length = form + 1;
              distance = ((data[at] & 0xF) << 8 | data[at + 1]) + 1;
              break;
          }

          at += need;
        }

        if (distance > written)
          throw new InvalidDataException("An LZ reference points before the start of the output.");

        for (var i = 0; i < length && written < output.Length; ++i, ++written)
          output[written] = output[written - distance];
      }
    }

    return output;
  }

  /// <summary>Packs bytes as LZ10, the form the DS BIOS unpacks, with a greedy search of the last 4 KiB.</summary>
  public static byte[] Compress10(ReadOnlySpan<byte> data) => _Compress(data, false);

  /// <summary>Packs bytes as LZ11, using the three reference forms of the NITRO stream.</summary>
  public static byte[] Compress11(ReadOnlySpan<byte> data) => _Compress(data, true);

  private static byte[] _Compress(ReadOnlySpan<byte> data, bool extended) {
    var limit = extended ? NitroG2d.MaxUnpackedSize : 0xFFFFFF;
    if (data.Length <= 0 || data.Length > limit)
      throw new ArgumentException($"The LZ stream must unpack to between 1 and {limit} bytes.", nameof(data));

    using var output = new MemoryStream();
    Span<byte> header = stackalloc byte[8];
    BinaryPrimitives.WriteUInt32LittleEndian(header, (uint)data.Length << 8 | (extended ? 0x11u : 0x10u));
    if (data.Length > 0xFFFFFF) {
      BinaryPrimitives.WriteUInt32LittleEndian(header[4..], (uint)data.Length);
      output.Write(header);
    } else
      output.Write(header[..4]);

    var at = 0;
    var maxReference = extended ? 0x10110 : 18;
    Span<byte> block = stackalloc byte[32];
    while (at < data.Length) {
      byte flags = 0;
      var used = 0;
      for (var bit = 7; bit >= 0 && at < data.Length; --bit) {
        var (length, distance) = _Longest(data, at, maxReference);
        if (length >= 3) {
          flags |= (byte)(1 << bit);
          if (extended)
            used += _WriteExtendedReference(block[used..], length, distance - 1);
          else {
            block[used++] = (byte)((length - 3) << 4 | (distance - 1) >> 8);
            block[used++] = (byte)(distance - 1);
          }

          at += length;
        } else
          block[used++] = data[at++];
      }

      output.WriteByte(flags);
      output.Write(block[..used]);
    }

    while (output.Length % 4 != 0)
      output.WriteByte(0);

    return output.ToArray();
  }

  private static int _WriteExtendedReference(Span<byte> target, int length, int distance) {
    if (length < 0x11) {
      target[0] = (byte)((length - 1) << 4 | distance >> 8);
      target[1] = (byte)distance;
      return 2;
    }

    if (length < 0x111) {
      var value = length - 0x11;
      target[0] = (byte)(value >> 4);
      target[1] = (byte)(value << 4 | distance >> 8);
      target[2] = (byte)distance;
      return 3;
    }

    var longValue = length - 0x111;
    target[0] = (byte)(0x10 | longValue >> 12);
    target[1] = (byte)(longValue >> 4);
    target[2] = (byte)(longValue << 4 | distance >> 8);
    target[3] = (byte)distance;
    return 4;
  }

  private static (int Length, int Distance) _Longest(ReadOnlySpan<byte> data, int at, int maxReference) {
    var bestLength = 0;
    var bestDistance = 0;
    var maximum = Math.Min(maxReference, data.Length - at);
    // A distance of one would let the DS hardware read a byte it is still writing to VRAM; start at two.
    for (var distance = 2; distance <= Math.Min(4096, at); ++distance) {
      var length = 0;
      while (length < maximum && data[at + length] == data[at - distance + length])
        ++length;

      if (length > bestLength) {
        bestLength = length;
        bestDistance = distance;
        if (length == maximum)
          break;
      }
    }

    return (bestLength, bestDistance);
  }
}
