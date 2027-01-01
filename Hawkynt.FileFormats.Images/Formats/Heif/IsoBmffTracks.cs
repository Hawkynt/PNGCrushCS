using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace FileFormat.Heif;

/// <summary>One sample of a track: where its bytes are, how long it shows, whether it is a sync sample.</summary>
internal readonly record struct IsoBmffSample(int Offset, int Size, uint Duration, bool IsSync);

/// <summary>A visual track of an ISO base media file, as an image sequence needs it.</summary>
/// <param name="TrackId">tkhd's track_ID.</param>
/// <param name="Handler">hdlr's handler_type: <c>pict</c> for HEIF/AVIF image sequences, <c>vide</c>, or <c>auxv</c>.</param>
/// <param name="SampleEntry">The first sample entry's type, such as <c>hvc1</c>, <c>avc1</c> or <c>av01</c>.</param>
/// <param name="SampleEntryChildren">The sample entry's child boxes, by type (hvcC, avcC, av1C, colr, auxi...).</param>
/// <param name="ColourBoxes">Every <c>colr</c> box of the sample entry: one may state code points and another an ICC profile.</param>
/// <param name="AuxiliaryFor">Track IDs this track's <c>auxl</c> track reference names.</param>
/// <param name="PremultipliedBy">Track IDs its <c>prem</c> track reference names: the alpha its colours are multiplied by.</param>
/// <param name="PlayCount">How often the edit list plays the track, 0 for endlessly; <c>null</c> without an edit list.</param>
/// <param name="Meta">The payload of the track's own <c>meta</c> box, which holds its Exif and XMP.</param>
internal sealed record IsoBmffTrack(
  uint TrackId,
  string Handler,
  string SampleEntry,
  int Width,
  int Height,
  uint Timescale,
  IReadOnlyDictionary<string, byte[]> SampleEntryChildren,
  IReadOnlyList<byte[]> ColourBoxes,
  IReadOnlyList<IsoBmffSample> Samples,
  IReadOnlyList<uint> AuxiliaryFor,
  IReadOnlyList<uint> PremultipliedBy,
  int? PlayCount,
  byte[]? Meta
);

/// <summary>
/// Reads the tracks of an ISO/IEC 14496-12 file: <c>moov/trak</c>, the sample description and the
/// sample tables (<c>stts</c>, <c>stsc</c>, <c>stsz</c>/<c>stz2</c>, <c>stco</c>/<c>co64</c>,
/// <c>stss</c>) that place every sample in the file.
/// </summary>
/// <remarks>
/// This is what HEIF image sequences (ISO/IEC 23008-12 clause 7, brand <c>msf1</c>) and AVIF image
/// sequences (<c>avis</c>) add on top of the still-image <c>meta</c> box; both formats read their
/// frames through it. The layout of the boxes follows ISO/IEC 14496-12 clause 8; which of them a
/// sequence reader must honour follows libheif's <c>libheif/sequences/</c> and libavif's
/// <c>src/read.c</c>. Every count is checked against the bytes its table actually holds and every
/// sample against the file before anything is allocated for it.
/// </remarks>
internal static class IsoBmffTracks {

  private const int _VISUAL_SAMPLE_ENTRY_SIZE = 78;

  /// <summary>Reads every track of the file's <c>moov</c> box; an empty list when there is none.</summary>
  internal static IReadOnlyList<IsoBmffTrack> Read(byte[] file) {
    var result = new List<IsoBmffTrack>();
    foreach (var (type, start, end) in _Children(file, 0, file.Length)) {
      if (type != "moov")
        continue;
      foreach (var (childType, childStart, childEnd) in _Children(file, start, end))
        if (childType == "trak" && _ReadTrack(file, childStart, childEnd) is { } track)
          result.Add(track);
      break;
    }
    return result;
  }

