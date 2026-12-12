using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;

namespace FileFormat.Mp4;

/// <summary>One reference of a segment index: a subsegment's place and time.</summary>
/// <param name="Offset">Where the subsegment starts, in bytes from the start of the file.</param>
/// <param name="Size">How many bytes it is.</param>
/// <param name="Time">Its earliest presentation time, in the index's time scale.</param>
/// <param name="Duration">Its duration, in the index's time scale.</param>
/// <param name="StartsWithSap">Whether it begins with a stream access point — a key frame.</param>
/// <param name="Timescale">The units per second <paramref name="Time"/> and <paramref name="Duration"/> are counted in.</param>
public readonly record struct Mp4SegmentReference(long Offset, long Size, long Time, long Duration, bool StartsWithSap, long Timescale);

/// <summary>
/// Reads a Segment Index box (<c>sidx</c>, ISO/IEC 14496-12 §8.16.3): the table of contents of a
/// DASH on-demand file, naming each subsegment's byte range, time and whether it opens on a key frame.
/// </summary>
/// <remarks>
/// References with <c>reference_type</c> 1 point at further <c>sidx</c> boxes — a hierarchical index —
/// and are followed when <c>file</c> is given; otherwise only the media references of this box are listed.
/// </remarks>
public static class Mp4SegmentIndex {

  /// <summary>Parses the <c>sidx</c> at the start of <paramref name="box"/>, which sits at <paramref name="boxOffset"/> in its file.</summary>
  /// <param name="box">The box, from its size field on.</param>
  /// <param name="boxOffset">Where the box starts in its file; references are counted from the byte after it.</param>
  /// <param name="file">The whole file, to follow references to further <c>sidx</c> boxes; or <c>null</c>.</param>
  public static IReadOnlyList<Mp4SegmentReference> Parse(ReadOnlySpan<byte> box, long boxOffset, ReadOnlyMemory<byte>? file = null) {
    var result = new List<Mp4SegmentReference>();
    _Parse(box, boxOffset, file, result, 0);
    return result;
  }

  private static void _Parse(ReadOnlySpan<byte> box, long boxOffset, ReadOnlyMemory<byte>? file, List<Mp4SegmentReference> result, int depth) {
    if (depth > 8)
      throw new InvalidDataException("Segment index boxes nest more than eight deep.");
    if (box.Length < 32 || !box.Slice(4, 4).SequenceEqual("sidx"u8))
      throw new InvalidDataException("Not a 'sidx' box.");

    var size = BinaryPrimitives.ReadUInt32BigEndian(box);
    if (size < 32 || size > box.Length)
      throw new InvalidDataException($"'sidx' states {size} bytes, outside the {box.Length} available.");

    var body = box[8..(int)size];
    var version = body[0];
    var at = 4 + 4; // version/flags, reference_ID
    var timescale = BinaryPrimitives.ReadUInt32BigEndian(body[at..]);
    at += 4;
    long earliest, firstOffset;
    if (version == 0) {
      earliest = BinaryPrimitives.ReadUInt32BigEndian(body[at..]);
      firstOffset = BinaryPrimitives.ReadUInt32BigEndian(body[(at + 4)..]);
      at += 8;
    } else {
      if (body.Length < at + 16)
        throw new InvalidDataException("'sidx' version 1 is too short for its times.");
      earliest = (long)BinaryPrimitives.ReadUInt64BigEndian(body[at..]);
      firstOffset = (long)BinaryPrimitives.ReadUInt64BigEndian(body[(at + 8)..]);
      at += 16;
    }

    if (body.Length < at + 4)
      throw new InvalidDataException("'sidx' is too short for its reference count.");
    var count = BinaryPrimitives.ReadUInt16BigEndian(body[(at + 2)..]);
    at += 4;
    if (body.Length < at + count * 12)
      throw new InvalidDataException($"'sidx' claims {count} references, more than its {body.Length} bytes hold.");

    var offset = boxOffset + size + firstOffset;
    var time = earliest;
    for (var i = 0; i < count; ++i) {
      var word = BinaryPrimitives.ReadUInt32BigEndian(body[at..]);
      var duration = BinaryPrimitives.ReadUInt32BigEndian(body[(at + 4)..]);
      var sap = BinaryPrimitives.ReadUInt32BigEndian(body[(at + 8)..]);
      at += 12;

      var referenced = (long)(word & 0x7FFFFFFF);
      if ((word & 0x80000000) != 0) {
        if (file is { } whole && offset + referenced <= whole.Length)
          _Parse(whole.Span.Slice((int)offset, (int)referenced), offset, file, result, depth + 1);
      } else
        result.Add(new(offset, referenced, time, duration, (sap & 0x80000000) != 0, timescale));

      offset += referenced;
      time += duration;
    }
  }
}
