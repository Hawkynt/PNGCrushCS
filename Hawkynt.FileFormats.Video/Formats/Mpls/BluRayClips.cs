using System;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;
using FileFormat.MpegTs;

namespace FileFormat.Mpls;

/// <summary>Finds a Blu-ray clip's transport stream beside its navigation files and walks its packets.</summary>
internal static class BluRayClips {

  private static readonly Rational _TIME_BASE = new(1, 90000);

  /// <summary>
  /// The <c>.m2ts</c> of a clip, looked for in the <c>STREAM</c> folder beside the folder the playlist
  /// or clip information file is in, or nothing where there is no such file.
  /// </summary>
  /// <remarks>
  /// libbluray names an <c>M2TS</c> clip <c>xxxxx.m2ts</c> and an <c>FMTS</c> clip <c>xxxxx.fmts</c>.
  /// The upper-case spellings a disc copied from a case-insensitive file system ends up with are
  /// tried as well, and so are AVCHD's <c>.MTS</c>, whose playlists are <c>.MPL</c> and whose clip
  /// information files are <c>.CPI</c>.
  /// </remarks>
  public static FileInfo? Find(FileInfo? navigationFile, string clipId, string codecId) {
    if (navigationFile?.Directory?.Parent is not { } bdmv)
      return null;

    var stream = Path.Combine(bdmv.FullName, "STREAM");
    string[] suffixes = codecId == "FMTS"
      ? [".fmts", ".FMTS", ".m2ts", ".M2TS"]
      : [".m2ts", ".M2TS", ".mts", ".MTS"];
    foreach (var suffix in suffixes) {
      var candidate = new FileInfo(Path.Combine(stream, clipId + suffix));
      if (candidate.Exists)
        return candidate;
    }

    return null;
  }

  /// <summary>A stream as a playlist's STN table or a clip's program info describes it.</summary>
  public static MediaStreamInfo Describe(int index, byte coding, ushort pid, byte format, byte rate, string language, string? name) {
    var kind = BluRayCoding.Kind(coding);
    var (width, height) = kind == MediaStreamKind.Video ? BluRayCoding.Size(format) : (0, 0);
    return new() {
      Index = index,
      Kind = kind,
      Codec = BluRayCoding.Tag(coding),
      Handler = new(coding),
      CodecId = BluRayCoding.CodecId(coding),
      TimeBase = _TIME_BASE,
      Width = width,
      Height = height,
      FrameRate = kind == MediaStreamKind.Video ? BluRayCoding.FrameRate(rate) : Rational.Unknown,
      SampleRate = kind == MediaStreamKind.Audio ? BluRayCoding.SampleRate(rate) : 0,
      Channels = kind == MediaStreamKind.Audio ? BluRayCoding.Channels(format) : 0,
      // The PID, big-endian, so a caller can match the stream to the clip's own transport packets.
      ContainerPrivateData = new byte[] { (byte)(pid >> 8), (byte)pid },
      Language = kind is MediaStreamKind.Audio or MediaStreamKind.Subtitle or MediaStreamKind.Data ? BluRayCoding.Language(language) : null,
      Name = name,
    };
  }

  public static MediaStreamMetadata Metadata(MediaStreamInfo stream) => new(stream.Index, stream.Kind, stream.Codec, stream.Language, stream.Name);

  /// <summary>
  /// The coded units of a clip whose PIDs are listed, renumbered to the caller's streams and moved
  /// by <paramref name="offset"/> 90 kHz units.
  /// </summary>
  /// <param name="clip">The clip's <c>.m2ts</c>.</param>
  /// <param name="streamByPid">Which of the caller's streams each wanted PID is.</param>
  /// <param name="offset">What to add to every timestamp.</param>
  /// <param name="keep">Decides, unit by unit in the order the clip completes them, whether a unit is handed over.</param>
  public static IEnumerable<CodedPacket> Demux(FileInfo clip, IReadOnlyDictionary<int, int> streamByPid, long offset, Func<int, CodedPacket, bool>? keep) {
    var ts = TransportStreamContainer.FromFile(clip);
    var pidOf = new Dictionary<int, int>();
    foreach (var (pid, index) in ts.StreamByPid)
      pidOf[index] = pid;

    foreach (var packet in TransportStreamContainer.ReadPackets(ts)) {
      if (!pidOf.TryGetValue(packet.StreamIndex, out var pid) || !streamByPid.TryGetValue(pid, out var stream))
        continue;
      if (keep != null && !keep(pid, packet))
        continue;

      yield return packet with {
        StreamIndex = stream,
        PresentationTimestamp = packet.PresentationTimestamp + offset,
        DecodeTimestamp = packet.DecodeTimestamp + offset,
      };
    }
  }
}
