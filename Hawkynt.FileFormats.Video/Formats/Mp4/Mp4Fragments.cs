using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using FileFormat.Riff;

namespace FileFormat.Mp4;

/// <summary>Where a track's samples come from: its own sample tables, or the movie fragments.</summary>
internal interface IMp4SampleSource {

  /// <summary>How many samples the track holds.</summary>
  long SampleCount { get; }

  /// <summary>The duration every sample shares, or zero when they differ.</summary>
  long ConstantSampleDuration { get; }

  /// <summary>Walks every sample, in storage order.</summary>
  IEnumerable<Mp4Sample> Walk();
}

/// <summary>The samples of one track as its movie fragments describe them.</summary>
/// <remarks>
/// Gathered once, when the file is opened, because a fragment's samples are not addressable any
/// other way: each <c>trun</c> states its samples relative to a base the <c>tfhd</c> before it chose,
/// and the decode time of each continues from the <c>tfdt</c> of its fragment. What is kept is one
/// small record per sample, never a sample's bytes.
/// </remarks>
internal sealed class Mp4FragmentSamples(List<Mp4Sample> samples) : IMp4SampleSource {

  public long SampleCount => samples.Count;

  public long ConstantSampleDuration {
    get {
      if (samples.Count == 0)
        return 0;

      var first = samples[0].Duration;
      foreach (var sample in samples)
        if (sample.Duration != first)
          return 0;

      return first;
    }
  }

  public IEnumerable<Mp4Sample> Walk() => samples;
}

/// <summary>
/// Reads the movie fragments of a fragmented ISO base media file (ISO/IEC 14496-12 §8.8): what a
/// DASH or CMAF segment, an HLS fMP4 segment and a live recording all are.
/// </summary>
/// <remarks>
/// The rules for where a fragment's sample bytes are follow FFmpeg's LGPL-2.1-or-later
/// <c>libavformat/mov.c</c> (<c>mov_read_tfhd</c>, <c>mov_read_trun</c>), which is how the files a
/// player meets are actually written: an explicit base data offset wins, then
/// <c>default-base-is-moof</c>, and otherwise a track fragment continues where the previous run's
/// data ended, starting at the <c>moof</c> itself. Sample defaults cascade from <c>trun</c> to
/// <c>tfhd</c> to the <c>trex</c> of <c>mvex</c>. A sample is a sync sample when its flags state
/// neither <c>sample_is_non_sync_sample</c> nor a dependency on another sample.
/// </remarks>
internal static class Mp4Fragments {

  private static readonly FourCC _MOVIE_EXTENDS = new("mvex");
  private static readonly FourCC _TRACK_EXTENDS = new("trex");
  private static readonly FourCC _MOVIE_FRAGMENT = new("moof");
  private static readonly FourCC _TRACK_FRAGMENT = new("traf");
  private static readonly FourCC _TRACK_FRAGMENT_HEADER = new("tfhd");
  private static readonly FourCC _TRACK_FRAGMENT_DECODE_TIME = new("tfdt");
  private static readonly FourCC _TRACK_RUN = new("trun");

  private const int _FULL_BOX_PREFIX = 4;

  private const uint _TFHD_BASE_DATA_OFFSET = 0x000001;
  private const uint _TFHD_SAMPLE_DESCRIPTION_INDEX = 0x000002;
  private const uint _TFHD_DEFAULT_DURATION = 0x000008;
  private const uint _TFHD_DEFAULT_SIZE = 0x000010;
  private const uint _TFHD_DEFAULT_FLAGS = 0x000020;
  private const uint _TFHD_DEFAULT_BASE_IS_MOOF = 0x020000;

  private const uint _TRUN_DATA_OFFSET = 0x000001;
  private const uint _TRUN_FIRST_SAMPLE_FLAGS = 0x000004;
  private const uint _TRUN_SAMPLE_DURATION = 0x000100;
  private const uint _TRUN_SAMPLE_SIZE = 0x000200;
  private const uint _TRUN_SAMPLE_FLAGS = 0x000400;
  private const uint _TRUN_SAMPLE_CTS = 0x000800;

  /// <summary><c>sample_is_non_sync_sample</c> of the sample flags.</summary>
  private const uint _SAMPLE_IS_NON_SYNC = 0x00010000;

  /// <summary><c>sample_depends_on</c> = 1: this sample depends on others.</summary>
  private const uint _SAMPLE_DEPENDS_YES = 0x01000000;

  /// <summary>The per-track defaults <c>trex</c> states.</summary>
  private readonly record struct TrackDefaults(uint Duration, uint Size, uint Flags);

  /// <summary>Whether the file holds any movie fragment at all.</summary>
  internal static bool IsFragmented(ReadOnlyMemory<byte> file) {
    foreach (var box in BoxScanner.Walk(file, 0, file.Length))
      if (box.Type == _MOVIE_FRAGMENT)
        return true;

    return false;
  }

