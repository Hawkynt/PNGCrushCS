using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Mpls;

/// <summary>
/// A Blu-ray movie playlist (<c>.mpls</c>) read as a container: the streams its first play item
/// makes selectable, and — when it was opened from a disc tree — the packets of the clips it plays,
/// one play item after the other on one timeline.
/// </summary>
/// <remarks>
/// A playlist holds no media of its own. Its clips are transport streams in the <c>STREAM</c> folder
/// beside the <c>PLAYLIST</c> folder, so packets can only be found for a playlist opened with
/// <see cref="FromFile"/>; opened from bytes it still states its streams, duration and chapters, and
/// walks no packets. The parsing is libbluray's, converted; see <see cref="MplsPlaylist"/>.
/// </remarks>
public sealed class MplsContainer : IVideoContainerReader<MplsContainer> {

  // The PIDs libbluray's m2ts_filter watches (decoders/hdmv_pids.h): the primary streams of a clip,
  // numbered from these in the order of the STN table.
  private const int _HDMV_PID_VIDEO = 0x1011;
  private const int _HDMV_PID_AUDIO_FIRST = 0x1100;
  private const int _HDMV_PID_PG_FIRST = 0x1200;
  private const int _HDMV_PID_IG_FIRST = 0x1400;

  private readonly MediaStreamInfo[] _streams;
  private readonly Dictionary<int, int> _streamByPid = [];
  private readonly byte[] _data;

  private MplsContainer(MplsPlaylist playlist, byte[] data, FileInfo? location) {
    this.Playlist = playlist;
    this._data = data;
    this.Location = location;

    var streams = new List<MediaStreamInfo>();
    if (playlist.PlayItems.Count > 0)
      foreach (var (category, stream) in playlist.PlayItems[0].Stn.All()) {
        var index = streams.Count;
        streams.Add(BluRayClips.Describe(index, stream.CodingType, stream.Pid, stream.Format, stream.Rate, stream.Language, _Name(category)));

        // Only a stream of the play item's own clip can be matched to that clip's packets; the other
        // entry types point into a sub path's clip.
        if (stream.StreamType == 1)
          this._streamByPid.TryAdd(stream.Pid, index);
      }

    this._streams = [.. streams];
  }

  /// <summary>The playlist itself.</summary>
  public MplsPlaylist Playlist { get; }

  /// <summary>Where the playlist was read from, or nothing for one read from bytes.</summary>
  public FileInfo? Location { get; }

  public static string PrimaryExtension => ".mpls";

  /// <summary><c>.mpls</c> on a Blu-ray disc, <c>.mpl</c> as AVCHD names the same file.</summary>
  public static string[] FileExtensions => [".mpls", ".mpl"];

  /// <summary>The signature <c>MPLS</c> and a version libbluray reads, at the start of the file.</summary>
  public static bool? MatchesSignature(ReadOnlySpan<byte> header) => MplsPlaylist.HasSignature(header) ? true : null;

  public static MplsContainer FromSpan(ReadOnlySpan<byte> data) {
    var playlist = MplsPlaylist.Parse(data);
    return new(playlist, data.ToArray(), null);
  }

