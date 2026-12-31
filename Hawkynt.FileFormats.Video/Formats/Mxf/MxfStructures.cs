using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Text;
using FileFormat.Core;

namespace FileFormat.Mxf;

/// <summary>One partition pack (SMPTE ST 377-1 §7.1), as it was found in the file.</summary>
/// <param name="FileOffset">Where its key starts in the buffer, run-in included.</param>
/// <param name="Kind">Header, body or footer (<see cref="MxfLabels.PartitionHeader"/> and friends).</param>
/// <param name="Status">Open/closed and incomplete/complete (<see cref="MxfLabels.StatusOpenIncomplete"/> and friends).</param>
/// <param name="KagSize">KLV alignment grid.</param>
/// <param name="ThisPartition">Its own offset as it states it, counted from the first partition.</param>
/// <param name="FooterPartition">Where it says the footer is, or zero.</param>
/// <param name="HeaderByteCount">Bytes of header metadata that follow.</param>
/// <param name="IndexByteCount">Bytes of index table that follow.</param>
/// <param name="IndexSid">Index stream the index segments in it belong to.</param>
/// <param name="BodyOffset">Where in its essence container the essence in it starts.</param>
/// <param name="BodySid">Essence container the essence in it belongs to.</param>
/// <param name="OperationalPattern">The OP label.</param>
/// <param name="EssenceContainers">Essence container labels the file declares.</param>
internal sealed record MxfPartition(
  int FileOffset,
  byte Kind,
  byte Status,
  uint KagSize,
  long ThisPartition,
  long FooterPartition,
  long HeaderByteCount,
  long IndexByteCount,
  uint IndexSid,
  long BodyOffset,
  uint BodySid,
  byte[] OperationalPattern,
  byte[][] EssenceContainers) {

  /// <summary>Where the first essence KLV of this partition sits, once one has been seen; -1 before.</summary>
  public int EssenceOffset { get; set; } = -1;

  public bool IsClosed => this.Status is MxfLabels.StatusClosedIncomplete or MxfLabels.StatusClosedComplete;
  public bool IsComplete => this.Status is MxfLabels.StatusOpenComplete or MxfLabels.StatusClosedComplete;

  /// <summary>
  /// How much a set read from this partition is to be believed over the same set read elsewhere,
  /// after FFmpeg's <c>partition_score</c>: footer over complete over closed over open.
  /// </summary>
  public long Score {
    get {
      long rank = this.Kind == MxfLabels.PartitionFooter ? 5 : this.IsComplete ? 4 : this.IsClosed ? 3 : 1;
      return (rank << 40) | (uint)this.FileOffset;
    }
  }

  /// <summary>The status as words, for metadata and refusals.</summary>
  public string StatusName => this.Status switch {
    MxfLabels.StatusOpenIncomplete => "open incomplete",
    MxfLabels.StatusClosedIncomplete => "closed incomplete",
    MxfLabels.StatusOpenComplete => "open complete",
    MxfLabels.StatusClosedComplete => "closed complete",
    _ => $"status 0x{this.Status:X2}",
  };
}

/// <summary>A header metadata local set (SMPTE ST 377-1 §9): its type and its tag-value items.</summary>
internal sealed class MxfSet {

  private readonly Dictionary<int, ReadOnlyMemory<byte>> _items;

  public MxfSet(ushort type, UInt128 instanceUid, Dictionary<int, ReadOnlyMemory<byte>> items, long score) {
    this.Type = type;
    this.InstanceUid = instanceUid;
    this._items = items;
    this.Score = score;
  }

  /// <summary>Key bytes 13 and 14, which name the set's class.</summary>
  public ushort Type { get; }

  public UInt128 InstanceUid { get; }

  /// <summary>How much the partition it was read from is believed (see <see cref="MxfPartition.Score"/>).</summary>
  public long Score { get; }

  /// <summary>The local tags of its items.</summary>
  public IEnumerable<int> Tags => this._items.Keys;

