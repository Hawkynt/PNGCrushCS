using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace FileFormat.Heif;

/// <summary>One visual track of an image sequence, its samples back to back in the file.</summary>
/// <param name="SampleEntryType">The sample entry, such as <c>hvc1</c> or <c>av01</c>.</param>
/// <param name="SampleEntryChildren">Boxes appended to the VisualSampleEntry, configuration record first.</param>
/// <param name="SampleSizes">Each sample's size, in decoding order.</param>
/// <param name="FirstSampleOffset">The absolute file offset of the first sample.</param>
/// <param name="Handler">The handler type: <c>pict</c>, or <c>auxv</c> for an auxiliary track such as alpha.</param>
/// <param name="AuxiliaryFor">The track this one is auxiliary to, 0 for none.</param>
/// <param name="Meta">A whole <c>meta</c> box for the track, which carries its Exif and XMP.</param>
internal sealed record IsoBmffTrackLayout(
  string SampleEntryType,
  IReadOnlyList<byte[]> SampleEntryChildren,
  IReadOnlyList<int> SampleSizes,
  uint FirstSampleOffset,
  string Handler = "pict",
  uint AuxiliaryFor = 0,
  byte[]? Meta = null
);

/// <summary>
/// Builds the <c>moov</c> box of an image sequence: visual tracks whose samples sit back to back
/// in a single chunk each, as ISO/IEC 14496-12 clause 8 lays it out and ISO/IEC 23008-12 clause 7
/// (HEIF, and AVIF on top of it) constrains it.
/// </summary>
internal static class IsoBmffTrackWriter {

  /// <summary>The media timescale: durations are written in milliseconds.</summary>
  internal const uint Timescale = 1000;

  /// <param name="durations">Each sample's duration in milliseconds, the same for every track.</param>
  /// <param name="tracks">The tracks; the first one gets track ID 1, the next one 2, and so on.</param>
  /// <param name="playCount">How often the sequence plays, 0 for endlessly; <c>null</c> writes no edit list.</param>
  internal static byte[] BuildMoov(
    int width,
    int height,
    IReadOnlyList<uint> durations,
    IReadOnlyList<IsoBmffTrackLayout> tracks,
    int? playCount = null
  ) {
    var total = 0UL;
    foreach (var duration in durations)
      total += duration;

    // An edit list over nothing has no meaning, so a sequence without durations gets none.
    if (total == 0)
      playCount = null;
    var played = total * (ulong)(playCount ?? 1);
    if (total >= uint.MaxValue || played >= uint.MaxValue)
      throw new NotSupportedException("ISOBMFF: the image sequence plays longer than 32 bits of milliseconds hold.");
    var presentation = playCount == 0 ? uint.MaxValue : (uint)played;

    var mvhd = new byte[100];
    BinaryPrimitives.WriteUInt32BigEndian(mvhd.AsSpan(12), Timescale);
    BinaryPrimitives.WriteUInt32BigEndian(mvhd.AsSpan(16), presentation);
    BinaryPrimitives.WriteUInt32BigEndian(mvhd.AsSpan(20), 0x00010000); // rate 1.0
    BinaryPrimitives.WriteUInt16BigEndian(mvhd.AsSpan(24), 0x0100);     // volume 1.0
    _WriteUnityMatrix(mvhd, 36);
    BinaryPrimitives.WriteUInt32BigEndian(mvhd.AsSpan(96), (uint)tracks.Count + 1); // next_track_ID

    var moov = new List<byte>(_Box("mvhd", mvhd));
    for (var i = 0; i < tracks.Count; ++i)
      moov.AddRange(_BuildTrack((uint)i + 1, width, height, durations, (uint)total, presentation, playCount, tracks[i]));
    return _Box("moov", [.. moov]);
  }

  private static byte[] _BuildTrack(
    uint trackId,
    int width,
    int height,
    IReadOnlyList<uint> durations,
    uint total,
    uint presentation,
    int? playCount,
    IsoBmffTrackLayout track
  ) {
    var sampleSizes = track.SampleSizes;
    var tkhd = new byte[84];
    tkhd[3] = (byte)(track.AuxiliaryFor == 0 ? 3 : 1); // enabled, and in the movie unless auxiliary
    BinaryPrimitives.WriteUInt32BigEndian(tkhd.AsSpan(12), trackId);
    BinaryPrimitives.WriteUInt32BigEndian(tkhd.AsSpan(20), presentation);
    _WriteUnityMatrix(tkhd, 40);
    BinaryPrimitives.WriteUInt32BigEndian(tkhd.AsSpan(76), checked((uint)width << 16));
    BinaryPrimitives.WriteUInt32BigEndian(tkhd.AsSpan(80), checked((uint)height << 16));

    var mdhd = new byte[24];
    BinaryPrimitives.WriteUInt32BigEndian(mdhd.AsSpan(12), Timescale);
    BinaryPrimitives.WriteUInt32BigEndian(mdhd.AsSpan(16), total);
    BinaryPrimitives.WriteUInt16BigEndian(mdhd.AsSpan(20), 0x55C4); // language "und"

    var hdlrName = Encoding.ASCII.GetBytes("image sequence\0");
    var hdlr = new byte[24 + hdlrName.Length];
    Encoding.ASCII.GetBytes(track.Handler, 0, 4, hdlr, 8);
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
    foreach (var child in track.SampleEntryChildren)
      entry.Write(child);
    var stsd = new byte[8];
    BinaryPrimitives.WriteUInt32BigEndian(stsd.AsSpan(4), 1);
    var stsdBox = _Box("stsd", [.. stsd, .. _Box(track.SampleEntryType, entry.ToArray())]);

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
    BinaryPrimitives.WriteUInt32BigEndian(stco.AsSpan(8), track.FirstSampleOffset);

    var stbl = _Box("stbl", [.. stsdBox, .. _Box("stts", stts), .. _Box("stsc", stsc), .. _Box("stsz", stsz), .. _Box("stco", stco)]);
    var minf = _Box("minf", [.. _Box("vmhd", vmhd), .. dinf, .. stbl]);
    var mdia = _Box("mdia", [.. _Box("mdhd", mdhd), .. _Box("hdlr", hdlr), .. minf]);

    var trakChildren = new List<byte>(_Box("tkhd", tkhd));
    if (track.AuxiliaryFor != 0) {
      var reference = new byte[4];
      BinaryPrimitives.WriteUInt32BigEndian(reference, track.AuxiliaryFor);
      trakChildren.AddRange(_Box("tref", _Box("auxl", reference)));
    }

    if (playCount != null) {
      // One edit spanning the whole track; flagged to repeat, it plays until the track's duration is
      // used up (ISO/IEC 23008-12 7.2.3.2).
      var elst = new byte[8 + 12];
      elst[3] = (byte)(playCount == 1 ? 0 : 1);
      BinaryPrimitives.WriteUInt32BigEndian(elst.AsSpan(4), 1);
      BinaryPrimitives.WriteUInt32BigEndian(elst.AsSpan(8), total);
      BinaryPrimitives.WriteUInt32BigEndian(elst.AsSpan(12), 0);
      BinaryPrimitives.WriteUInt32BigEndian(elst.AsSpan(16), 0x00010000);
      trakChildren.AddRange(_Box("edts", _Box("elst", elst)));
    }

    if (track.Meta != null)
      trakChildren.AddRange(track.Meta);
    trakChildren.AddRange(mdia);

    return _Box("trak", [.. trakChildren]);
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