  public static MplsContainer FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return new(MplsPlaylist.Parse(data), data, null);
  }

  /// <summary>Reads a playlist and remembers where it is, so its clips can be found beside it.</summary>
  public static MplsContainer FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    if (!file.Exists)
      throw new FileNotFoundException("Movie playlist not found.", file.FullName);

    var data = File.ReadAllBytes(file.FullName);
    return new(MplsPlaylist.Parse(data), data, file);
  }

  /// <summary>The streams of the first play item's STN table, in the order the table lists them.</summary>
  public static IReadOnlyList<MediaStreamInfo> Streams(MplsContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    return container._streams;
  }

  /// <summary>
  /// The packets of every play item's clip, one play item after the other, each moved to continue
  /// where the one before ended.
  /// </summary>
  /// <remarks>
  /// A packet of play item <c>k</c> is moved by twice (the summed lengths of the items before it,
  /// minus its own in time) — twice because the playlist counts in 45 kHz and the clip in 90 kHz — so
  /// item 0 starts at zero and every later item continues the timeline. The whole clip is read and
  /// its primary audio, video and graphics units cut to the play item's in and out times the way
  /// libbluray's <c>m2ts_filter</c> cuts them: a stream is dropped until a unit due between the two
  /// times arrives, and dropped again from the first unit due after the out time (at it, for
  /// graphics). Streams of a sub path's clip are listed but carry no packets.
  /// </remarks>
  public static IEnumerable<CodedPacket> ReadPackets(MplsContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    return _Walk(container);
  }

  private static IEnumerable<CodedPacket> _Walk(MplsContainer container) {
    if (container.Location == null)
      yield break;

    long start = 0;
    foreach (var item in container.Playlist.PlayItems) {
      var clip = BluRayClips.Find(container.Location, item.Clip.ClipId, item.Clip.CodecId);
      var offset = 2 * (start - item.InTime);
      start += item.Length;
      if (clip == null)
        continue;

      var filter = new _ClipFilter(item);
      foreach (var packet in BluRayClips.Demux(clip, container._streamByPid, offset, filter.Keep))
        yield return packet;
    }
  }

  /// <summary>What the playlist says about itself: its length, its chapters, and its own bytes.</summary>
  public static VideoMetadata Metadata(MplsContainer container) {
    ArgumentNullException.ThrowIfNull(container);

    var playlist = container.Playlist;
    var starts = playlist.PlayItemStarts();
    var texts = new List<TextMetadataEntry>();
    var entries = new List<ContainerMetadataEntry> { new("MPLS", "playlist", 0, container._data) };
    var chapter = 0;
    foreach (var mark in playlist.Marks) {
      var record = new BluRayWriter();
      mark.Write(record);
      entries.Add(new("MPLS", "mark", mark.MarkType, record.ToArray()));

      if (mark.MarkType != MplsMark.ENTRY || mark.PlayItemRef >= starts.Length)
        continue;

      var at = starts[mark.PlayItemRef] + ((long)mark.Time - playlist.PlayItems[mark.PlayItemRef].InTime);
      var time = TimeSpan.FromTicks(Math.Max(0, at) * 2000 / 9);
      texts.Add(new($"Chapter {++chapter}", time.ToString(@"hh\:mm\:ss\.fff", CultureInfo.InvariantCulture)));
    }

    var streams = new MediaStreamMetadata[container._streams.Length];
    for (var i = 0; i < streams.Length; ++i)
      streams[i] = BluRayClips.Metadata(container._streams[i]);

    return new() {
      Duration = playlist.Duration,
      Streams = streams,
      TextEntries = texts,
      ContainerEntries = entries,
    };
  }

  private static string? _Name(MplsStreamCategory category) => category switch {
    MplsStreamCategory.PipPresentationGraphics => "Picture-in-picture subtitles",
    MplsStreamCategory.InteractiveGraphics => "Interactive graphics",
    MplsStreamCategory.SecondaryAudio => "Secondary audio",
    MplsStreamCategory.SecondaryVideo => "Secondary video",
    MplsStreamCategory.DolbyVision => "Dolby Vision enhancement layer",
    _ => null,
  };

  /// <summary>libbluray's m2ts_filter, one coded unit at a time instead of one transport packet at a time.</summary>
  /// <remarks>
  /// The filter only ever looks at the PES header that begins a unit, so deciding per unit is the
  /// same decision. It watches the HDMV PIDs of the play item's primary streams and nothing else.
  /// </remarks>
  private sealed class _ClipFilter {

    private readonly long _in;
    private readonly long _out;
    private readonly HashSet<int> _wiping = [];
    private readonly HashSet<int> _passing = [];
    private readonly HashSet<int> _graphics = [];

    public _ClipFilter(MplsPlayItem item) {
      this._in = 2L * item.InTime;
      this._out = 2L * item.OutTime;
      var stn = item.Stn;
      for (var i = 0; i < stn.Video.Count; ++i)
        this._wiping.Add(_HDMV_PID_VIDEO + i);
      for (var i = 0; i < stn.Audio.Count; ++i)
        this._wiping.Add(_HDMV_PID_AUDIO_FIRST + i);
      for (var i = 0; i < stn.InteractiveGraphics.Count; ++i)
        this._graphics.Add(_HDMV_PID_IG_FIRST + i);
      for (var i = 0; i < stn.PresentationGraphics.Count; ++i)
        this._graphics.Add(_HDMV_PID_PG_FIRST + i);
      this._wiping.UnionWith(this._graphics);
    }

    public bool Keep(int pid, CodedPacket packet) {
      var pts = packet.PresentationTimestamp ?? -1;
      if (this._wiping.Contains(pid) && pts >= this._in && pts <= this._out) {
        this._wiping.Remove(pid);
        this._passing.Add(pid);
      }

      if (this._passing.Contains(pid) && pts >= this._out && (pts > this._out || this._graphics.Contains(pid))) {
        this._passing.Remove(pid);
        this._wiping.Add(pid);
      }

      return !this._wiping.Contains(pid);
    }
  }
}