  public bool Has(int tag) => this._items.ContainsKey(tag);

  /// <summary>The primer pack of the partition the set came from: dynamic local tag to item UL.</summary>
  public IReadOnlyDictionary<int, byte[]>? Primer { get; set; }

  /// <summary>The local tag the primer assigns to an item UL (version byte aside), or -1.</summary>
  public int TagOf(ReadOnlySpan<byte> itemUl) {
    if (this.Primer == null)
      return -1;
    foreach (var (tag, ul) in this.Primer)
      if (this._items.ContainsKey(tag) && MxfLabels.Matches(ul, itemUl, 16))
        return tag;
    return -1;
  }

  public ReadOnlySpan<byte> Raw(int tag) => this._items.TryGetValue(tag, out var value) ? value.Span : [];

  public long? Int(int tag) {
    var value = this.Raw(tag);
    return value.Length switch {
      1 => value[0],
      2 => BinaryPrimitives.ReadUInt16BigEndian(value),
      4 => BinaryPrimitives.ReadUInt32BigEndian(value),
      8 => BinaryPrimitives.ReadInt64BigEndian(value),
      _ => null,
    };
  }

  /// <summary>A signed 32-bit item, for the fields ST 377 declares as Int32.</summary>
  public int? Int32(int tag) {
    var value = this.Raw(tag);
    return value.Length == 4 ? BinaryPrimitives.ReadInt32BigEndian(value) : null;
  }

  public Rational Rational(int tag) {
    var value = this.Raw(tag);
    if (value.Length < 8)
      return FileFormat.Core.Rational.Unknown;

    var numerator = BinaryPrimitives.ReadInt32BigEndian(value);
    var denominator = BinaryPrimitives.ReadInt32BigEndian(value[4..]);
    return numerator > 0 && denominator > 0 ? new(numerator, denominator) : FileFormat.Core.Rational.Unknown;
  }

  /// <summary>A 16-byte label or reference, or empty.</summary>
  public ReadOnlySpan<byte> Label(int tag) {
    var value = this.Raw(tag);
    return value.Length >= 16 ? value[..16] : [];
  }

  public UInt128? Reference(int tag) {
    var value = this.Raw(tag);
    return value.Length >= 16 ? BinaryPrimitives.ReadUInt128BigEndian(value) : null;
  }

  /// <summary>An array or batch of strong references: a count, an item size, and the items.</summary>
  public List<UInt128> References(int tag) {
    var value = this.Raw(tag);
    var result = new List<UInt128>();
    if (value.Length < 8)
      return result;

    var count = BinaryPrimitives.ReadUInt32BigEndian(value);
    var size = BinaryPrimitives.ReadUInt32BigEndian(value[4..]);
    if (size < 16)
      return result;

    var position = 8L;
    for (var i = 0u; i < count && position + 16 <= value.Length; ++i, position += size)
      result.Add(BinaryPrimitives.ReadUInt128BigEndian(value[(int)position..]));

    return result;
  }

  /// <summary>A UTF-16BE string, as ST 377 stores every string, without its terminator.</summary>
  public string? Text(int tag) {
    var value = this.Raw(tag);
    if (value.Length < 2)
      return null;

    var text = Encoding.BigEndianUnicode.GetString(value[..(value.Length & ~1)]);
    var end = text.IndexOf('\0');
    return end >= 0 ? text[..end] : text;
  }

  /// <summary>An ST 377 timestamp (year, month, day, hour, minute, second, quarter-millisecond).</summary>
  public DateTimeOffset? Timestamp(int tag) {
    var value = this.Raw(tag);
    if (value.Length < 8)
      return null;

    int year = BinaryPrimitives.ReadUInt16BigEndian(value);
    int month = value[2], day = value[3], hour = value[4], minute = value[5], second = value[6], quarter = value[7];
    if (year is < 1 or > 9999 || month is < 1 or > 12 || day < 1 || day > DateTime.DaysInMonth(year, month)
        || hour > 23 || minute > 59 || second > 59 || quarter > 249)
      return null;

    return new DateTimeOffset(year, month, day, hour, minute, second, quarter * 4, TimeSpan.Zero);
  }
}