  private static IsoBmffTrack? _ReadTrack(byte[] file, int start, int end) {
    uint trackId = 0;
    var handler = string.Empty;
    uint timescale = 0;
    var auxiliaryFor = new List<uint>();
    var premultipliedBy = new List<uint>();
    var trackDuration = 0UL;
    var segmentDuration = 0UL;
    bool? repeats = null;
    byte[]? meta = null;
    (int Start, int End)? stbl = null;

    foreach (var (type, boxStart, boxEnd) in _Children(file, start, end))
      switch (type) {
        case "tkhd": {
          var version = _Byte(file, boxStart, boxEnd);
          trackId = _U32(file, boxStart + (version == 1 ? 20 : 12), boxEnd);
          trackDuration = _Duration(file, boxStart + (version == 1 ? 28 : 20), boxEnd, version);
          break;
        }

        case "tref":
          foreach (var (refType, refStart, refEnd) in _Children(file, boxStart, boxEnd))
            if ((refType == "auxl" ? auxiliaryFor : refType == "prem" ? premultipliedBy : null) is { } references)
              for (var at = refStart; at + 4 <= refEnd; at += 4)
                references.Add(_U32(file, at, refEnd));
          break;

        case "edts":
          // An edit list whose flags say "repeat" plays its one edit until the track's duration is
          // used up (ISO/IEC 23008-12 7.2.3.2).
          foreach (var (editType, editStart, editEnd) in _Children(file, boxStart, boxEnd))
            if (editType == "elst" && _U32(file, editStart + 4, editEnd) != 0) {
              repeats = (file[editStart + 3] & 1) != 0;
              segmentDuration = _Duration(file, editStart + 8, editEnd, _Byte(file, editStart, editEnd));
            }
          break;

        case "meta":
          meta = file.AsSpan(boxStart, boxEnd - boxStart).ToArray();
          break;

        case "mdia":
          foreach (var (mediaType, mediaStart, mediaEnd) in _Children(file, boxStart, boxEnd))
            switch (mediaType) {
              case "mdhd": {
                var version = _Byte(file, mediaStart, mediaEnd);
                timescale = _U32(file, mediaStart + (version == 1 ? 20 : 12), mediaEnd);
                break;
              }
              case "hdlr":
                handler = _FourCc(file, mediaStart + 8, mediaEnd);
                break;
              case "minf":
                foreach (var (infoType, infoStart, infoEnd) in _Children(file, mediaStart, mediaEnd))
                  if (infoType == "stbl")
                    stbl = (infoStart, infoEnd);
                break;
            }
          break;
      }

    if (stbl == null || handler is not ("pict" or "vide" or "auxv"))
      return null;

    return _ReadSampleTable(file, stbl.Value.Start, stbl.Value.End, trackId, handler, timescale) with {
      AuxiliaryFor = auxiliaryFor,
      PremultipliedBy = premultipliedBy,
      PlayCount = _PlayCount(repeats, trackDuration, segmentDuration),
      Meta = meta,
    };
  }

  /// <summary>How often an edit list plays its track: 0 for endlessly, <c>null</c> where nothing says so.</summary>
  private static int? _PlayCount(bool? repeats, ulong trackDuration, ulong segmentDuration) {
    if (repeats is not { } repeating)
      return null;
    if (!repeating)
      return 1;
    if (trackDuration == ulong.MaxValue)
      return 0;
    if (trackDuration == 0 || segmentDuration == 0)
      return null;

    var plays = trackDuration / segmentDuration + (trackDuration % segmentDuration != 0 ? 1UL : 0);
    return plays > int.MaxValue ? 0 : (int)plays;
  }

