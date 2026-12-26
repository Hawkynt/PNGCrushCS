using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Text;

namespace FileFormat.Dicom;

/// <summary>One top-level data element: where its value sits in the data set buffer.</summary>
internal readonly record struct DicomElement(string? Vr, int Offset, int Length);

/// <summary>
/// The top level of a DICOM data set (PS3.5 chapter 7), parsed in whatever transfer syntax the file
/// meta group names: implicit or explicit VR, little- or big-endian, deflated or not. Sequences are
/// walked over, not kept; encapsulated pixel data is split into its fragments (PS3.5 A.4).
/// </summary>
internal sealed class DicomDataset {

  private const uint _UNDEFINED_LENGTH = 0xFFFFFFFF;
  private const int _MAX_SEQUENCE_DEPTH = 32;

  /// <summary>Deflated data sets are inflated up to this many bytes, and never beyond the most deflate can expand its input.</summary>
  private const long _MAX_INFLATED = 1L << 30;

  /// <summary>VRs whose length field is four bytes after two reserved ones (PS3.5 Table 7.1-1).</summary>
  private static readonly HashSet<string> _LongVrs = ["OB", "OD", "OF", "OL", "OV", "OW", "SQ", "SV", "UC", "UN", "UR", "UT", "UV"];

  internal const uint TAG_TRANSFER_SYNTAX = 0x00020010;
  internal const uint TAG_PIXEL_DATA = 0x7FE00010;
  internal const uint TAG_EXTENDED_OFFSET_TABLE = 0x7FE00001;
  internal const uint TAG_EXTENDED_OFFSET_LENGTHS = 0x7FE00002;
  private const uint _ITEM = 0xFFFEE000;
  private const uint _ITEM_DELIMITER = 0xFFFEE00D;
  private const uint _SEQUENCE_DELIMITER = 0xFFFEE0DD;

  private readonly Dictionary<uint, DicomElement> _elements = [];

  /// <summary>The buffer every element offset points into: the file, or the inflated data set.</summary>
  public byte[] Buffer { get; private set; } = [];

  /// <summary>The meta group's elements live in the file buffer even when the data set was inflated.</summary>
  public byte[] MetaBuffer { get; private set; } = [];

  public string? TransferSyntaxUid { get; private set; }
  public bool BigEndian { get; private set; }
  public bool ImplicitVr { get; private set; }

  /// <summary>Where native pixel data sits, or (-1, 0) when there is none or it is encapsulated.</summary>
  public int PixelDataOffset { get; private set; } = -1;
  public int PixelDataLength { get; private set; }
  public string? PixelDataVr { get; private set; }

  /// <summary>The encapsulated fragments, the Basic Offset Table excluded; <c>null</c> for native pixel data.</summary>
  public List<(int Offset, int Length)>? Fragments { get; private set; }

  /// <summary>The Basic Offset Table, in bytes from the first fragment's item tag; empty when the table is.</summary>
  public uint[] BasicOffsetTable { get; private set; } = [];

  public bool Has(uint tag) => _elements.ContainsKey(tag) || (tag >> 16 == 2 && _meta.ContainsKey(tag));

  private readonly Dictionary<uint, DicomElement> _meta = [];

  /// <summary>Parses a file: preamble and <c>DICM</c>, or a bare data set (ACR-NEMA style) when they are missing.</summary>
  public static DicomDataset Parse(byte[] file) {
    var dataset = new DicomDataset { Buffer = file, MetaBuffer = file };
    int position;
    if (file.Length >= 132 && file[128] == 'D' && file[129] == 'I' && file[130] == 'C' && file[131] == 'M')
      position = 132;
    else if (file.Length >= 4 && file[0] == 'D' && file[1] == 'I' && file[2] == 'C' && file[3] == 'M')
      position = 4;
    else if (file.Length >= 8 && BinaryPrimitives.ReadUInt16LittleEndian(file) is 0x0002 or 0x0008)
      position = 0;
    else
      throw new InvalidDataException("Missing DICM magic at offset 128, and no data set starts the file.");

    position = dataset._ParseMetaGroup(file, position);
    dataset._ParseDataSet(position);
    return dataset;
  }