/// <summary>One index table segment (SMPTE ST 377-1 §11).</summary>
internal sealed class MxfIndexSegment {
  public uint IndexSid { get; init; }
  public uint BodySid { get; init; }
  public Rational EditRate { get; init; } = Rational.Unknown;
  public long StartPosition { get; init; }
  public long Duration { get; init; }
  public uint EditUnitByteCount { get; init; }
  public sbyte[] TemporalOffsets { get; init; } = [];
  public sbyte[] KeyFrameOffsets { get; init; } = [];
  public byte[] Flags { get; init; } = [];
  public long[] StreamOffsets { get; init; } = [];
  public long Score { get; init; }

  public int EntryCount => this.StreamOffsets.Length;
}

/// <summary>An essence KLV found in the body, before it is known which stream it belongs to.</summary>
/// <param name="KeyOffset">Where its key starts in the buffer.</param>
/// <param name="ValueOffset">Where its value starts in the buffer.</param>
/// <param name="Length">How many value bytes are in the buffer.</param>
/// <param name="Key">Its 16-byte key.</param>
/// <param name="BodySid">The essence container of the partition it was found in.</param>
/// <param name="ContainerOffset">Its key's byte offset in that essence container (the unit index stream offsets count in).</param>
/// <param name="Truncated">Whether the buffer ended before the length its key states.</param>
/// <param name="Encrypted">Whether it is an ST 429-6 encrypted triplet, whose <paramref name="Key"/> is the source key it hides.</param>
internal readonly record struct MxfElement(
  int KeyOffset,
  int ValueOffset,
  int Length,
  UInt128 Key,
  uint BodySid,
  long ContainerOffset,
  bool Truncated,
  bool Encrypted) {

  /// <summary>Key bytes 12–15, which name the track the element belongs to (ST 379 §7.3).</summary>
  public uint TrackNumber => (uint)(this.Key & 0xFFFFFFFF);

  /// <summary>Key byte 12: 0x15 GC picture, 0x16 GC sound, 0x17 GC data, 0x18 GC compound, 0x05–0x07 CP items.</summary>
  public byte ItemType => (byte)(this.Key >> 24);

  /// <summary>Key byte 14: the element type within the item.</summary>
  public byte ElementType => (byte)(this.Key >> 8);

  /// <summary>Whether this is the picture element of a pre-RDD 54 ARRI recording, whose key names no track.</summary>
  public bool IsArriLegacyPicture => (this.Key >> 32) == new UInt128(0x060E2B34UL, 0x0102010D_0F010301UL);
}

/// <summary>Everything resolved about one stream: the description handed out and what is needed to cut its packets.</summary>
internal sealed class MxfTrack {
  public required MediaStreamInfo Info { get; init; }
  public uint TrackNumber { get; init; }
  public uint TrackId { get; init; }
  public uint BodySid { get; init; }
  public uint IndexSid { get; init; }
  public MxfWrapping Wrapping { get; init; }
  public Rational EditRate { get; init; } = Rational.Unknown;
  public long Duration { get; init; }
  public int BlockAlign { get; init; }
  public bool IsEncrypted { get; init; }
  public bool IsLongGop { get; init; }
  public bool IsArriraw { get; init; }

  /// <summary>Whether an edit unit is two JPEG XS codestreams, one for each field.</summary>
  public bool IsFieldCoded { get; init; }
  public long ImageStartOffset { get; init; }

  /// <summary>Claims the ARRI-private picture elements of pre-RDD 54 recordings.</summary>
  public bool ClaimsArriLegacyPicture { get; init; }

  /// <summary>Elements no declared track claims are still carried, as a stream of their own.</summary>
  public bool IsUnreferenced { get; init; }
}
