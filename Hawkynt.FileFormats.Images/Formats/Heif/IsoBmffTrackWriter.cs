using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace FileFormat.Heif;

/// <summary>
/// Builds the <c>moov</c> box of an image sequence: one visual track whose samples sit back to back
/// in a single chunk, as ISO/IEC 14496-12 clause 8 lays it out and ISO/IEC 23008-12 clause 7
/// (HEIF, and AVIF on top of it) constrains it.
/// </summary>
internal static class IsoBmffTrackWriter {

  /// <summary>The media timescale: durations are written in milliseconds.</summary>
  internal const uint Timescale = 1000;

  /// <param name="sampleEntryType">The sample entry, such as <c>hvc1</c> or <c>av01</c>.</param>
  /// <param name="sampleEntryChildren">Boxes appended to the VisualSampleEntry, configuration record first.</param>
  /// <param name="sampleSizes">Each sample's size, in decoding order.</param>
  /// <param name="durations">Each sample's duration in milliseconds.</param>
  /// <param name="firstSampleOffset">The absolute file offset of the first sample.</param>
  /// <param name="repeat">Whether the edit list asks players to loop the sequence.</param>
  internal static byte[] BuildMoov(
    string sampleEntryType,
    int width,
    int height,
    IReadOnlyList<byte[]> sampleEntryChildren,
    IReadOnlyList<int> sampleSizes,
    IReadOnlyList<uint> durations,
    uint firstSampleOffset,
    bool repeat
  ) {
    var total = 0UL;
    foreach (var duration in durations)
      total += duration;

    var mvhd = new byte[100];
    BinaryPrimitives.WriteUInt32BigEndian(mvhd.AsSpan(12), Timescale);
    BinaryPrimitives.WriteUInt32BigEndian(mvhd.AsSpan(16), checked((uint)total));
    BinaryPrimitives.WriteUInt32BigEndian(mvhd.AsSpan(20), 0x00010000); // rate 1.0
    BinaryPrimitives.WriteUInt16BigEndian(mvhd.AsSpan(24), 0x0100);     // volume 1.0
    _WriteUnityMatrix(mvhd, 36);
    BinaryPrimitives.WriteUInt32BigEndian(mvhd.AsSpan(96), 2);          // next_track_ID

    var tkhd = new byte[84];
    tkhd[3] = 3; // enabled, in movie
    BinaryPrimitives.WriteUInt32BigEndian(tkhd.AsSpan(12), 1); // track_ID
    BinaryPrimitives.WriteUInt32BigEndian(tkhd.AsSpan(20), checked((uint)total));
    _WriteUnityMatrix(tkhd, 40);
    BinaryPrimitives.WriteUInt32BigEndian(tkhd.AsSpan(76), checked((uint)width << 16));
    BinaryPrimitives.WriteUInt32BigEndian(tkhd.AsSpan(80), checked((uint)height << 16));

    var mdhd = new byte[24];
    BinaryPrimitives.WriteUInt32BigEndian(mdhd.AsSpan(12), Timescale);
    BinaryPrimitives.WriteUInt32BigEndian(mdhd.AsSpan(16), checked((uint)total));
    BinaryPrimitives.WriteUInt16BigEndian(mdhd.AsSpan(20), 0x55C4); // language "und"

    var hdlrName = Encoding.ASCII.GetBytes("image sequence\0");
    var hdlr = new byte[24 + hdlrName.Length];
    Encoding.ASCII.GetBytes("pict", 0, 4, hdlr, 8);
    hdlrName.CopyTo(hdlr, 24);

    var vmhd = new byte[12];
    vmhd[3] = 1;
    var dref = new byte[8 + 12];
    BinaryPrimitives.WriteUInt32BigEndian(dref.AsSpan(4), 1);
    _Box("url ", [0, 0, 0, 1]).CopyTo(dref, 8);
    var dinf = _Box("dinf", _Box("dref", dref));

    var entry = new MemoryStream();
    var fixedPart = new byte[78];
    BinaryPrimitives.WriteUInt16BigEndian(fixedPart.AsSpan(6), 1); // data_reference_index
    BinaryPrimitives.WriteUInt16BigEndian(fixedPart.AsSpan(24), checked((ushort)width));
    BinaryPrimitives.WriteUInt16BigEndian(fixedPart.AsSpan(26), checked((ushort)height));
    BinaryPrimitives.WriteUInt32BigEndian(fixedPart.AsSpan(28), 0x00480000); // 72 dpi
    BinaryPrimitives.WriteUInt32BigEndian(fixedPart.AsSpan(32), 0x00480000);
    BinaryPrimitives.WriteUInt16BigEndian(fixedPart.AsSpan(40), 1);          // frame_count
    BinaryPrimitives.WriteUInt16BigEndian(fixedPart.AsSpan(74), 0x0018);     // depth
    BinaryPrimitives.WriteInt16BigEndian(fixedPart.AsSpan(76), -1);          // pre_defined
    entry.Write(fixedPart);
    foreach (var child in sampleEntryChildren)
      entry.Write(child);
    var stsd = new byte[8];
    BinaryPrimitives.WriteUInt32BigEndian(stsd.AsSpan(4), 1);
    var stsdBox = _Box("stsd", [.. stsd, .. _Box(sampleEntryType, entry.ToArray())]);

    // stts: runs of equal durations.
    var runs = new List<(uint Count, uint Delta)>();
    foreach (var duration in durations)
      if (runs.Count > 0 && runs[^1].Delta == duration)
        runs[^1] = (runs[^1].Count + 1, duration);
      else
        runs.Add((1, duration));
    var stts = new byte[8 + 8 * runs.Count];
    BinaryPrimitives.WriteUInt32BigEndian(stts.AsSpan(4), (uint)runs.Count);
    for (var i = 0; i < runs.Count; ++i) {
      BinaryPrimitives.WriteUInt32BigEndian(stts.AsSpan(8 + 8 * i), runs[i].Count);
      BinaryPrimitives.WriteUInt32BigEndian(stts.AsSpan(12 + 8 * i), runs[i].Delta);
    }

    var stsc = new byte[8 + 12];
    BinaryPrimitives.WriteUInt32BigEndian(stsc.AsSpan(4), 1);
    BinaryPrimitives.WriteUInt32BigEndian(stsc.AsSpan(8), 1);
    BinaryPrimitives.WriteUInt32BigEndian(stsc.AsSpan(12), (uint)sampleSizes.Count);
    BinaryPrimitives.WriteUInt32BigEndian(stsc.AsSpan(16), 1);

    var stsz = new byte[12 + 4 * sampleSizes.Count];
    BinaryPrimitives.WriteUInt32BigEndian(stsz.AsSpan(8), (uint)sampleSizes.Count);
    for (var i = 0; i < sampleSizes.Count; ++i)
      BinaryPrimitives.WriteUInt32BigEndian(stsz.AsSpan(12 + 4 * i), (uint)sampleSizes[i]);

    var stco = new byte[12];
    BinaryPrimitives.WriteUInt32BigEndian(stco.AsSpan(4), 1);
    BinaryPrimitives.WriteUInt32BigEndian(stco.AsSpan(8), firstSampleOffset);

    var stbl = _Box("stbl", [.. stsdBox, .. _Box("stts", stts), .. _Box("stsc", stsc), .. _Box("stsz", stsz), .. _Box("stco", stco)]);
    var minf = _Box("minf", [.. _Box("vmhd", vmhd), .. dinf, .. stbl]);
    var mdia = _Box("mdia", [.. _Box("mdhd", mdhd), .. _Box("hdlr", hdlr), .. minf]);

    var trakChildren = new List<byte>(_Box("tkhd", tkhd));
    if (repeat) {
      // One edit spanning the whole track, flagged to repeat (ISO/IEC 23008-12 7.2.3.2).
      var elst = new byte[8 + 12];
      elst[3] = 1;
      BinaryPrimitives.WriteUInt32BigEndian(elst.AsSpan(4), 1);
      BinaryPrimitives.WriteUInt32BigEndian(elst.AsSpan(8), checked((uint)total));
      BinaryPrimitives.WriteUInt32BigEndian(elst.AsSpan(12), 0);
      BinaryPrimitives.WriteUInt32BigEndian(elst.AsSpan(16), 0x00010000);
      trakChildren.AddRange(_Box("edts", _Box("elst", elst)));
    }
    trakChildren.AddRange(mdia);

    return _Box("moov", [.. _Box("mvhd", mvhd), .. _Box("trak", [.. trakChildren])]);
  }

  private static void _WriteUnityMatrix(byte[] buffer, int at) {
    BinaryPrimitives.WriteUInt32BigEndian(buffer.AsSpan(at), 0x00010000);
    BinaryPrimitives.WriteUInt32BigEndian(buffer.AsSpan(at + 16), 0x00010000);
    BinaryPrimitives.WriteUInt32BigEndian(buffer.AsSpan(at + 32), 0x40000000);
  }

  private static byte[] _Box(string type, byte[] payload) {
    var result = new byte[8 + payload.Length];
    BinaryPrimitives.WriteUInt32BigEndian(result, checked((uint)result.Length));
    Encoding.ASCII.GetBytes(type, 0, 4, result, 4);
    payload.CopyTo(result, 8);
    return result;
  }
}
