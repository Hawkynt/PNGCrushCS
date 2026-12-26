using System;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Mpls;

/// <summary>
/// A Blu-ray clip information file (<c>.clpi</c>) read as a container: the streams its program info
/// declares, and — when it was opened from a disc tree — the packets of the clip it describes.
/// </summary>
/// <remarks>
/// The clip itself is the transport stream of the same name in the <c>STREAM</c> folder beside the
/// <c>CLIPINF</c> folder, so packets are only found for a file opened with <see cref="FromFile"/>.
/// The parsing is libbluray's, converted; see <see cref="ClpiClipInfo"/>.
/// </remarks>
public sealed class ClpiContainer : IVideoContainerReader<ClpiContainer> {

  private readonly MediaStreamInfo[] _streams;
  private readonly Dictionary<int, int> _streamByPid = [];
  private readonly byte[] _data;

  private ClpiContainer(ClpiClipInfo clip, byte[] data, FileInfo? location) {
    this.ClipInfo = clip;
    this._data = data;
    this.Location = location;

    var streams = new List<MediaStreamInfo>();
    foreach (var program in clip.Programs)
      foreach (var stream in program.Streams) {
        var index = streams.Count;
        streams.Add(BluRayClips.Describe(index, stream.CodingType, stream.Pid, stream.Format, stream.Rate, stream.Language, null));
        this._streamByPid.TryAdd(stream.Pid, index);
      }

    this._streams = [.. streams];
  }

  /// <summary>The clip information itself.</summary>
  public ClpiClipInfo ClipInfo { get; }

  /// <summary>Where the file was read from, or nothing for one read from bytes.</summary>
  public FileInfo? Location { get; }

  public static string PrimaryExtension => ".clpi";

  /// <summary><c>.clpi</c> on a Blu-ray disc, <c>.cpi</c> as AVCHD names the same file.</summary>
  public static string[] FileExtensions => [".clpi", ".cpi"];

  /// <summary>The signature <c>HDMV</c> and a version libbluray reads, at the start of the file.</summary>
  /// <remarks>
  /// Eight bytes that must all match; no other container here begins with <c>HDMV</c>, and a Blu-ray
  /// transport stream, which does carry the letters in its registration descriptors, begins with a
  /// four-byte arrival timestamp and a sync byte instead.
  /// </remarks>
  public static bool? MatchesSignature(ReadOnlySpan<byte> header) => ClpiClipInfo.HasSignature(header) ? true : null;

  public static ClpiContainer FromSpan(ReadOnlySpan<byte> data) {
    var clip = ClpiClipInfo.Parse(data);
    return new(clip, data.ToArray(), null);
  }

  public static ClpiContainer FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return new(ClpiClipInfo.Parse(data), data, null);
  }

  /// <summary>Reads a clip information file and remembers where it is, so its clip can be found beside it.</summary>
  public static ClpiContainer FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    if (!file.Exists)
      throw new FileNotFoundException("Clip information file not found.", file.FullName);

    var data = File.ReadAllBytes(file.FullName);
    return new(ClpiClipInfo.Parse(data), data, file);
  }

  /// <summary>The streams of every program of the clip, in the order the program info lists them.</summary>
  public static IReadOnlyList<MediaStreamInfo> Streams(ClpiContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    return container._streams;
  }

  /// <summary>The packets of the clip on the listed PIDs, with the clip's own 90 kHz timestamps.</summary>
  public static IEnumerable<CodedPacket> ReadPackets(ClpiContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    return _Walk(container);
  }

  private static IEnumerable<CodedPacket> _Walk(ClpiContainer container) {
    var name = container.Location == null ? null : Path.GetFileNameWithoutExtension(container.Location.Name);
    var clip = name == null ? null : BluRayClips.Find(container.Location, name, "M2TS");
    if (clip == null)
      yield break;

    foreach (var packet in BluRayClips.Demux(clip, container._streamByPid, 0, null))
      yield return packet;
  }

  /// <summary>What the clip says about itself: how long its STC sequences present for, and its own bytes.</summary>
  public static VideoMetadata Metadata(ClpiContainer container) {
    ArgumentNullException.ThrowIfNull(container);

    long ticks45 = 0;
    foreach (var atc in container.ClipInfo.AtcSequences)
      foreach (var stc in atc.StcSequences)
        if (stc.PresentationEndTime > stc.PresentationStartTime)
          ticks45 += stc.PresentationEndTime - stc.PresentationStartTime;

    var streams = new MediaStreamMetadata[container._streams.Length];
    for (var i = 0; i < streams.Length; ++i)
      streams[i] = BluRayClips.Metadata(container._streams[i]);

    return new() {
      Duration = ticks45 > 0 ? TimeSpan.FromTicks(ticks45 * 2000 / 9) : null,
      Streams = streams,
      ContainerEntries = [new("CLPI", "clip information", 0, container._data)],
    };
  }
}
