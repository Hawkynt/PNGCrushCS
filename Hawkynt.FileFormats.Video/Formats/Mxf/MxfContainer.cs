using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FileFormat.Codecs.JpegXs;
using FileFormat.Core;
using FileFormat.JpegXs;

namespace FileFormat.Mxf;

/// <summary>
/// A Material eXchange Format (<c>.mxf</c>, SMPTE ST 377-1) file: KLV-coded partitions holding header
/// metadata, index tables and generic-container essence.
/// </summary>
/// <remarks>
/// Opening a file walks every KLV once: BER lengths, an optional run-in before the header partition
/// (anything shorter than 64 KiB), header, body and footer partitions in any status, the primer pack,
/// every header metadata set, every index table segment and the random index pack. Header metadata
/// read from several partitions is reconciled the way FFmpeg does it — a set from a footer outranks one
/// from a complete partition, which outranks a closed one, which outranks an open one — so an open,
/// incomplete header written by a recorder still in progress is used where nothing better exists.
/// <para/>
/// Streams are the material package's tracks, resolved through their source clips to the file package
/// track that names the essence (track number, essence descriptor, essence container data). OP1a, OP1b,
/// OP2a, OP3a and OP-Atom all resolve the same way; the material package's edit decisions of OP2/OP3
/// (several source clips in one sequence) are not applied — every file package's essence is demuxed in
/// storage order. Timecode tracks become <c>timecode</c> metadata. Essence elements no track claims are
/// carried as streams of their own named "unreferenced essence" rather than dropped.
/// <para/>
/// Codecs are named from the picture essence coding or sound compression label, falling back on the
/// essence container label, with the label itself in <see cref="MediaStreamInfo.CodecId"/> as its
/// <c>urn:smpte:ul:</c> text form: MPEG-2 (ST 381, D-10 ST 386), AVC (ST 381-3), DV (ST 383), JPEG 2000
/// (ST 422), VC-3/DNxHD (ST 2019-4), ProRes (RDD 44/36), VC-1, FFV1, uncompressed 4:2:2 (ST 384) and
/// PCM/AES3/BWF sound (ST 382). D-10's eight-channel AES3 sound element is unpacked to little-endian PCM
/// as FFmpeg unpacks it. RDD 54 ARRIRAW labels identify the packed and HDE coding modes and their
/// picture-start padding; RDD 55 metadata is not interpreted here. Sony X-OCN ST/LT/XT and Sony RAW SQ
/// coding labels are identified by name, retaining their original UL in the codec identity; unknown
/// X-OCN quality levels are not guessed. Sony RAW and unknown labels are carried as opaque packets.
/// <para/>
/// Frame-wrapped essence is one packet per element. Clip-wrapped essence is cut into edit units by its
/// index table (constant or variable edit-unit byte count), and PCM by sample arithmetic when it has
/// none. Video timestamps come from the index table's temporal offsets exactly as FFmpeg derives them
/// (long-GOP DTS starting at minus the largest offset). Encrypted essence (SMPTE ST 429-6, as in
/// encrypted DCPs) is recognised and refused by name when its packets are asked for.
/// <para/>
/// Converted from FFmpeg's LGPL-2.1-or-later <c>libavformat/mxfdec.c</c> and <c>mxf.c</c>; see
/// <c>THIRD-PARTY-NOTICE.FFmpeg-MXF.txt</c>.
/// </remarks>
[FormatDetectionPriority(50)]
[FormatMimeType("application/mxf")]
public sealed class MxfContainer : IVideoContainerReader<MxfContainer> {

  /// <summary>SMPTE ST 377-1 §6.5: a run-in is shorter than 64 KiB.</summary>
  private const int _MAX_RUN_IN = 65536;

  /// <summary>ST 331 D-10 sound element: four header bytes, then eight 32-bit AES3 sub-frames per sample.</summary>
  private const int _D10_AES3_HEADER = 4;
  private const int _D10_AES3_CHANNELS = 8;

  private readonly MxfTrack[] _tracks;
  private readonly MediaStreamInfo[] _streams;
  private readonly MxfElement[] _elements;
  private readonly MxfPartition[] _partitions;
  private readonly Dictionary<uint, MxfIndexSegment[]> _indexTables;
  private readonly VideoMetadata _metadata;

  private MxfContainer(
    ReadOnlyMemory<byte> data,
    int runIn,
    MxfPartition[] partitions,
    MxfTrack[] tracks,
    MxfElement[] elements,
    Dictionary<uint, MxfIndexSegment[]> indexTables,
    VideoMetadata metadata,
    string operationalPattern,
    bool truncated,
    bool hasRandomIndexPack,
    string? timecode) {
    this.Data = data;
    this.RunInLength = runIn;
    this._partitions = partitions;
    this._tracks = tracks;
    this._streams = [.. tracks.Select(static t => t.Info)];
    this._elements = elements;
    this._indexTables = indexTables;
    this._metadata = metadata;
    this.OperationalPattern = operationalPattern;
    this.IsTruncated = truncated;
    this.HasRandomIndexPack = hasRandomIndexPack;
    this.StartTimecode = timecode;
  }

  /// <summary>The bytes of the file, run-in included.</summary>
  public ReadOnlyMemory<byte> Data { get; }

  /// <summary>How many bytes precede the header partition pack (SMPTE ST 377-1 run-in), usually zero.</summary>
  public int RunInLength { get; }

  /// <summary>The operational pattern the header partition states: <c>OP1a</c>, <c>OP1b</c>, …, <c>OPAtom</c>, or the label.</summary>
  public string OperationalPattern { get; }

  /// <summary>Whether the file ends inside a KLV — a growing file still being written, or a cut copy.</summary>
  public bool IsTruncated { get; }

  /// <summary>Whether a footer partition was found and every partition is closed and complete.</summary>
  public bool IsClosedAndComplete
    => this._partitions.Any(static p => p.Kind == MxfLabels.PartitionFooter)
       && this._partitions.All(static p => p.IsClosed && p.IsComplete);

  /// <summary>Whether a random index pack ends the file.</summary>
  public bool HasRandomIndexPack { get; }

  /// <summary>The start timecode of the material package's timecode track, as <c>hh:mm:ss:ff</c> (<c>;</c> for drop frame).</summary>
  public string? StartTimecode { get; }

  /// <summary>The partitions in file order: kind, status, body and index stream ids.</summary>
  public IReadOnlyList<(string Kind, string Status, uint BodySid, uint IndexSid)> Partitions
    => [.. this._partitions.Select(static p => (
      p.Kind switch { MxfLabels.PartitionHeader => "header", MxfLabels.PartitionBody => "body", _ => "footer" },
      p.StatusName, p.BodySid, p.IndexSid))];

  public static string PrimaryExtension => ".mxf";
  public static string[] FileExtensions => [".mxf"];

  /// <summary>A header partition pack key at the start of the data or after a run-in.</summary>
  public static bool? MatchesSignature(ReadOnlySpan<byte> header)
    => _FindHeaderPartition(header) >= 0 ? true : null;

  public static MxfContainer FromSpan(ReadOnlySpan<byte> data) => _Open(data.ToArray());

