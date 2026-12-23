using System;
using System.Buffers.Binary;
using System.IO;

namespace FileFormat.CommandSimulationsIlbm;

/// <summary>Turns a Command Simulations little-endian ILBM into a standard one and back.</summary>
/// <remarks>
/// Converted from Deark's <c>cs_ilbm</c> module (modules/ilbm.c, MIT): chunk names are reversed,
/// lengths are little-endian, and BMHD is re-ordered field by field — words swapped, bytes kept —
/// in the order width, height, x, y, planes, masking, compression, pad, transparent colour, x and
/// y aspect, page width, page height. CMAP and BODY carry bytes and are copied. Every other chunk
/// (CAMG, GRAB, CRNG, DPPV in the known files) is dropped: some of them are big-endian or otherwise
/// nonstandard, so their meaning cannot be trusted.
/// </remarks>
internal static class CommandSimulationsIlbmCodec {

  /// <summary>Byte sizes of the BMHD fields in order: 2 a word to swap, 1 a byte to keep.</summary>
  private static ReadOnlySpan<byte> _BmhdFields => [2, 2, 2, 2, 1, 1, 1, 1, 2, 1, 1, 2, 2];

  private const int _BMHD_SIZE = 20;

  /// <summary><c>MROF</c>, a little-endian length below 2^29, then <c>MBLI</c>.</summary>
  public static bool IsCommandSimulations(ReadOnlySpan<byte> data)
    => data.Length >= 12 && data[..4].SequenceEqual("MROF"u8) && data[7] < 0x20 && data.Slice(8, 4).SequenceEqual("MBLI"u8);

  public static byte[] ToBigEndian(ReadOnlySpan<byte> data) {
    if (!IsCommandSimulations(data))
      throw new InvalidDataException("Not a Command Simulations ILBM: no little-endian MROF/MBLI header.");

    var formEnd = 8L + BinaryPrimitives.ReadUInt32LittleEndian(data[4..]);
    if (formEnd > data.Length + 1)
      throw new InvalidDataException($"Command Simulations FORM of {formEnd - 8} bytes runs past the end of the file.");

    return _Convert(data, (int)Math.Min(formEnd, data.Length), toLittleEndian: false);
  }

  public static byte[] ToLittleEndian(ReadOnlySpan<byte> ilbm) {
    if (ilbm.Length < 12 || !ilbm[..4].SequenceEqual("FORM"u8) || !ilbm.Slice(8, 4).SequenceEqual("ILBM"u8))
      throw new InvalidDataException("Not an ILBM.");

    var formEnd = 8L + BinaryPrimitives.ReadUInt32BigEndian(ilbm[4..]);
    return _Convert(ilbm, (int)Math.Min(formEnd, ilbm.Length), toLittleEndian: true);
  }

  private static byte[] _Convert(ReadOnlySpan<byte> source, int end, bool toLittleEndian) {
    using var output = new MemoryStream(source.Length);
    Span<byte> head = stackalloc byte[8];
    Span<byte> id = stackalloc byte[4];
    _WriteId(output, "FORM"u8, toLittleEndian);
    output.Write(head[..4]); // length patched below
    _WriteId(output, "ILBM"u8, toLittleEndian);

    var at = 12;
    var sawHeader = false;
    var sawBody = false;
    while (end - at >= 8) {
      source.Slice(at, 4).CopyTo(id);
      if (!toLittleEndian)
        id.Reverse();

      var length = toLittleEndian ? BinaryPrimitives.ReadUInt32BigEndian(source[(at + 4)..]) : BinaryPrimitives.ReadUInt32LittleEndian(source[(at + 4)..]);
      at += 8;
      if (length > (uint)(end - at))
        throw new InvalidDataException($"Chunk '{System.Text.Encoding.ASCII.GetString(id)}' of {length} bytes runs past the end of the file.");

      var body = source.Slice(at, (int)length);
      at += (int)length + (int)(length & 1);

      var isHeader = id.SequenceEqual("BMHD"u8);
      if (!isHeader && !id.SequenceEqual("CMAP"u8) && !id.SequenceEqual("BODY"u8))
        continue;

      if (isHeader) {
        if (length != _BMHD_SIZE)
          throw new InvalidDataException($"BMHD chunk is {length} bytes; it must be {_BMHD_SIZE}.");

        sawHeader = true;
      } else if (id.SequenceEqual("BODY"u8)) {
        sawBody = true;
      }

      _WriteId(output, id, toLittleEndian);
      if (toLittleEndian)
        BinaryPrimitives.WriteUInt32LittleEndian(head, length);
      else
        BinaryPrimitives.WriteUInt32BigEndian(head, length);

      output.Write(head[..4]);
      if (isHeader)
        _WriteHeader(output, body);
      else
        output.Write(body);

      if ((length & 1) != 0)
        output.WriteByte(0);
    }

    if (!sawHeader || !sawBody)
      throw new InvalidDataException("Command Simulations ILBM lacks its BMHD or BODY chunk.");

    var result = output.ToArray();
    var formLength = (uint)(result.Length - 8);
    if (toLittleEndian)
      BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(4), formLength);
    else
      BinaryPrimitives.WriteUInt32BigEndian(result.AsSpan(4), formLength);

    return result;
  }

  /// <summary>Writes a chunk name, reversed when going to the little-endian form.</summary>
  private static void _WriteId(Stream output, ReadOnlySpan<byte> id, bool reversed) {
    Span<byte> name = stackalloc byte[4];
    id.CopyTo(name);
    if (reversed)
      name.Reverse();

    output.Write(name);
  }

  /// <summary>Swaps every word field of BMHD; the same swap converts either way.</summary>
  private static void _WriteHeader(Stream output, ReadOnlySpan<byte> body) {
    var at = 0;
    foreach (var size in _BmhdFields) {
      if (size == 2) {
        output.WriteByte(body[at + 1]);
        output.WriteByte(body[at]);
      } else {
        output.WriteByte(body[at]);
      }

      at += size;
    }
  }
}