  /// <summary>The file meta group (group 0002): explicit VR little endian whatever follows (PS3.10 7.1).</summary>
  private int _ParseMetaGroup(byte[] data, int position) {
    while (position + 8 <= data.Length && BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(position)) == 0x0002) {
      var tag = _ReadTag(data, position, false);
      var explicitVr = _LooksLikeVr(data, position + 4);
      var (vr, length, valueOffset) = _ReadHeader(data, position, !explicitVr, false);
      if (length == _UNDEFINED_LENGTH || valueOffset + (long)length > data.Length)
        throw new InvalidDataException("A file meta element runs past the end of the file.");

      _meta.TryAdd(tag, new(vr, valueOffset, (int)length));
      position = valueOffset + (int)length;
    }

    if (_meta.TryGetValue(TAG_TRANSFER_SYNTAX, out var ts))
      TransferSyntaxUid = Encoding.ASCII.GetString(data, ts.Offset, ts.Length).Trim('\0', ' ');

    return position;
  }

  private void _ParseDataSet(int position) {
    var syntax = DicomTransferSyntaxes.FromUid(TransferSyntaxUid);
    if (TransferSyntaxUid is { Length: > 0 } uid && syntax == null) {
      var reason = DicomTransferSyntaxes.RefusalReason(uid);
      throw new NotSupportedException(reason != null
        ? $"DICOM transfer syntax {uid} ({reason}) is not supported."
        : $"DICOM transfer syntax {uid} is not one this reader knows.");
    }

    var data = Buffer;
    if (syntax == DicomTransferSyntax.DeflatedExplicitVrLittleEndian) {
      data = _Inflate(Buffer, position);
      Buffer = data;
      position = 0;
    }

    BigEndian = syntax == DicomTransferSyntax.ExplicitVrBigEndian;
    ImplicitVr = syntax == DicomTransferSyntax.ImplicitVrLittleEndian;

    // Files that say one VR encoding and use the other exist; the first element tells which it is.
    if (position + 8 <= data.Length) {
      var looksExplicit = _LooksLikeVr(data, position + 4);
      if (syntax == null || looksExplicit == ImplicitVr)
        ImplicitVr = !looksExplicit;
    }

    while (position + 8 <= data.Length) {
      var tag = _ReadTag(data, position, BigEndian);
      if (tag >> 16 == 0xFFFE) {
        // A stray delimiter at the top level carries no value; skip it.
        position += 8;
        continue;
      }

      var (vr, length, valueOffset) = _ReadHeader(data, position, ImplicitVr, BigEndian);
      if (length == _UNDEFINED_LENGTH) {
        if (tag == TAG_PIXEL_DATA) {
          position = _ParseEncapsulated(data, valueOffset);
          continue;
        }

        // UN of undefined length is a sequence in implicit VR little endian (PS3.5 6.2.2).
        var implicitChildren = ImplicitVr || vr == "UN";
        position = _SkipSequence(data, valueOffset, implicitChildren, BigEndian && vr != "UN", 0);
        continue;
      }

      var end = valueOffset + (long)length;
      if (end > data.Length) {
        if (tag != TAG_PIXEL_DATA)
          break;

        // Truncated pixel data is kept as far as it goes; the size check decides whether that is enough.
        length = (uint)(data.Length - valueOffset);
        end = data.Length;
      }

      if (tag == TAG_PIXEL_DATA && PixelDataOffset < 0 && Fragments == null) {
        PixelDataOffset = valueOffset;
        PixelDataLength = (int)length;
        PixelDataVr = vr;
      } else
        _elements.TryAdd(tag, new(vr, valueOffset, (int)length));

      position = (int)end;
    }
  }

  /// <summary>Encapsulated pixel data: the Basic Offset Table item, then one item a fragment, then the sequence delimiter.</summary>
  private int _ParseEncapsulated(byte[] data, int position) {
    var fragments = new List<(int, int)>();
    var first = true;
    while (true) {
      if (position + 8 > data.Length)
        break;

      var tag = _ReadTag(data, position, false);
      var length = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(position + 4));
      position += 8;
      if (tag == _SEQUENCE_DELIMITER)
        break;
      if (tag != _ITEM)
        throw new InvalidDataException($"Encapsulated pixel data holds tag {tag:X8} where an item belongs.");
      if (length == _UNDEFINED_LENGTH)
        throw new InvalidDataException("An encapsulated pixel data fragment has undefined length.");

      var available = data.Length - position;
      if (length > available) {
        if (first)
          throw new InvalidDataException("The Basic Offset Table runs past the end of the file.");

        length = (uint)available;
      }

      if (first) {
        var table = new uint[length / 4];
        for (var i = 0; i < table.Length; ++i)
          table[i] = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(position + i * 4));

        BasicOffsetTable = table;
        first = false;
      } else
        fragments.Add((position, (int)length));

      position += (int)length;
    }

    Fragments = fragments;
    return position;
  }

  /// <summary>Walks over a sequence of undefined length up to and including its delimiter.</summary>
  private static int _SkipSequence(byte[] data, int position, bool implicitVr, bool bigEndian, int depth) {
    if (depth > _MAX_SEQUENCE_DEPTH)
      throw new InvalidDataException("DICOM sequences are nested too deeply.");

    while (true) {
      if (position + 8 > data.Length)
        return data.Length;

      var tag = _ReadTag(data, position, bigEndian);
      var length = _ReadUInt32(data, position + 4, bigEndian);
      position += 8;
      if (tag == _SEQUENCE_DELIMITER)
        return position;
      if (tag != _ITEM)
        throw new InvalidDataException($"A DICOM sequence holds tag {tag:X8} where an item belongs.");

      if (length != _UNDEFINED_LENGTH) {
        if (length > data.Length - position)
          return data.Length;

        position += (int)length;
        continue;
      }

      position = _SkipItem(data, position, implicitVr, bigEndian, depth + 1);
    }
  }

  /// <summary>Walks over the elements of an item of undefined length up to and including its delimiter.</summary>
  private static int _SkipItem(byte[] data, int position, bool implicitVr, bool bigEndian, int depth) {
    while (true) {
      if (position + 8 > data.Length)
        return data.Length;

      var tag = _ReadTag(data, position, bigEndian);
      if (tag == _ITEM_DELIMITER)
        return position + 8;

      var (vr, length, valueOffset) = _ReadHeader(data, position, implicitVr, bigEndian);
      if (length == _UNDEFINED_LENGTH) {
        position = tag == TAG_PIXEL_DATA
          ? _SkipSequence(data, valueOffset, false, false, depth + 1)
          : _SkipSequence(data, valueOffset, implicitVr || vr == "UN", bigEndian && vr != "UN", depth + 1);
        continue;
      }

      if (length > data.Length - valueOffset)
        return data.Length;

      position = valueOffset + (int)length;
    }
  }

  private static (string? Vr, uint Length, int ValueOffset) _ReadHeader(byte[] data, int position, bool implicitVr, bool bigEndian) {
    if (implicitVr)
      return (null, _ReadUInt32(data, position + 4, bigEndian), position + 8);

    var vr = Encoding.ASCII.GetString(data, position + 4, 2);
    if (_LongVrs.Contains(vr)) {
      if (position + 12 > data.Length)
        return (vr, 0, data.Length);

      return (vr, _ReadUInt32(data, position + 8, bigEndian), position + 12);
    }

    var shortLength = bigEndian
      ? BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(position + 6))
      : BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(position + 6));
    return (vr, shortLength, position + 8);
  }

  private static bool _LooksLikeVr(byte[] data, int position)
    => position + 2 <= data.Length && data[position] is >= (byte)'A' and <= (byte)'Z' && data[position + 1] is >= (byte)'A' and <= (byte)'Z';

  private static uint _ReadTag(byte[] data, int position, bool bigEndian) {
    var span = data.AsSpan(position);
    return bigEndian
      ? (uint)BinaryPrimitives.ReadUInt16BigEndian(span) << 16 | BinaryPrimitives.ReadUInt16BigEndian(span[2..])
      : (uint)BinaryPrimitives.ReadUInt16LittleEndian(span) << 16 | BinaryPrimitives.ReadUInt16LittleEndian(span[2..]);
  }

  private static uint _ReadUInt32(byte[] data, int position, bool bigEndian) => bigEndian
    ? BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(position))
    : BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(position));

  /// <summary>Raw deflate (RFC 1951, no zlib header) of everything after the file meta group (PS3.5 A.5).</summary>
  private static byte[] _Inflate(byte[] file, int position) {
    var limit = Math.Min(_MAX_INFLATED, (file.Length - (long)position) * 1032 + 4096);
    using var input = new MemoryStream(file, position, file.Length - position, false);
    using var inflater = new DeflateStream(input, CompressionMode.Decompress);
    using var output = new MemoryStream();
    var buffer = new byte[81920];
    try {
      int read;
      while ((read = inflater.Read(buffer, 0, buffer.Length)) > 0) {
        if (output.Length + read > limit)
          throw new InvalidDataException("The deflated DICOM data set inflates beyond what its size allows.");

        output.Write(buffer, 0, read);
      }
    } catch (InvalidDataException) when (output.Length > 0) {
      // Trailing padding after the deflate stream's end is not an error.
    }

    return output.ToArray();
  }

  private bool _TryGet(uint tag, out DicomElement element, out byte[] buffer) {
    if (tag >> 16 == 2 && _meta.TryGetValue(tag, out element)) {
      buffer = MetaBuffer;
      return true;
    }

    buffer = Buffer;
    return _elements.TryGetValue(tag, out element);
  }

  /// <summary>The raw value bytes of an element, or <c>null</c>.</summary>
  public ReadOnlySpan<byte> Bytes(uint tag)
    => _TryGet(tag, out var element, out var buffer) ? buffer.AsSpan(element.Offset, element.Length) : default;

  public string? Vr(uint tag) => _TryGet(tag, out var element, out _) ? element.Vr : null;

  /// <summary>The first value of a US / SS element (or of an IS string, which some writers use instead).</summary>
  public int? UInt16(uint tag) {
    if (!_TryGet(tag, out var element, out var buffer) || element.Length < 2)
      return null;

    if (element.Vr is "IS" or "DS")
      return (int?)Decimal(tag);

    var big = BigEndian && tag >> 16 != 2;
    return big
      ? BinaryPrimitives.ReadUInt16BigEndian(buffer.AsSpan(element.Offset))
      : BinaryPrimitives.ReadUInt16LittleEndian(buffer.AsSpan(element.Offset));
  }

  /// <summary>Every value of a US / SS element.</summary>
  public ushort[] UInt16s(uint tag) {
    if (!_TryGet(tag, out var element, out var buffer))
      return [];

    var big = BigEndian && tag >> 16 != 2;
    var result = new ushort[element.Length / 2];
    for (var i = 0; i < result.Length; ++i)
      result[i] = big
        ? BinaryPrimitives.ReadUInt16BigEndian(buffer.AsSpan(element.Offset + i * 2))
        : BinaryPrimitives.ReadUInt16LittleEndian(buffer.AsSpan(element.Offset + i * 2));

    return result;
  }

  /// <summary>An OW / OB element's 16-bit words, in the data set's byte order.</summary>
  public ushort[] Words(uint tag) => UInt16s(tag);

  /// <summary>Every value of a UV / FD-free 64-bit unsigned element (the Extended Offset Table).</summary>
  public ulong[] UInt64s(uint tag) {
    if (!_TryGet(tag, out var element, out var buffer))
      return [];

    var result = new ulong[element.Length / 8];
    for (var i = 0; i < result.Length; ++i)
      result[i] = BigEndian
        ? BinaryPrimitives.ReadUInt64BigEndian(buffer.AsSpan(element.Offset + i * 8))
        : BinaryPrimitives.ReadUInt64LittleEndian(buffer.AsSpan(element.Offset + i * 8));

    return result;
  }

  /// <summary>A text element with its padding removed.</summary>
  public string? Text(uint tag)
    => _TryGet(tag, out var element, out var buffer) ? Encoding.ASCII.GetString(buffer, element.Offset, element.Length).Trim('\0', ' ') : null;

  /// <summary>The first value of a DS or IS element.</summary>
  public double? Decimal(uint tag) {
    var text = Text(tag);
    if (string.IsNullOrEmpty(text))
      return null;

    var first = text.Split('\\')[0].Trim();
    return double.TryParse(first, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) ? value : null;
  }
}