  private static IsoBmffTrack _ReadSampleTable(
    byte[] file,
    int start,
    int end,
    uint trackId,
    string handler,
    uint timescale
  ) {
    var entry = string.Empty;
    var width = 0;
    var height = 0;
    var children = new Dictionary<string, byte[]>(StringComparer.Ordinal);
    var colourBoxes = new List<byte[]>();
    uint[]? durations = null;
    (uint First, uint PerChunk)[]? chunkRuns = null;
    uint[]? sizes = null;
    ulong[]? chunkOffsets = null;
    HashSet<uint>? sync = null;

    foreach (var (type, boxStart, boxEnd) in _Children(file, start, end))
      switch (type) {
        case "stsd": {
          var count = _U32(file, boxStart + 4, boxEnd);
          if (count == 0)
            throw new InvalidDataException($"ISOBMFF: track {trackId} has an empty sample description.");
          foreach (var (entryType, entryStart, entryEnd) in _Children(file, boxStart + 8, boxEnd)) {
            entry = entryType;
            if (entryEnd - entryStart < _VISUAL_SAMPLE_ENTRY_SIZE)
              throw new InvalidDataException($"ISOBMFF: track {trackId}'s '{entryType}' sample entry is truncated.");
            width = BinaryPrimitives.ReadUInt16BigEndian(file.AsSpan(entryStart + 24));
            height = BinaryPrimitives.ReadUInt16BigEndian(file.AsSpan(entryStart + 26));
            foreach (var (childType, childStart, childEnd) in _Children(file, entryStart + _VISUAL_SAMPLE_ENTRY_SIZE, entryEnd)) {
              var payload = file.AsSpan(childStart, childEnd - childStart).ToArray();
              children.TryAdd(childType, payload);
              if (childType == "colr")
                colourBoxes.Add(payload);
            }
            break;
          }
          break;
        }

        case "stts": {
          var count = _TableCount(file, boxStart, boxEnd, 8, "stts");
          var list = new List<uint>();
          for (var i = 0; i < count; ++i) {
            var sampleCount = _U32(file, boxStart + 8 + 8 * i, boxEnd);
            var delta = _U32(file, boxStart + 12 + 8 * i, boxEnd);
            // Durations are only kept for samples that exist; stsz bounds those below.
            for (uint s = 0; s < sampleCount && list.Count < 1 << 20; ++s)
              list.Add(delta);
          }
          durations = [.. list];
          break;
        }

        case "stsc": {
          var count = _TableCount(file, boxStart, boxEnd, 12, "stsc");
          chunkRuns = new (uint, uint)[count];
          for (var i = 0; i < count; ++i)
            chunkRuns[i] = (_U32(file, boxStart + 8 + 12 * i, boxEnd), _U32(file, boxStart + 12 + 12 * i, boxEnd));
          break;
        }

        case "stsz": {
          var constant = _U32(file, boxStart + 4, boxEnd);
          var count = _U32(file, boxStart + 8, boxEnd);
          if (constant != 0) {
            // Every sample is in the file, so a constant size bounds how many there can be.
            if (count > (ulong)file.Length / constant)
              throw new InvalidDataException($"ISOBMFF: track {trackId} claims {count} samples of {constant} bytes.");
            sizes = new uint[count];
            Array.Fill(sizes, constant);
          } else {
            var listed = _TableCount(file, boxStart + 4, boxEnd, 4, "stsz");
            sizes = new uint[listed];
            for (var i = 0; i < listed; ++i)
              sizes[i] = _U32(file, boxStart + 12 + 4 * i, boxEnd);
          }
          break;
        }

        case "stz2": {
          var fieldSize = _Byte(file, boxStart + 7, boxEnd);
          var count = _U32(file, boxStart + 8, boxEnd);
          if (fieldSize is not (4 or 8 or 16) || count > (ulong)(boxEnd - boxStart - 12) * 8 / fieldSize)
            throw new InvalidDataException($"ISOBMFF: track {trackId}'s stz2 cannot hold {count} samples.");
          sizes = new uint[count];
          for (var i = 0; i < count; ++i)
            sizes[i] = fieldSize switch {
              4 => (uint)((file[boxStart + 12 + i / 2] >> (i % 2 == 0 ? 4 : 0)) & 0xF),
              8 => file[boxStart + 12 + i],
              _ => BinaryPrimitives.ReadUInt16BigEndian(file.AsSpan(boxStart + 12 + 2 * i)),
            };
          break;
        }

        case "stco": {
          var count = _TableCount(file, boxStart, boxEnd, 4, "stco");
          chunkOffsets = new ulong[count];
          for (var i = 0; i < count; ++i)
            chunkOffsets[i] = _U32(file, boxStart + 8 + 4 * i, boxEnd);
          break;
        }

        case "co64": {
          var count = _TableCount(file, boxStart, boxEnd, 8, "co64");
          chunkOffsets = new ulong[count];
          for (var i = 0; i < count; ++i)
            chunkOffsets[i] = BinaryPrimitives.ReadUInt64BigEndian(file.AsSpan(boxStart + 8 + 8 * i));
          break;
        }

        case "stss": {
          var count = _TableCount(file, boxStart, boxEnd, 4, "stss");
          sync = [];
          for (var i = 0; i < count; ++i)
            sync.Add(_U32(file, boxStart + 8 + 4 * i, boxEnd));
          break;
        }
      }

    if (sizes == null || chunkOffsets == null || chunkRuns == null)
      throw new InvalidDataException($"ISOBMFF: track {trackId} lacks a sample size, chunk offset or sample-to-chunk table.");

    var samples = new List<IsoBmffSample>(sizes.Length);
    var sample = 0;
    for (var run = 0; run < chunkRuns.Length && sample < sizes.Length; ++run) {
      var (first, perChunk) = chunkRuns[run];
      var lastChunk = run + 1 < chunkRuns.Length ? chunkRuns[run + 1].First - 1 : (uint)chunkOffsets.Length;
      if (first == 0 || lastChunk > chunkOffsets.Length || (run + 1 < chunkRuns.Length && chunkRuns[run + 1].First <= first))
        throw new InvalidDataException($"ISOBMFF: track {trackId}'s sample-to-chunk table is out of order.");

      for (var chunk = first; chunk <= lastChunk && sample < sizes.Length; ++chunk) {
        var offset = chunkOffsets[chunk - 1];
        for (uint i = 0; i < perChunk && sample < sizes.Length; ++i, ++sample) {
          var size = sizes[sample];
          if (offset > (ulong)file.Length || size > (ulong)file.Length - offset)
            throw new InvalidDataException($"ISOBMFF: track {trackId}'s sample {sample + 1} lies outside the file.");
          var duration = durations != null && sample < durations.Length ? durations[sample] : 0;
          var isSync = sync == null || sync.Contains((uint)sample + 1);
          samples.Add(new((int)offset, (int)size, duration, isSync));
          offset += size;
        }
      }
    }

    if (samples.Count != sizes.Length)
      throw new InvalidDataException(
        $"ISOBMFF: track {trackId}'s chunks hold {samples.Count} of its {sizes.Length} samples.");

    return new(trackId, handler, entry, width, height, timescale, children, colourBoxes, samples, [], [], null, null);
  }