  /// <summary>Walks every fragment of the file and returns the samples it holds, per <c>track_ID</c>.</summary>
  /// <param name="file">The whole file — for a segmented presentation, its initialisation section and media segments end to end.</param>
  /// <param name="structure">Where the <c>moov</c> lives, which holds <c>mvex</c>.</param>
  /// <param name="movie">The <c>moov</c> box.</param>
  /// <param name="shifts">Each track's edit-list shift, by <c>track_ID</c>.</param>
  internal static Dictionary<uint, List<Mp4Sample>> Read(
    ReadOnlyMemory<byte> file, ReadOnlyMemory<byte> structure, Mp4Box movie, IReadOnlyDictionary<uint, long> shifts) {
    var defaults = _ReadTrackExtends(structure, movie);
    var result = new Dictionary<uint, List<Mp4Sample>>();
    var nextDecodeTime = new Dictionary<uint, long>();

    foreach (var moof in BoxScanner.Walk(file, 0, file.Length)) {
      if (moof.Type != _MOVIE_FRAGMENT)
        continue;

      long implicitOffset = moof.Offset;
      foreach (var traf in BoxScanner.Children(file, moof)) {
        if (traf.Type != _TRACK_FRAGMENT)
          continue;

        implicitOffset = _ReadTrackFragment(file, moof, traf, defaults, shifts, result, nextDecodeTime, implicitOffset);
      }
    }

    return result;
  }

  /// <summary>Reads <c>trex</c> out of <c>mvex</c>: the defaults every fragment of a track starts from.</summary>
  private static Dictionary<uint, TrackDefaults> _ReadTrackExtends(ReadOnlyMemory<byte> structure, Mp4Box movie) {
    var result = new Dictionary<uint, TrackDefaults>();
    foreach (var extends in BoxScanner.Children(structure, movie)) {
      if (extends.Type != _MOVIE_EXTENDS)
        continue;

      foreach (var box in BoxScanner.Children(structure, extends)) {
        if (box.Type != _TRACK_EXTENDS || box.Body.Length < _FULL_BOX_PREFIX + 20)
          continue;

        var span = box.Body.Span[_FULL_BOX_PREFIX..];
        var trackId = BinaryPrimitives.ReadUInt32BigEndian(span);
        // track_ID, default_sample_description_index, duration, size, flags.
        result[trackId] = new(
          BinaryPrimitives.ReadUInt32BigEndian(span[8..]),
          BinaryPrimitives.ReadUInt32BigEndian(span[12..]),
          BinaryPrimitives.ReadUInt32BigEndian(span[16..]));
      }
    }

    return result;
  }