  public static MxfContainer FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return _Open(data);
  }

  public static MxfContainer FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    if (!file.Exists)
      throw new FileNotFoundException("MXF file not found.", file.FullName);

    return FromBytes(File.ReadAllBytes(file.FullName));
  }

  public static IReadOnlyList<MediaStreamInfo> Streams(MxfContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    return container._streams;
  }

  public static VideoMetadata Metadata(MxfContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    return container._metadata;
  }

  /// <summary>Walks every essence element in storage order, cutting clip-wrapped essence into edit units.</summary>
  /// <exception cref="NotSupportedException">An element is encrypted essence (SMPTE ST 429-6).</exception>
  public static IEnumerable<CodedPacket> ReadPackets(MxfContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    return container._Walk(0, -1);
  }

  public static IEnumerable<CodedPacket> ReadPackets(MxfContainer container, int streamIndex) {
    ArgumentNullException.ThrowIfNull(container);
    if ((uint)streamIndex >= (uint)container._streams.Length)
      throw new ArgumentOutOfRangeException(nameof(streamIndex), streamIndex, "No such MXF stream.");

    return container._Walk(0, streamIndex);
  }

  /// <summary>
  /// Finds, through the index table, the stored edit unit that holds the picture displayed at
  /// <paramref name="editUnit"/> and the key frame decoding has to start from to reach it.
  /// </summary>
  /// <returns>The seek point, or <c>null</c> where the stream has no index table covering that edit unit.</returns>
  public static MxfSeekPoint? Seek(MxfContainer container, int streamIndex, long editUnit) {
    ArgumentNullException.ThrowIfNull(container);
    if ((uint)streamIndex >= (uint)container._streams.Length)
      throw new ArgumentOutOfRangeException(nameof(streamIndex), streamIndex, "No such MXF stream.");

    return container._Seek(container._tracks[streamIndex], editUnit);
  }

  /// <summary>
  /// The packets of one stream from the key frame <see cref="Seek"/> names onwards, found by the byte
  /// offset the index table gives rather than by walking from the start of the file.
  /// </summary>
  /// <exception cref="InvalidDataException">The stream has no index entry for that edit unit, or the index points at no essence element of it.</exception>
  public static IEnumerable<CodedPacket> ReadPacketsFrom(MxfContainer container, int streamIndex, long editUnit) {
    if (Seek(container, streamIndex, editUnit) is not { } point)
      throw new InvalidDataException($"MXF stream {streamIndex} has no index table entry for edit unit {editUnit}.");

    var at = Array.FindIndex(container._elements, e => e.KeyOffset == point.KeyFrameFileOffset);
    if (at < 0)
      throw new InvalidDataException(
        $"The MXF index points edit unit {point.KeyFrameStoredEditUnit} of stream {streamIndex} at byte "
        + $"{point.KeyFrameFileOffset}, where no essence element of the file starts: the index is damaged.");

    // Earlier elements of the same content package (a system item, another track) precede the indexed
    // one; the walk starts at the indexed element and counts the stream's edit units from there.
    return container._Walk(at, streamIndex, point.KeyFrameStoredEditUnit);
  }

  // ============================================================================================
  // Packets
  // ============================================================================================

  private IEnumerable<CodedPacket> _Walk(int firstElement, int onlyStream, long firstEditUnit = 0) {
    var counters = new long[this._tracks.Length];
    if (onlyStream >= 0)
      counters[onlyStream] = firstEditUnit;
    var ptsTables = new (long[]? Pts, long FirstDts)?[this._tracks.Length];

    for (var e = firstElement; e < this._elements.Length; ++e) {
      var element = this._elements[e];
      var stream = this._StreamOf(element);
      if (stream < 0 || (onlyStream >= 0 && stream != onlyStream))
        continue;

      var track = this._tracks[stream];
      if (element.Encrypted || track.IsEncrypted)
        throw new NotSupportedException(
          $"MXF stream {stream} carries encrypted essence (SMPTE ST 429-6, as in an encrypted DCP). Decrypting it needs "
          + "the key the distributor issues, which a file reader does not have; refusing rather than returning ciphertext as frames.");

      if (track.Wrapping == MxfWrapping.Clip) {
        if (track.IsArriraw)
          throw new NotSupportedException("RDD 54 ARRIRAW must be frame-wrapped, not clip-wrapped.");
        foreach (var packet in this._CutClip(stream, track, element, counters, ptsTables))
          yield return packet;
        continue;
      }

      // A frame cut off by the end of a growing file is not a frame.
      if (element.Truncated)
        continue;

      var data = this.Data.Slice(element.ValueOffset, element.Length);
      if (track.Info.Kind == MediaStreamKind.Audio && element.ItemType == 0x06 && element.ElementType == 0x10)
        data = _UnpackD10Aes3(data.Span, track.Info.Channels, track.Info.BitsPerSample);

      ReadOnlyMemory<byte> padding = default;
      if (track.IsArriraw) {
        if (track.ImageStartOffset < 0 || track.ImageStartOffset >= data.Length)
          throw new InvalidDataException($"MXF ARRIRAW stream {stream} has an invalid ImageStartOffset ({track.ImageStartOffset}) for a {data.Length}-byte picture element.");
        padding = data[..(int)track.ImageStartOffset];
        data = data[(int)track.ImageStartOffset..];
      }

      yield return this._Packet(stream, track, data, counters, ptsTables) with { ContainerPrivateData = padding };
    }
  }

  private CodedPacket _Packet(int stream, MxfTrack track, ReadOnlyMemory<byte> data, long[] counters, (long[]? Pts, long FirstDts)?[] ptsTables) {
    var count = counters[stream];

    if (track.Info.Kind == MediaStreamKind.Audio) {
      var blockAlign = track.BlockAlign > 0 ? track.BlockAlign : 1;
      var samples = data.Length / blockAlign;
      counters[stream] = count + samples;
      return new(stream, data, count, count, samples, IsKeyFrame: true);
    }

    counters[stream] = count + 1;
    if (track.Info.Kind != MediaStreamKind.Video)
      return new(stream, data, count, count, 1, IsKeyFrame: true);

    ptsTables[stream] ??= this._PresentationTable(track);
    var (pts, firstDts) = ptsTables[stream]!.Value;
    var isKey = _IsKeyFrame(track.Info.Codec, data.Span);

    if (pts != null && count < pts.Length)
      return new(stream, data, pts[count] == long.MinValue ? null : pts[count], count + firstDts, 1, isKey);

    // No temporal offsets: an intra-only codec presents in storage order, a long-GOP one says nothing.
    return track.IsLongGop
      ? new(stream, data, null, count, 1, isKey)
      : new(stream, data, count, count, 1, isKey);
  }

  private IEnumerable<CodedPacket> _CutClip(
    int stream, MxfTrack track, MxfElement element, long[] counters, (long[]? Pts, long FirstDts)?[] ptsTables) {
    var units = this._ClipUnits(stream, track, element);
    foreach (var (start, length) in units) {
      if (start + length > element.Length)
        yield break; // cut off by the end of a growing file

      yield return this._Packet(stream, track, this.Data.Slice(element.ValueOffset + start, length), counters, ptsTables);
    }
  }

  /// <summary>Where the pictures of concatenated JPEG XS codestreams start and how long they are.</summary>
  private static List<(int Start, int Length)> _JpegXsUnits(ReadOnlyMemory<byte> clip, bool isFieldCoded, bool isTruncated) {
    var units = new List<(int, int)>();
    try {
      for (var at = 0; JpegXsPicture.Starts(clip.Span[at..]);) {
        var length = JpegXsCodestreamInfo.Read(clip.Span[at..]).Length;
        if (isFieldCoded)
          length += JpegXsCodestreamInfo.Read(clip.Span[(at + length)..]).Length;
        units.Add((at, length));
        at += length;
      }
    } catch (InvalidDataException) when (isTruncated && units.Count > 0) {
      // The picture a growing file is cut off in.
    }

    return units;
  }

  /// <summary>Where each edit unit of a clip-wrapped element starts and how long it is.</summary>
  private List<(int Start, int Length)> _ClipUnits(int stream, MxfTrack track, MxfElement element) {
    var units = new List<(int, int)>();
    var segments = this._IndexFor(track);
    var declared = element.Truncated ? long.MaxValue : element.Length;

    // A constant edit-unit byte count cuts the clip by arithmetic.
    var constant = segments.FirstOrDefault(static s => s.EditUnitByteCount > 0);
    if (constant != null) {
      var size = (int)constant.EditUnitByteCount;

      // PCM whose edit unit is one sample is read 1/25 s at a time (FFmpeg's mxf_compute_edit_units_per_packet).
      if (track.Info.Kind == MediaStreamKind.Audio && segments.Length == 1 && size < 32 && track.EditRate.IsKnown
          && track.EditRate.Denominator > 0)
        size *= (int)Math.Max(1, track.EditRate.Numerator / track.EditRate.Denominator / 25);

      for (var position = 0; position < element.Length; position += size)
        units.Add((position, Math.Min(size, element.Length - position)));
      return units;
    }

    // JPEG XS codestreams state their lengths, which holds with and without an index (ST 2124 section 6.3.4).
    if (track.Info.Codec == JpegXsVideoInfo.Codec)
      return _JpegXsUnits(this.Data.Slice(element.ValueOffset, element.Length), track.IsFieldCoded, element.Truncated);

    // Variable edit-unit byte counts: every entry states where its edit unit starts in the container.
    var offsets = segments.Where(static s => s.EntryCount > 0)
      .OrderBy(static s => s.StartPosition)
      .SelectMany(static s => s.StreamOffsets)
      .ToList();
    if (offsets.Count > 0) {
      // The clip's value starts at the partition's BodyOffset; the offsets count from there.
      var origin = element.ContainerOffset;
      for (var i = 0; i < offsets.Count; ++i) {
        var start = offsets[i] - origin;
        var end = i + 1 < offsets.Count ? offsets[i + 1] - origin : Math.Min(declared, element.Length);
        if (start < 0 || end < start || start > element.Length)
          throw new InvalidDataException(
            $"MXF stream {stream} is clip-wrapped and its index table puts edit unit {i} at {start}..{end} of a "
            + $"{element.Length}-byte clip: the index is damaged, and edit-unit boundaries are not something to guess.");

        units.Add(((int)start, (int)(Math.Min(end, element.Length) - start)));
      }

      return units;
    }

    // Sound without an index: whole edit units of samples, or 40 ms where the edit rate is the sample rate.
    if (track.Info.Kind == MediaStreamKind.Audio && track.BlockAlign > 0) {
      var samples = 0L;
      if (track.EditRate.IsKnown && track.Info.SampleRate > 0)
        samples = (long)Math.Round(track.Info.SampleRate * (double)track.EditRate.Denominator / track.EditRate.Numerator);
      if (samples < 160)
        samples = Math.Max(1, track.Info.SampleRate / 25);

      var size = (int)Math.Min(int.MaxValue, samples * track.BlockAlign);
      for (var position = 0; position < element.Length; position += size)
        units.Add((position, Math.Min(size, element.Length - position)));
      return units;
    }

    throw new InvalidDataException(
      $"MXF stream {stream} is clip-wrapped and has no index table to cut it into edit units by; refusing to guess "
      + "where one picture ends and the next begins.");
  }

  /// <summary>
  /// Presentation timestamps by storage position and the first decode timestamp, from the index table's
  /// temporal offsets — FFmpeg's <c>mxf_compute_ptses_fake_index</c>.
  /// </summary>
  private (long[]? Pts, long FirstDts) _PresentationTable(MxfTrack track) {
    var segments = this._IndexFor(track).Where(static s => s.EntryCount > 0).OrderBy(static s => s.StartPosition).ToList();
    if (segments.Count == 0)
      return (null, 0);

    var total = 0L;
    foreach (var segment in segments) {
      var n = segment.EntryCount;
      if (n != segment.Duration && n != segment.Duration + 1 && n != segment.Duration * 2 + 1)
        return (null, 0);

      total += segment.Duration;
    }

    if (total is <= 0 or > int.MaxValue)
      return (null, 0);

    var pts = new long[total];
    Array.Fill(pts, long.MinValue);
    var maxOffset = -128;
    var x = 0;
    foreach (var segment in segments) {
      var step = segment.EntryCount == 2 * segment.Duration + 1 ? 2 : 1; // Avid doubles its entries
      var n = segment.EntryCount;
      if (n == step * segment.Duration + 1)
        --n; // the last entry of an Avid index is the size of the essence container

      for (var j = 0; j < n && x < total; j += step, ++x) {
        var offset = segment.TemporalOffsets[j] / step;
        var index = x + offset;
        if (index < 0 || index >= total)
          continue;

        pts[index] = x;
        maxOffset = Math.Max(maxOffset, offset);
      }
    }

    return (pts, -maxOffset);
  }

  private MxfSeekPoint? _Seek(MxfTrack track, long editUnit) {
    if (editUnit < 0)
      return null;

    var entries = this._IndexFor(track).Where(static s => s.EntryCount > 0).OrderBy(static s => s.StartPosition).ToList();
    if (entries.Count == 0)
      return null;

    // Index entry n is display position n for its temporal offset and storage position n for the rest.
    (MxfIndexSegment Segment, int Entry)? Locate(long position) {
      foreach (var segment in entries)
        if (position >= segment.StartPosition && position < segment.StartPosition + segment.EntryCount
            && position - segment.StartPosition < segment.Duration)
          return (segment, (int)(position - segment.StartPosition));
      return null;
    }

    if (Locate(editUnit) is not var (displaySegment, displayEntry))
      return null;

    var stored = editUnit + displaySegment.TemporalOffsets[displayEntry];
    if (Locate(stored) is not var (storedSegment, storedEntry))
      return null;

    // The key frame offset is relative to the stored entry; a B picture's is the I picture it leans on.
    var key = stored + storedSegment.KeyFrameOffsets[storedEntry];
    while (Locate(key) is var (keySegment, keyEntry) && key > 0 && (keySegment.Flags[keyEntry] & 0x30) != 0)
      key += Math.Min(-1, (int)keySegment.KeyFrameOffsets[keyEntry]);
    if (Locate(key) is not var (finalSegment, finalEntry))
      return null;

    var storedOffset = this._FileOffset(track.BodySid, storedSegment.StreamOffsets[storedEntry]);
    var keyOffset = this._FileOffset(track.BodySid, finalSegment.StreamOffsets[finalEntry]);
    if (storedOffset < 0 || keyOffset < 0)
      return null;

    // A content package starts with whatever its first element is; the stream's own element follows it.
    var storedElement = this._ElementOfStreamAtOrAfter(track, storedOffset);
    var keyElement = this._ElementOfStreamAtOrAfter(track, keyOffset);
    return new(editUnit, stored, key, storedElement, keyElement);
  }

  private int _ElementOfStreamAtOrAfter(MxfTrack track, int fileOffset) {
    var stream = Array.IndexOf(this._tracks, track);
    foreach (var element in this._elements)
      if (element.KeyOffset >= fileOffset && this._StreamOf(element) == stream)
        return element.KeyOffset;

    return fileOffset;
  }

  /// <summary>Maps an essence container stream offset to a position in the buffer — FFmpeg's <c>mxf_absolute_bodysid_offset</c>.</summary>
  private int _FileOffset(uint bodySid, long containerOffset) {
    MxfPartition? last = null;
    foreach (var partition in this._partitions)
      if ((bodySid == 0 || partition.BodySid == bodySid) && partition.BodySid != 0 && partition.EssenceOffset >= 0
          && partition.BodyOffset <= containerOffset)
        last = partition;

    if (last == null)
      return -1;

    var position = last.EssenceOffset + (containerOffset - last.BodyOffset);
    return position >= 0 && position < this.Data.Length ? (int)position : -1;
  }

  private MxfIndexSegment[] _IndexFor(MxfTrack track) {
    if (track.IndexSid != 0 && this._indexTables.TryGetValue(track.IndexSid, out var table))
      return table;

    // A file that never said which index belongs to which essence has one index or none.
    return this._indexTables.Count == 1 && track.IndexSid == 0 ? this._indexTables.Values.First() : [];
  }

  private int _StreamOf(MxfElement element) {
    for (var i = 0; i < this._tracks.Length; ++i) {
      var track = this._tracks[i];
      if (track.IsUnreferenced
            ? track.TrackNumber == element.TrackNumber && track.BodySid == element.BodySid
            : (element.IsArriLegacyPicture ? track.ClaimsArriLegacyPicture : track.TrackNumber == element.TrackNumber)
              && (element.BodySid == 0 || track.BodySid == 0 || track.BodySid == element.BodySid))
        return i;
    }

    // OP-Atom files from some writers state track number zero for their one track.
    return this._tracks.Length == 1 ? 0 : -1;
  }

  private static bool _IsKeyFrame(CodecTag codec, ReadOnlySpan<byte> data) {
    if (codec == CodecTag.FromCharacters("MPG2"))
      return _Mpeg2PictureType(data) is 0 or 1;
    if (codec == CodecTag.FromCharacters("H264"))
      return _HasAvcIdr(data);
    if (codec == JpegXsVideoInfo.Codec)
      return !JpegXsPicture.IsTemporal(data);

    return true;
  }

  /// <summary>The picture_coding_type of the first picture header (1 = I, 2 = P, 3 = B), or 0 where none is found.</summary>
  private static int _Mpeg2PictureType(ReadOnlySpan<byte> data) {
    for (var i = 0; i + 5 < data.Length; ++i)
      if (data[i] == 0 && data[i + 1] == 0 && data[i + 2] == 1 && data[i + 3] == 0x00)
        return (data[i + 5] >> 3) & 0x07;

    return 0;
  }

  private static bool _HasAvcIdr(ReadOnlySpan<byte> data) {
    for (var i = 0; i + 3 < data.Length; ++i)
      if (data[i] == 0 && data[i + 1] == 0 && data[i + 2] == 1 && (data[i + 3] & 0x1F) == 5)
        return true;

    return false;
  }

  /// <summary>
  /// Unpacks an ST 331 eight-channel AES3 element into interleaved little-endian PCM of the channels the
  /// descriptor states — FFmpeg's <c>mxf_get_d10_aes3_packet</c>.
  /// </summary>
  private static byte[] _UnpackD10Aes3(ReadOnlySpan<byte> element, int channels, int bitsPerSample) {
    channels = Math.Clamp(channels, 1, _D10_AES3_CHANNELS);
    var bytesPerSample = bitsPerSample == 24 ? 3 : 2;
    var body = element.Length > _D10_AES3_HEADER ? element[_D10_AES3_HEADER..] : [];
    var frames = body.Length / (_D10_AES3_CHANNELS * 4);
    var output = new byte[frames * channels * bytesPerSample];
    var o = 0;
    for (var f = 0; f < frames; ++f) {
      var frame = body.Slice(f * _D10_AES3_CHANNELS * 4, _D10_AES3_CHANNELS * 4);
      for (var c = 0; c < channels; ++c) {
        var sample = BinaryPrimitives.ReadUInt32LittleEndian(frame[(c * 4)..]);
        if (bytesPerSample == 3) {
          var value = (sample >> 4) & 0xFFFFFF;
          output[o++] = (byte)value;
          output[o++] = (byte)(value >> 8);
          output[o++] = (byte)(value >> 16);
        } else {
          var value = (sample >> 12) & 0xFFFF;
          output[o++] = (byte)value;
          output[o++] = (byte)(value >> 8);
        }
      }
    }

    return output;
  }

  // ============================================================================================
  // Opening
  // ============================================================================================

  private static int _FindHeaderPartition(ReadOnlySpan<byte> data) {
    var prefix = MxfLabels.PartitionPackPrefix;
    var limit = Math.Min(data.Length - 16, _MAX_RUN_IN);
    for (var i = 0; i <= limit; ++i) {
      var at = data[i..].IndexOf(prefix);
      if (at < 0)
        return -1;

      i += at;
      if (i > limit)
        return -1;
      if (data[i + 13] == MxfLabels.PartitionHeader && data[i + 14] is >= MxfLabels.StatusOpenIncomplete and <= MxfLabels.StatusClosedComplete)
        return i;
    }

    return -1;
  }

  private static MxfContainer _Open(ReadOnlyMemory<byte> data) {
    var span = data.Span;
    var runIn = _FindHeaderPartition(span);
    if (runIn < 0)
      throw new InvalidDataException("Data holds no MXF header partition pack within its first 64 KiB.");

    var partitions = new List<MxfPartition>();
    var sets = new Dictionary<UInt128, MxfSet>();
    var segments = new List<MxfIndexSegment>();
    var elements = new List<MxfElement>();
    var truncated = false;
    var hasRip = false;
    var cryptographic = false;
    var primer = new Dictionary<int, byte[]>();
    MxfPartition? current = null;

    var position = runIn;
    while (position + 17 <= span.Length) {
      if (!span.Slice(position, 4).SequenceEqual(MxfLabels.KeyPrefix)) {
        // Not a key: resynchronise on the next one, as FFmpeg's mxf_read_sync does.
        var next = span[(position + 1)..].IndexOf(MxfLabels.KeyPrefix);
        if (next < 0)
          break;

        position += 1 + next;
        continue;
      }

      var key = span.Slice(position, 16);
      var (length, lengthSize) = MxfLabels.ReadBerLength(span, position + 16);
      if (lengthSize == 0) {
        truncated = true;
        break;
      }

      var valueOffset = position + 16 + lengthSize;
      var available = span.Length - valueOffset;
      var cut = length > available;
      var valueLength = (int)Math.Min(length, available);
      var value = data.Slice(valueOffset, valueLength);

      if (key[..13].SequenceEqual(MxfLabels.PartitionPackPrefix) && key[13] is >= MxfLabels.PartitionHeader and <= MxfLabels.PartitionFooter) {
        if (!cut) {
          current = _ReadPartition(position, key, value.Span);
          partitions.Add(current);
        }
      } else if (key.SequenceEqual(MxfLabels.RandomIndexPackKey)) {
        hasRip = !cut;
      } else if (key.SequenceEqual(MxfLabels.IndexTableSegmentKey)) {
        if (!cut && _ReadIndexSegment(value, current?.Score ?? 0) is { } segment)
          segments.Add(segment);
      } else if (key[..13].SequenceEqual(MxfLabels.MetadataSetPrefix) || _ArriSetType(key) != 0) {
        var type = _ArriSetType(key) is var arri and not 0 ? arri : (ushort)((key[13] << 8) | key[14]);
        if (!cut && _ReadSet(type, value, current?.Score ?? 0) is { } set
            && (!sets.TryGetValue(set.InstanceUid, out var existing) || existing.Score <= set.Score))
          sets[set.InstanceUid] = set;
      } else if (key.SequenceEqual(MxfLabels.PrimerPackKey)) {
        if (!cut)
          _ReadPrimer(value.Span, primer);
      } else if (key.SequenceEqual(MxfLabels.CryptographicContextKey)) {
        cryptographic = true;
      } else if (_IsEssenceKey(key) || key.SequenceEqual(MxfLabels.EncryptedTripletKey)
                 || key[..13].SequenceEqual(MxfLabels.SystemItemCpPrefix) || key[..13].SequenceEqual(MxfLabels.SystemItemGcPrefix)) {
        if (current != null && current.EssenceOffset < 0)
          current.EssenceOffset = position;

        var bodySid = current?.BodySid ?? 0;
        var containerOffset = current == null ? 0 : current.BodyOffset + (position - current.EssenceOffset);
        if (_IsEssenceKey(key))
          elements.Add(new(position, valueOffset, valueLength, BinaryPrimitives.ReadUInt128BigEndian(key), bodySid, containerOffset, cut, false));
        else if (key.SequenceEqual(MxfLabels.EncryptedTripletKey))
          elements.Add(new(position, valueOffset, valueLength, _EncryptedSourceKey(value.Span), bodySid, containerOffset, cut, true));
      }

      if (cut) {
        truncated = true;
        break;
      }

      position = valueOffset + valueLength;
    }

    if (partitions.Count == 0)
      throw new InvalidDataException("MXF header partition pack is cut off before its fields end.");

    // Clip-wrapped essence counts from the start of its value, not its key (FFmpeg's essence_offset).
    var header = partitions[0];
    var operationalPattern = _NameOperationalPattern(header.OperationalPattern);
    var isAtom = operationalPattern == "OPAtom";

    var indexTables = segments
      .GroupBy(static s => s.IndexSid)
      .ToDictionary(
        static g => g.Key,
        static g => g.GroupBy(static s => s.StartPosition).Select(static same => same.OrderByDescending(static s => s.Score).First())
          .OrderBy(static s => s.StartPosition).ToArray());

    foreach (var set in sets.Values)
      set.Primer = primer;
    var (tracks, timecode, packageInfo) = _ResolveTracks(sets, header, isAtom, cryptographic);

    // Clip-wrapped elements: their container offset is that of their value.
    for (var i = 0; i < elements.Count; ++i) {
      var element = elements[i];
      var owner = tracks.FirstOrDefault(t => t.TrackNumber == element.TrackNumber
                                           && (element.BodySid == 0 || t.BodySid == 0 || t.BodySid == element.BodySid));
      if (owner == null && tracks.Count == 1)
        owner = tracks[0];
      if (owner is { Wrapping: MxfWrapping.Clip }) {
        var partition = partitions.LastOrDefault(p => p.FileOffset < element.KeyOffset);
        elements[i] = element with { ContainerOffset = partition?.BodyOffset ?? 0 };
        if (partition != null && partition.EssenceOffset == element.KeyOffset)
          partition.EssenceOffset = element.ValueOffset;
      }
    }

    // Essence no track claims is carried, not dropped.
    var claimed = new HashSet<(uint, uint)>();
    foreach (var element in elements) {
      if (element.Encrypted)
        continue;

      var owned = tracks.Any(t => (element.IsArriLegacyPicture ? t.ClaimsArriLegacyPicture : t.TrackNumber == element.TrackNumber)
                                  && (element.BodySid == 0 || t.BodySid == 0 || t.BodySid == element.BodySid))
                  || (tracks.Count == 1 && !tracks[0].IsUnreferenced);
      if (owned || !claimed.Add((element.TrackNumber, element.BodySid)))
        continue;

      tracks.Add(_Unreferenced(tracks.Count, element));
    }

    if (tracks.Count == 0)
      throw new InvalidDataException(
        "MXF file declares no essence track and holds no essence element: a header without a body (or an AS-02/OP-Atom "
        + "material package whose essence lives in other files).");

    var metadata = _BuildMetadata(tracks, packageInfo, operationalPattern, timecode, header, runIn);
    return new(data, runIn, [.. partitions], [.. tracks], [.. elements], indexTables, metadata, operationalPattern, truncated, hasRip, timecode);
  }

  /// <summary>The synthetic set type of an ARRI metadata set this reader interprets, or zero.</summary>
  private static ushort _ArriSetType(ReadOnlySpan<byte> key)
    => MxfLabels.Matches(key, MxfLabels.ArriLegacyPictureDescriptorKey, 16) ? MxfLabels.SetArriLegacyPictureDescriptor
      : key.Length == 16 && key[..5].SequenceEqual(MxfLabels.ArrirawProcessingSubDescriptorKey[..5]) && key[6] == 0x01
        && key[8..].SequenceEqual(MxfLabels.ArrirawProcessingSubDescriptorKey[8..]) ? MxfLabels.SetArrirawProcessingSubDescriptor
      : (ushort)0;

  /// <summary>ST 377-1 §9.2: a batch of (local tag, item UL) pairs; later primers override earlier tags.</summary>
  private static void _ReadPrimer(ReadOnlySpan<byte> value, Dictionary<int, byte[]> primer) {
    if (value.Length < 8)
      return;
    var count = BinaryPrimitives.ReadUInt32BigEndian(value);
    var size = BinaryPrimitives.ReadUInt32BigEndian(value[4..]);
    if (size < 18 || count > (value.Length - 8) / size)
      return;
    for (var i = 0; i < (int)count; ++i) {
      var entry = value.Slice(8 + i * (int)size, 18);
      primer[BinaryPrimitives.ReadUInt16BigEndian(entry)] = entry[2..].ToArray();
    }
  }

  private static bool _IsEssenceKey(ReadOnlySpan<byte> key)
    => key[..12].SequenceEqual(MxfLabels.EssenceElementPrefix)
       || key[..12].SequenceEqual(MxfLabels.ArriLegacyPictureElementPrefix)
       || key[..12].SequenceEqual(MxfLabels.AvidEssenceElementPrefix)
       || key[..12].SequenceEqual(MxfLabels.CanopusEssenceElementPrefix)
       || key.StartsWith(MxfLabels.SonyRawEssenceElementPrefix);

  /// <summary>The source key inside an ST 429-6 triplet: context id, plaintext offset, then the key it hides.</summary>
  private static UInt128 _EncryptedSourceKey(ReadOnlySpan<byte> value) {
    var position = 0;
    for (var field = 0; field < 3; ++field) {
      var (length, size) = MxfLabels.ReadBerLength(value, position);
      if (size == 0 || position + size + length > value.Length)
        return 0;

      if (field == 2)
        return length >= 16 ? BinaryPrimitives.ReadUInt128BigEndian(value[(position + size)..]) : 0;

      position += size + (int)length;
    }

    return 0;
  }

  private static MxfPartition _ReadPartition(int fileOffset, ReadOnlySpan<byte> key, ReadOnlySpan<byte> value) {
    // ST 377-1 Table 1: major, minor, KAG, this, previous, footer, header bytes, index bytes, index SID,
    // body offset, body SID, OP, essence container batch.
    if (value.Length < 88)
      throw new InvalidDataException($"MXF partition pack at byte {fileOffset} is {value.Length} bytes, shorter than the 88 its fixed fields take.");

    var containers = new List<byte[]>();
    var count = BinaryPrimitives.ReadUInt32BigEndian(value[80..]);
    var size = BinaryPrimitives.ReadUInt32BigEndian(value[84..]);
    for (var i = 0L; i < count && size >= 16 && 88 + (i + 1) * size <= value.Length; ++i)
      containers.Add(value.Slice((int)(88 + i * size), 16).ToArray());

    return new(
      fileOffset,
      key[13],
      key[14],
      BinaryPrimitives.ReadUInt32BigEndian(value[4..]),
      BinaryPrimitives.ReadInt64BigEndian(value[8..]),
      BinaryPrimitives.ReadInt64BigEndian(value[24..]),
      BinaryPrimitives.ReadInt64BigEndian(value[32..]),
      BinaryPrimitives.ReadInt64BigEndian(value[40..]),
      BinaryPrimitives.ReadUInt32BigEndian(value[48..]),
      BinaryPrimitives.ReadInt64BigEndian(value[52..]),
      BinaryPrimitives.ReadUInt32BigEndian(value[60..]),
      value.Slice(64, 16).ToArray(),
      [.. containers]);
  }

  private static Dictionary<int, ReadOnlyMemory<byte>> _ReadLocalSet(ReadOnlyMemory<byte> value) {
    var items = new Dictionary<int, ReadOnlyMemory<byte>>();
    var span = value.Span;
    var position = 0;
    while (position + 4 <= span.Length) {
      int tag = BinaryPrimitives.ReadUInt16BigEndian(span[position..]);
      int length = BinaryPrimitives.ReadUInt16BigEndian(span[(position + 2)..]);
      position += 4;
      if (position + length > span.Length)
        break;

      items[tag] = value.Slice(position, length);
      position += length;
    }

    return items;
  }

  private static MxfSet? _ReadSet(ushort type, ReadOnlyMemory<byte> value, long score) {
    var items = _ReadLocalSet(value);
    if (!items.TryGetValue(0x3C0A, out var uid) || uid.Length < 16)
      return null;

    return new(type, BinaryPrimitives.ReadUInt128BigEndian(uid.Span), items, score);
  }

  private static MxfIndexSegment? _ReadIndexSegment(ReadOnlyMemory<byte> value, long score) {
    var items = _ReadLocalSet(value);
    long Read(int tag) {
      if (!items.TryGetValue(tag, out var raw))
        return 0;
      var s = raw.Span;
      return s.Length switch {
        1 => s[0],
        2 => BinaryPrimitives.ReadUInt16BigEndian(s),
        4 => BinaryPrimitives.ReadUInt32BigEndian(s),
        8 => BinaryPrimitives.ReadInt64BigEndian(s),
        _ => 0,
      };
    }

    var editRate = Rational.Unknown;
    if (items.TryGetValue(0x3F0B, out var rate) && rate.Length >= 8) {
      var num = BinaryPrimitives.ReadInt32BigEndian(rate.Span);
      var den = BinaryPrimitives.ReadInt32BigEndian(rate.Span[4..]);
      if (num > 0 && den > 0)
        editRate = new(num, den);
    }

    sbyte[] temporal = [], keyOffsets = [];
    byte[] flags = [];
    long[] offsets = [];
    if (items.TryGetValue(0x3F0A, out var array) && array.Length >= 8) {
      var s = array.Span;
      var count = BinaryPrimitives.ReadUInt32BigEndian(s);
      var size = BinaryPrimitives.ReadUInt32BigEndian(s[4..]);
      // Every entry is at least eleven bytes and the array has to hold all of them: a count the data
      // cannot back is a damaged index, not an allocation request.
      if (size < 11 || count > (s.Length - 8) / size)
        return null;

      temporal = new sbyte[count];
      keyOffsets = new sbyte[count];
      flags = new byte[count];
      offsets = new long[count];
      for (var i = 0; i < count; ++i) {
        var entry = s.Slice(8 + (int)(i * size), 11);
        temporal[i] = (sbyte)entry[0];
        keyOffsets[i] = (sbyte)entry[1];
        flags[i] = entry[2];
        offsets[i] = BinaryPrimitives.ReadInt64BigEndian(entry[3..]);
      }
    }

    return new() {
      IndexSid = (uint)Read(0x3F06),
      BodySid = (uint)Read(0x3F07),
      EditRate = editRate,
      StartPosition = Read(0x3F0C),
      Duration = Read(0x3F0D),
      EditUnitByteCount = (uint)Read(0x3F05),
      TemporalOffsets = temporal,
      KeyFrameOffsets = keyOffsets,
      Flags = flags,
      StreamOffsets = offsets,
      Score = score,
    };
  }

  private static string _NameOperationalPattern(ReadOnlySpan<byte> label) {
    if (MxfLabels.Matches(label, MxfLabels.OperationalPatternAtom, 13))
      return "OPAtom";

    // ST 378/391/408: byte 12 = item complexity (1..3), byte 13 = package complexity (a..c), byte 14 = qualifiers.
    if (MxfLabels.Matches(label, MxfLabels.OperationalPattern1A, 12)
        && label[12] is >= 1 and <= 3 && label[13] is >= 1 and <= 3)
      return $"OP{label[12]}{(char)('a' + label[13] - 1)}";

    return MxfLabels.ToUrn(label);
  }

  // ============================================================================================
  // Structural metadata
  // ============================================================================================

  private sealed record PackageInfo(string? MaterialName, DateTimeOffset? Created, string? Company, string? Product, string? Version);

  private static (List<MxfTrack> Tracks, string? Timecode, PackageInfo Info) _ResolveTracks(
    Dictionary<UInt128, MxfSet> sets, MxfPartition header, bool isAtom, bool cryptographic) {
    var tracks = new List<MxfTrack>();
    string? timecode = null;

    MxfSet? Get(UInt128? uid) => uid is { } id && sets.TryGetValue(id, out var set) ? set : null;
    IEnumerable<MxfSet> OfType(ushort type) => sets.Values.Where(s => s.Type == type);

    var preface = OfType(MxfLabels.SetPreface).OrderByDescending(static s => s.Score).FirstOrDefault();
    var storage = Get(preface?.Reference(0x3B03)) ?? OfType(MxfLabels.SetContentStorage).FirstOrDefault();
    var packages = storage?.References(0x1901).Select(r => Get(r)).Where(static p => p != null).Cast<MxfSet>().ToList()
                   ?? [.. OfType(MxfLabels.SetMaterialPackage), .. OfType(MxfLabels.SetSourcePackage)];
    if (packages.Count == 0)
      packages = [.. OfType(MxfLabels.SetMaterialPackage), .. OfType(MxfLabels.SetSourcePackage)];

    var material = packages.FirstOrDefault(static p => p.Type == MxfLabels.SetMaterialPackage);
    var sources = packages.Where(static p => p.Type == MxfLabels.SetSourcePackage).ToList();
    var containerData = OfType(MxfLabels.SetEssenceContainerData).ToList();
    var identification = OfType(MxfLabels.SetIdentification).OrderByDescending(static s => s.Score).FirstOrDefault();
    var info = new PackageInfo(
      material?.Text(0x4402),
      material?.Timestamp(0x4405),
      identification?.Text(0x3C01),
      identification?.Text(0x3C02),
      identification?.Text(0x3C04));

    if (material == null)
      return (tracks, null, info);

    foreach (var trackSet in material.References(0x4403).Select(r => Get(r))) {
      if (trackSet == null || trackSet.Type is not (MxfLabels.SetTrack or MxfLabels.SetStaticTrack))
        continue;

      var sequence = Get(trackSet.Reference(0x4803));
      if (sequence == null)
        continue;

      var components = sequence.Type == MxfLabels.SetSequence
        ? sequence.References(0x1001).Select(r => Get(r)).Where(static c => c != null).Cast<MxfSet>().ToList()
        : [sequence];

      var timecodeComponent = components.FirstOrDefault(static c => c.Type == MxfLabels.SetTimecodeComponent);
      if (timecodeComponent != null || MxfLabels.Matches(sequence.Label(0x0201), MxfLabels.DataDefinitionTimecode, 13)) {
        if (timecodeComponent != null)
          timecode ??= _FormatTimecode(timecodeComponent);
        continue;
      }

      // An essence group offers alternatives; the first choice is the one FFmpeg follows.
      var clip = components.FirstOrDefault(static c => c.Type == MxfLabels.SetSourceClip);
      if (clip == null && components.FirstOrDefault(static c => c.Type == MxfLabels.SetEssenceGroup) is { } group)
        clip = group.References(0x0501).Select(r => Get(r)).FirstOrDefault(static c => c?.Type == MxfLabels.SetSourceClip);
      if (clip == null)
        continue;

      var packageId = clip.Raw(0x1101).ToArray();
      var sourceTrackId = (uint)(clip.Int(0x1102) ?? 0);
      var source = sources.FirstOrDefault(p => packageId.Length > 0 && p.Raw(0x4401).SequenceEqual(packageId));
      if (source == null)
        continue; // essence in another file (OP-Atom groups, AS-02 bundles)

      var sourceTrack = source.References(0x4403).Select(r => Get(r))
        .FirstOrDefault(t => t != null && (uint)(t.Int(0x4801) ?? 0) == sourceTrackId);
      if (sourceTrack == null)
        continue;

      var descriptor = Get(source.Reference(0x4701));
      if (descriptor?.Type == MxfLabels.SetMultipleDescriptor) {
        var subs = descriptor.References(0x3F01).Select(r => Get(r)).Where(static d => d != null).Cast<MxfSet>().ToList();
        descriptor = subs.FirstOrDefault(d => (uint)(d.Int(0x3006) ?? 0) == sourceTrackId)
                     ?? (subs.Count == 1 ? subs[0] : null);
      }

      var ecd = containerData.FirstOrDefault(d => d.Raw(0x2701).SequenceEqual(source.Raw(0x4401)))
                ?? (containerData.Count == 1 ? containerData[0] : null);

      var editRate = sourceTrack.Rational(0x4B01);
      if (!editRate.IsKnown)
        editRate = trackSet.Rational(0x4B01);

      var dataDefinition = sequence.Type == MxfLabels.SetSequence ? sequence.Label(0x0201) : clip.Label(0x0201);
      var duration = sequence.Int(0x0202) ?? clip.Int(0x0202) ?? 0;
      var track = _DescribeTrack(
        tracks.Count, trackSet, sourceTrack, descriptor, header, dataDefinition, editRate, duration,
        (uint)(ecd?.Int(0x3F07) ?? 0), (uint)(ecd?.Int(0x3F06) ?? 0), isAtom, cryptographic, _ArrirawCfaLayout(descriptor, Get), _JpegXsSubDescriptor(descriptor, Get), _SpokenLanguage(descriptor, Get));
      if (track != null)
        tracks.Add(track);
    }

    return (tracks, timecode, info);
  }

  /// <summary>
  /// The RDD 54 Table 4 CFA layout UL of an ARRIRAW picture: from the CFALayout item of the ARRIRAW
  /// processing subdescriptor, or translated from the four-letter order of the pre-RDD 54 ARRI descriptor.
  /// </summary>
  private static byte[]? _ArrirawCfaLayout(MxfSet? descriptor, Func<UInt128?, MxfSet?> get) {
    if (descriptor == null)
      return null;
    if (descriptor.Type == MxfLabels.SetArriLegacyPictureDescriptor) {
      var tag = descriptor.TagOf(MxfLabels.ArriLegacyCfaTextItem);
      return tag < 0 ? null : MxfLabels.ArrirawCfaLayoutUl(descriptor.Raw(tag));
    }

    var references = descriptor.TagOf(MxfLabels.SubDescriptorsItem);
    if (references < 0)
      return null;
    foreach (var reference in descriptor.References(references))
      if (get(reference) is { Type: MxfLabels.SetArrirawProcessingSubDescriptor } processing
          && processing.TagOf(MxfLabels.ArrirawCfaLayoutItem) is var cfa and >= 0 && processing.Raw(cfa).Length == 16)
        return processing.Raw(cfa).ToArray();
    return null;
  }

  /// <summary>The set that repeats the header of JPEG XS codestreams (ST 2124 section 9.2), or null.</summary>
  private static MxfSet? _JpegXsSubDescriptor(MxfSet? descriptor, Func<UInt128?, MxfSet?> get) {
    if (descriptor?.TagOf(MxfLabels.SubDescriptorsItem) is not (>= 0 and var references))
      return null;

    foreach (var reference in descriptor.References(references))
      if (get(reference) is { Type: MxfLabels.SetJpegXsSubDescriptor } codestream)
        return codestream;
    return null;
  }

  /// <summary>The language of the first soundfield group of a sound descriptor (ST 377-4 RFC 5646 Spoken Language), or null.</summary>
  private static string? _SpokenLanguage(MxfSet? descriptor, Func<UInt128?, MxfSet?> get) {
    if (descriptor?.TagOf(MxfLabels.SubDescriptorsItem) is not (>= 0 and var references))
      return null;

    foreach (var reference in descriptor.References(references))
      if (get(reference) is { Type: MxfLabels.SetSoundfieldGroupLabelSubDescriptor } group
          && group.TagOf(MxfLabels.SpokenLanguageItem) is var tag and >= 0) {
        var text = System.Text.Encoding.ASCII.GetString(group.Raw(tag)).TrimEnd('\0');
        return text is "" or "und" ? null : text;
      }

    return null;
  }

  /// <summary>SMPTE RP 224: colour primaries, transfer characteristic and coding equations by byte 14 of their labels, as H.273 code points.</summary>
  private static (int Primaries, int Transfer, int Matrix) _ColourCodes(MxfSet descriptor) {
    int Code(int tag, ReadOnlySpan<byte> codes) {
      var label = descriptor.Label(tag);
      return !label.IsEmpty && MxfLabels.Matches(label, [0x06, 0x0E, 0x2B, 0x34, 0x04, 0x01, 0x01, 0x00, 0x04, 0x01, 0x01, 0x01], 12) && label[13] < codes.Length ? codes[label[13]] : 2;
    }

    return (Code(0x3219, MxfLabels.PrimariesCodes), Code(0x3210, MxfLabels.TransferCodes),
      descriptor.Type == MxfLabels.SetRgbaDescriptor ? 0 : Code(0x321A, MxfLabels.EquationsCodes));
  }

  /// <summary>What the descriptor of JPEG XS pictures says, in the form a transport stream describes them.</summary>
  private static byte[] _JpegXsDescriptor(MxfSet? descriptor, MxfSet? codestream, int width, int height, bool isFieldCoded, Rational editRate) {
    if (width is <= 0 or > ushort.MaxValue || height is <= 0 or > ushort.MaxValue || descriptor?.Type is not (MxfLabels.SetCdciDescriptor or MxfLabels.SetRgbaDescriptor))
      return [];

    int Stated(int item) => (int)(codestream?.Int(codestream.TagOf(MxfWriter.LabelOf(item))) ?? 0);

    var isLumaChroma = descriptor.Type == MxfLabels.SetCdciDescriptor;
    var depth = (int)(isLumaChroma ? descriptor.Int(0x3301) ?? 0 : descriptor.Raw(0x3401) is { Length: >= 2 } layout ? layout[1] : 0);
    var hasAlpha = Stated(MxfWriter.JXS_COMPONENTS) == 4;
    var sampling = !isLumaChroma ? hasAlpha ? JpegXsVideoInfo.RgbAlpha : JpegXsVideoInfo.Rgb
      : (descriptor.Int(0x3302), descriptor.Int(0x3308) ?? 1) switch {
        (2, 1) => hasAlpha ? JpegXsVideoInfo.YuvAlpha422 : JpegXsVideoInfo.Yuv422,
        (1, 1) => hasAlpha ? JpegXsVideoInfo.YuvAlpha444 : JpegXsVideoInfo.Yuv444,
        (2, 2) => JpegXsVideoInfo.Yuv420,
        _ => (int?)null,
      };
    var (primaries, transfer, matrix) = _ColourCodes(descriptor);
    return new JpegXsVideoInfo {
      Width = width, CodedHeight = isFieldCoded ? height / 2 : height, Depth = depth is >= 8 and <= 16 ? depth : 0, Sampling = sampling,
      Fields = !isFieldCoded ? JpegXsFields.Progressive : descriptor.Int(0x3212) == 2 ? JpegXsFields.BottomFirst : JpegXsFields.TopFirst,
      FrameRate = JpegXsVideoInfo.CanState(editRate) ? editRate : isFieldCoded ? new(25, 1) : Rational.Unknown,
      Profile = Stated(MxfWriter.JXS_PROFILE), Level = Stated(MxfWriter.JXS_LEVEL),
      Colours = ((byte)primaries, (byte)transfer, (byte)matrix, isLumaChroma ? descriptor.Int(0x3304) == 0 : descriptor.Int(0x3407) is null or 0),
    }.ToDescriptor();
  }

  /// <summary>
  /// An <c>mjp2</c> sample entry that tells what a bare codestream cannot: that a CDCI descriptor's components are
  /// luma and chroma, their range and matrix, and for either kind of descriptor the colour of a wide or HDR picture.
  /// </summary>
  private static byte[] _Jpeg2000SampleEntry(MxfSet? descriptor, int width, int height) {
    if (width is <= 0 or > ushort.MaxValue || height is <= 0 or > ushort.MaxValue)
      return [];

    if (descriptor?.Type is not (MxfLabels.SetCdciDescriptor or MxfLabels.SetRgbaDescriptor))
      return [];

    var isLumaChroma = descriptor.Type == MxfLabels.SetCdciDescriptor;
    var depth = isLumaChroma ? descriptor.Int(0x3301) ?? 8 : descriptor.Raw(0x3401) is { Length: >= 2 } layout ? layout[1] : 8;
    var fullRange = isLumaChroma ? descriptor.Int(0x3304) == 0 : descriptor.Int(0x3407) is null or 0;
    var (primaries, transfer, matrix) = _ColourCodes(descriptor);
    var colour = RawImageColorInfo.FromCodePoints(primaries, transfer, matrix, fullRange);
    var codePoints = Codecs.Jpeg2000.Jpeg2000PictureWriter.NeedsCodePoints(colour);
    if (!isLumaChroma && codePoints == null || depth is < 1 or > 16)
      return [];

    var spaces = isLumaChroma ? Codecs.Jpeg2000.Jpeg2000PictureWriter.LumaChromaSpaces(colour, width, height) : [Codecs.Jpeg2000.Jpeg2000PictureHeader.SRGB];
    var bits = (byte)(depth - 1);
    return Mj2.Mj2Writer.SampleEntry(
      new(width, height, [bits, bits, bits], [1, 1, 1]), height, 1,
      Codecs.Jpeg2000.Jpeg2000PictureWriter.Header(width, height, 3, (int)depth, spaces, codePoints));
  }

  private static MxfTrack? _DescribeTrack(
    int index, MxfSet materialTrack, MxfSet sourceTrack, MxfSet? descriptor, MxfPartition header,
    ReadOnlySpan<byte> dataDefinition, Rational editRate, long duration, uint bodySid, uint indexSid,
    bool isAtom, bool cryptographic, byte[]? cfaLayout = null, MxfSet? codestream = null, string? language = null) {
    var trackNumber = (uint)(sourceTrack.Int(0x4804) ?? 0);
    var containerLabel = descriptor != null ? descriptor.Label(0x3004) : [];
    if (containerLabel.IsEmpty && header.EssenceContainers.Length > 0)
      containerLabel = header.EssenceContainers[0];

    var encrypted = cryptographic || MxfLabels.Matches(containerLabel, MxfLabels.EncryptedEssenceContainer, 14);

    var kind = MxfLabels.Matches(dataDefinition, MxfLabels.DataDefinitionPicture, 13) || dataDefinition.SequenceEqual(MxfLabels.DataDefinitionLegacyPicture)
      ? MediaStreamKind.Video
      : MxfLabels.Matches(dataDefinition, MxfLabels.DataDefinitionSound, 13) || dataDefinition.SequenceEqual(MxfLabels.DataDefinitionLegacySound)
        ? MediaStreamKind.Audio
        : MxfLabels.Matches(dataDefinition, MxfLabels.DataDefinitionData, 13)
          ? MediaStreamKind.Data
          : MediaStreamKind.Unknown;

    var containerEntry = MxfLabels.FindContainer(containerLabel);
    if (kind == MediaStreamKind.Unknown && containerEntry is { } byContainer)
      kind = byContainer.Kind;

    var codingLabel = descriptor == null ? [] : descriptor.Label(kind switch {
      MediaStreamKind.Audio => 0x3D06,
      MediaStreamKind.Data => 0x3E01,
      _ => 0x3201,
    });
    var coding = MxfLabels.FindCoding(codingLabel);
    var sonyRaw = kind == MediaStreamKind.Video ? MxfLabels.SonyRawCodingName(codingLabel) : null;
    if (kind == MediaStreamKind.Video && sonyRaw == null && coding == null && MxfLabels.IsSonyXocnContainer(containerLabel))
      sonyRaw = "Sony X-OCN";

    var codec = sonyRaw != null ? CodecTag.None
      : coding is { Codec.Value: not 0 } byCoding ? byCoding.Codec : containerEntry?.Codec ?? CodecTag.None;

    var arrirawPrecision = MxfLabels.ArrirawPrecision(codec);
    var isArriraw = arrirawPrecision != 0 || containerEntry?.WrappingRule == MxfWrappingRule.ArrirawFrame;

    // RDD 36 names the ProRes profile in byte 14 of its coding label.
    if (codec == CodecTag.FromCharacters("apcn") && codingLabel.Length >= 16 && codingLabel[12] == 0x03 && codingLabel[13] == 0x06)
      codec = MxfLabels.ProResTagForProfile(codingLabel[14]);

    // OP-Atom holds one clip per file whatever its container label says (FFmpeg's mxf_parse_structural_metadata).
    var wrapping = isAtom ? MxfWrapping.Clip : MxfLabels.WrappingOf(containerLabel);
    if (wrapping == MxfWrapping.Unknown)
      wrapping = MxfWrapping.Frame;

    var codecId = !codingLabel.IsEmpty ? MxfLabels.ToUrn(codingLabel)
      : !containerLabel.IsEmpty ? MxfLabels.ToUrn(containerLabel)
      : null;
    if (sonyRaw != null)
      codecId = $"{sonyRaw} ({codecId})";

    var name = materialTrack.Text(0x4802) ?? sourceTrack.Text(0x4802);
    if (encrypted)
      name = "encrypted essence";

    if (kind == MediaStreamKind.Audio) {
      var sampleRate = descriptor?.Rational(0x3D03) ?? Rational.Unknown;
      var rate = sampleRate.IsKnown ? (int)Math.Round((double)sampleRate.Numerator / sampleRate.Denominator) : 0;
      var channels = (int)(descriptor?.Int(0x3D07) ?? 0);
      var bits = (int)(descriptor?.Int(0x3D01) ?? 0);
      var blockAlign = (int)(descriptor?.Int(0x3D0A) ?? 0);
      if (blockAlign <= 0 && channels > 0 && bits > 0)
        blockAlign = channels * ((bits + 7) / 8);

      var isPcm = codec == CodecTag.FromCharacters("sowt");
      return new() {
        Info = new() {
          Index = index,
          Kind = kind,
          Codec = codec,
          CodecId = isPcm ? "A_PCM/INT/LIT" : codecId,
          TimeBase = rate > 0 ? new Rational(1, rate) : Rational.Unknown,
          DeclaredFrameCount = duration > 0 ? duration : null,
          SampleRate = rate,
          Channels = channels,
          BitsPerSample = bits,
          Language = language,
          Name = name,
        },
        TrackNumber = trackNumber,
        TrackId = (uint)(sourceTrack.Int(0x4801) ?? 0),
        BodySid = bodySid,
        IndexSid = indexSid,
        Wrapping = wrapping,
        EditRate = editRate,
        Duration = duration,
        BlockAlign = blockAlign,
        IsEncrypted = encrypted,
      };
    }

    var width = (int)(descriptor?.Int(0x3203) ?? 0);
    var height = (int)(descriptor?.Int(0x3202) ?? 0);
    // ST 377-1 G.2.7: separate fields store a field's height; FFmpeg doubles segmented frames too, ProRes aside.
    var layout = descriptor?.Int(0x320C) ?? 0;
    var isProRes = codec.ToString().StartsWith("ap", StringComparison.Ordinal);
    if (layout == 1 || (layout == 4 && !isProRes))
      height *= 2;

    // ST 2124 gives interlaced frames a label of their own; in a clip only the layout tells.
    var isFieldCoded = codec == JpegXsVideoInfo.Codec && (containerLabel.Length > 14 && containerLabel[14] == 0x02 || layout is 1 or 4 && wrapping == MxfWrapping.Clip);

    // D-10 and AVC-Intra present in storage order though their codecs could reorder (FFmpeg's mxf_is_intra_only).
    var isIntraOnly = MxfLabels.Matches(containerLabel, MxfLabels.IntraOnlyD10Container, 14)
                      || MxfLabels.Matches(codingLabel, MxfLabels.IntraOnlyAvcCoding, 14)
                      || MxfLabels.Matches(codingLabel, MxfLabels.IntraOnlyJpeg2000Coding, 14);
    var isLongGop = !isIntraOnly
                    && (codec == CodecTag.FromCharacters("MPG2") || codec == CodecTag.FromCharacters("H264")
                        || codec == CodecTag.FromCharacters("mp4v") || codec == CodecTag.FromCharacters("WVC1"));

    return new() {
      Info = new() {
        Index = index,
        Kind = kind,
        Codec = codec,
        CodecId = codecId,
        TimeBase = editRate.IsKnown ? new Rational(editRate.Denominator, editRate.Numerator) : Rational.Unknown,
        FrameRate = kind == MediaStreamKind.Video ? editRate : Rational.Unknown,
        DeclaredFrameCount = duration > 0 ? duration : null,
        Width = Math.Max(0, width),
        Height = Math.Max(0, height),
        BitsPerPixel = isArriraw ? arrirawPrecision : codec == CodecTag.FromCharacters("UYVY") ? 16 : codec == CodecTag.FromCharacters("v210") ? 20 : 0,
        CodecPrivateData = isArriraw && cfaLayout != null ? cfaLayout
          : codec == JpegXsVideoInfo.Codec ? _JpegXsDescriptor(descriptor, codestream, width, height, isFieldCoded, editRate)
          : codec == CodecTag.FromCharacters("mjp2") && layout == 0 ? _Jpeg2000SampleEntry(descriptor, width, height) : ReadOnlyMemory<byte>.Empty,
        Name = name,
      },
      TrackNumber = trackNumber,
      TrackId = (uint)(sourceTrack.Int(0x4801) ?? 0),
      BodySid = bodySid,
      IndexSid = indexSid,
      Wrapping = wrapping,
      EditRate = editRate,
      Duration = duration,
      IsEncrypted = encrypted,
      IsLongGop = isLongGop,
      IsArriraw = isArriraw,
      IsFieldCoded = isFieldCoded,
      ImageStartOffset = isArriraw ? descriptor?.Int(0x3213) ?? 0 : 0,
      ClaimsArriLegacyPicture = isArriraw && descriptor?.Type == MxfLabels.SetArriLegacyPictureDescriptor,
    };
  }

  private static MxfTrack _Unreferenced(int index, MxfElement element) {
    var kind = element.ItemType switch {
      0x15 or 0x05 => MediaStreamKind.Video,
      0x16 or 0x06 => MediaStreamKind.Audio,
      _ => MediaStreamKind.Data,
    };

    Span<byte> key = stackalloc byte[16];
    BinaryPrimitives.WriteUInt128BigEndian(key, element.Key);
    return new() {
      Info = new() {
        Index = index,
        Kind = kind,
        CodecId = MxfLabels.ToUrn(key),
        Name = "unreferenced essence",
      },
      TrackNumber = element.TrackNumber,
      BodySid = element.BodySid,
      Wrapping = MxfWrapping.Frame,
      IsUnreferenced = true,
    };
  }

  private static string? _FormatTimecode(MxfSet component) {
    var start = component.Int(0x1501);
    var fps = (int)(component.Int(0x1502) ?? 0);
    if (start is not { } frames || fps <= 0 || frames < 0)
      return null;

    var drop = (component.Int(0x1503) ?? 0) != 0 && fps % 30 == 0;
    if (drop) {
      // SMPTE 12M drop-frame: two frame numbers (four at 60) skipped every minute but every tenth.
      var dropFrames = fps / 15;
      var perTenMinutes = fps * 600 - dropFrames * 9;
      var perMinute = fps * 60 - dropFrames;
      var tens = frames / perTenMinutes;
      var rest = frames % perTenMinutes;
      frames += dropFrames * 9 * tens + (rest > dropFrames ? dropFrames * ((rest - dropFrames) / perMinute) : 0);
    }

    var ff = frames % fps;
    var seconds = frames / fps;
    return $"{seconds / 3600 % 24:D2}:{seconds / 60 % 60:D2}:{seconds % 60:D2}{(drop ? ';' : ':')}{ff:D2}";
  }

  /// <summary>A century; a damaged file that states more has no duration, instead of one a <see cref="TimeSpan"/> cannot hold.</summary>
  private const double _LONGEST_FILM_IN_SECONDS = 100 * 366 * 86400.0;

  private static VideoMetadata _BuildMetadata(
    List<MxfTrack> tracks, PackageInfo info, string operationalPattern, string? timecode, MxfPartition header, int runIn) {
    var texts = new List<TextMetadataEntry> {
      new("operational_pattern", operationalPattern),
      new("header_partition", header.StatusName),
    };
    if (timecode != null)
      texts.Add(new("timecode", timecode));
    if (info.Company != null)
      texts.Add(new("company_name", info.Company));
    if (info.Product != null)
      texts.Add(new("product_name", info.Product));
    if (info.Version != null)
      texts.Add(new("product_version", info.Version));
    if (runIn > 0)
      texts.Add(new("run_in", runIn.ToString(System.Globalization.CultureInfo.InvariantCulture)));

    TimeSpan? duration = null;
    var video = tracks.FirstOrDefault(static t => t.Info.Kind == MediaStreamKind.Video && t.EditRate.IsKnown && t.Duration > 0);
    if (video != null && video.Duration * (double)video.EditRate.Denominator / video.EditRate.Numerator is >= 0 and < _LONGEST_FILM_IN_SECONDS and var seconds)
      duration = TimeSpan.FromSeconds(seconds);

    return new() {
      Title = info.MaterialName,
      CreationTime = info.Created,
      EncodedBy = info.Product,
      Duration = duration,
      Streams = [.. tracks.Select(static t => new MediaStreamMetadata(t.Info.Index, t.Info.Kind, t.Info.Codec, t.Info.Language, t.Info.Name))],
      TextEntries = texts,
    };
  }
}

/// <summary>Where an index-table seek lands.</summary>
/// <param name="EditUnit">The edit unit asked for, in display order.</param>
/// <param name="StoredEditUnit">The storage position of the picture displayed there.</param>
/// <param name="KeyFrameStoredEditUnit">The storage position of the key frame decoding has to start from.</param>
/// <param name="FileOffset">Where in the buffer the stored picture's essence element starts.</param>
/// <param name="KeyFrameFileOffset">Where in the buffer the key frame's essence element starts.</param>
public readonly record struct MxfSeekPoint(
  long EditUnit,
  long StoredEditUnit,
  long KeyFrameStoredEditUnit,
  long FileOffset,
  long KeyFrameFileOffset);