  /// <summary>A FullBox table's entry count, checked against the bytes the box has for its entries.</summary>
  private static int _TableCount(byte[] file, int start, int end, int entrySize, string name) {
    var count = _U32(file, start + 4, end);
    if (count > (uint)Math.Max(0, end - start - 8) / (uint)entrySize)
      throw new InvalidDataException($"ISOBMFF: {name} declares {count} entries but has room for fewer.");
    return (int)count;
  }

  /// <summary>The child boxes in [start, end), as (type, payload start, payload end).</summary>
  private static List<(string Type, int Start, int End)> _Children(byte[] file, int start, int end) {
    var result = new List<(string, int, int)>();
    var at = start;
    while (end - at >= 8) {
      ulong size = BinaryPrimitives.ReadUInt32BigEndian(file.AsSpan(at));
      var type = Encoding.ASCII.GetString(file, at + 4, 4);
      var header = 8;
      if (size == 1) {
        if (end - at < 16)
          throw new InvalidDataException($"ISOBMFF: extended-size box '{type}' is truncated.");
        size = BinaryPrimitives.ReadUInt64BigEndian(file.AsSpan(at + 8));
        header = 16;
      } else if (size == 0)
        size = (ulong)(end - at);

      if (size < (ulong)header || size > (ulong)(end - at))
        throw new InvalidDataException($"ISOBMFF: box '{type}' states invalid size {size} at offset {at}.");

      result.Add((type, at + header, at + (int)size));
      at += (int)size;
    }
    return result;
  }

  private static byte _Byte(byte[] file, int at, int end)
    => at < end ? file[at] : throw new InvalidDataException("ISOBMFF: a box ends before its fields do.");

  private static uint _U32(byte[] file, int at, int end)
    => at >= 0 && at + 4 <= end
      ? BinaryPrimitives.ReadUInt32BigEndian(file.AsSpan(at))
      : throw new InvalidDataException("ISOBMFF: a box ends inside a 32-bit field.");

  /// <summary>A duration of 32 or, in a box of version 1, 64 bits; all ones, "indefinite", reads as the largest number.</summary>
  private static ulong _Duration(byte[] file, int at, int end, int version) {
    var high = _U32(file, at, end);
    if (version != 1)
      return high == uint.MaxValue ? ulong.MaxValue : high;
    return (ulong)high << 32 | _U32(file, at + 4, end);
  }

  private static string _FourCc(byte[] file, int at, int end)
    => at >= 0 && at + 4 <= end
      ? Encoding.ASCII.GetString(file, at, 4)
      : throw new InvalidDataException("ISOBMFF: a box ends inside a four-character code.");
}