  private static long _ReadTrackFragment(
    ReadOnlyMemory<byte> file,
    Mp4Box moof,
    Mp4Box traf,
    Dictionary<uint, TrackDefaults> trackDefaults,
    IReadOnlyDictionary<uint, long> shifts,
    Dictionary<uint, List<Mp4Sample>> result,
    Dictionary<uint, long> nextDecodeTime,
    long implicitOffset) {
    Mp4Box? header = null;
    long? baseDecodeTime = null;
    foreach (var box in BoxScanner.Children(file, traf)) {
      if (box.Type == _TRACK_FRAGMENT_HEADER)
        header ??= box;
      else if (box.Type == _TRACK_FRAGMENT_DECODE_TIME && box.Body.Length >= _FULL_BOX_PREFIX + 4) {
        var span = box.Body.Span;
        baseDecodeTime = span[0] == 1 && span.Length >= _FULL_BOX_PREFIX + 8
          ? (long)BinaryPrimitives.ReadUInt64BigEndian(span[_FULL_BOX_PREFIX..])
          : BinaryPrimitives.ReadUInt32BigEndian(span[_FULL_BOX_PREFIX..]);
      }
    }

    if (header is not { } tfhd || tfhd.Body.Length < _FULL_BOX_PREFIX + 4)
      throw new InvalidDataException($"Track fragment at offset {traf.Offset} has no '{_TRACK_FRAGMENT_HEADER}'.");

    var headerSpan = tfhd.Body.Span;
    var flags = BinaryPrimitives.ReadUInt32BigEndian(headerSpan) & 0x00FFFFFF;
    var trackId = BinaryPrimitives.ReadUInt32BigEndian(headerSpan[_FULL_BOX_PREFIX..]);
    var at = _FULL_BOX_PREFIX + 4;

    var defaults = trackDefaults.GetValueOrDefault(trackId);
    long baseOffset;
    if ((flags & _TFHD_BASE_DATA_OFFSET) != 0) {
      baseOffset = (long)_Read64(headerSpan, ref at, tfhd);
    } else
      baseOffset = (flags & _TFHD_DEFAULT_BASE_IS_MOOF) != 0 ? moof.Offset : implicitOffset;

    if ((flags & _TFHD_SAMPLE_DESCRIPTION_INDEX) != 0)
      _Read32(headerSpan, ref at, tfhd);
    var defaultDuration = (flags & _TFHD_DEFAULT_DURATION) != 0 ? _Read32(headerSpan, ref at, tfhd) : defaults.Duration;
    var defaultSize = (flags & _TFHD_DEFAULT_SIZE) != 0 ? _Read32(headerSpan, ref at, tfhd) : defaults.Size;
    var defaultFlags = (flags & _TFHD_DEFAULT_FLAGS) != 0 ? _Read32(headerSpan, ref at, tfhd) : defaults.Flags;

    if (!result.TryGetValue(trackId, out var samples))
      result[trackId] = samples = [];

    var decodeTime = baseDecodeTime ?? nextDecodeTime.GetValueOrDefault(trackId);
    var shift = shifts.GetValueOrDefault(trackId);
    var dataOffset = baseOffset;

    foreach (var run in BoxScanner.Children(file, traf)) {
      if (run.Type != _TRACK_RUN)
        continue;

      var span = run.Body.Span;
      if (span.Length < _FULL_BOX_PREFIX + 4)
        throw new InvalidDataException($"'{_TRACK_RUN}' at offset {run.Offset} is too short to hold its sample count.");

      var version = span[0];
      var runFlags = BinaryPrimitives.ReadUInt32BigEndian(span) & 0x00FFFFFF;
      var cursor = _FULL_BOX_PREFIX;
      var count = _Read32(span, ref cursor, run);
      if ((runFlags & _TRUN_DATA_OFFSET) != 0)
        dataOffset = baseOffset + (int)_Read32(span, ref cursor, run);
      var firstFlags = (runFlags & _TRUN_FIRST_SAMPLE_FLAGS) != 0 ? _Read32(span, ref cursor, run) : (uint?)null;

      var perSample = 4 * (((runFlags & _TRUN_SAMPLE_DURATION) != 0 ? 1 : 0) + ((runFlags & _TRUN_SAMPLE_SIZE) != 0 ? 1 : 0)
                           + ((runFlags & _TRUN_SAMPLE_FLAGS) != 0 ? 1 : 0) + ((runFlags & _TRUN_SAMPLE_CTS) != 0 ? 1 : 0));

      // The count is the writer's word and the entries are what is there; a count larger than the box
      // can hold is a damaged run, and believing it would allocate for samples nothing describes.
      if (perSample != 0 && count > (uint)((span.Length - cursor) / perSample))
        throw new InvalidDataException($"'{_TRACK_RUN}' at offset {run.Offset} claims {count} samples, more than its {span.Length} bytes describe.");

      for (var i = 0u; i < count; ++i) {
        var duration = (runFlags & _TRUN_SAMPLE_DURATION) != 0 ? _Read32(span, ref cursor, run) : defaultDuration;
        var size = (runFlags & _TRUN_SAMPLE_SIZE) != 0 ? _Read32(span, ref cursor, run) : defaultSize;
        var sampleFlags = (runFlags & _TRUN_SAMPLE_FLAGS) != 0 ? _Read32(span, ref cursor, run) : i == 0 && firstFlags is { } f ? f : defaultFlags;
        var composition = 0L;
        if ((runFlags & _TRUN_SAMPLE_CTS) != 0) {
          var raw = _Read32(span, ref cursor, run);
          composition = version == 0 ? raw : (int)raw;
        }

        if (dataOffset < 0 || size > int.MaxValue || dataOffset + size > file.Length)
          throw new InvalidDataException(
            $"Fragment sample of track {trackId} is stated as {size} bytes at offset {dataOffset}, which is not inside {file.Length} bytes.");

        var sync = (sampleFlags & (_SAMPLE_IS_NON_SYNC | _SAMPLE_DEPENDS_YES)) == 0;
        samples.Add(new(dataOffset, (int)size, decodeTime + shift, decodeTime + composition + shift, duration, sync));
        dataOffset += size;
        decodeTime += duration;
      }
    }

    nextDecodeTime[trackId] = decodeTime;
    return dataOffset;
  }

  private static uint _Read32(ReadOnlySpan<byte> span, ref int at, Mp4Box box) {
    if (at + 4 > span.Length)
      throw new InvalidDataException($"'{box.Type}' at offset {box.Offset} ends in the middle of a field.");

    var value = BinaryPrimitives.ReadUInt32BigEndian(span[at..]);
    at += 4;
    return value;
  }

  private static ulong _Read64(ReadOnlySpan<byte> span, ref int at, Mp4Box box) {
    if (at + 8 > span.Length)
      throw new InvalidDataException($"'{box.Type}' at offset {box.Offset} ends in the middle of a field.");

    var value = BinaryPrimitives.ReadUInt64BigEndian(span[at..]);
    at += 8;
    return value;
  }
}
