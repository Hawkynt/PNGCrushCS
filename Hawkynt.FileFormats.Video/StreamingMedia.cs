using System;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;
using FileFormat.Matroska;
using FileFormat.Mp4;
using FileFormat.MpegTs;

namespace Hawkynt.FileFormats.Video;

/// <summary>
/// The media of one streaming rendition — an HLS media playlist or a DASH representation — once its
/// segments have been put end to end: the streams it declares and a way to walk its packets.
/// </summary>
/// <param name="Streams">The streams, numbered from zero within the rendition.</param>
/// <param name="Packets">A fresh, lazy walk of its packets each time it is called.</param>
internal sealed record SegmentMedia(IReadOnlyList<MediaStreamInfo> Streams, Func<IEnumerable<CodedPacket>> Packets);

/// <summary>
/// What HLS and DASH share once their manifests have been read: the segment containers they carry,
/// and the work of presenting several renditions as one film.
/// </summary>
/// <remarks>
/// A segmented presentation's segments are not files of a format of their own. An MPEG-TS segment
/// is a transport stream that happens to stop; an fMP4 segment is the tail of a fragmented MP4
/// whose head is the initialisation section; a WebM media segment is clusters of a Matroska
/// segment whose header is the initialisation segment. Put end to end, each is a valid file of the
/// container it came from, and that is how a player reads it — FFmpeg's <c>hls.c</c> and
/// <c>dashdec.c</c> both feed the concatenation to the ordinary demuxer. This does the same, through
/// the readers this package already has.
/// </remarks>
internal static class StreamingMedia {

  /// <summary>Opens a concatenation of segments with whichever registered reader its first bytes name.</summary>
  /// <exception cref="NotSupportedException">The segments are of a container nothing here reads.</exception>
  internal static SegmentMedia Open(byte[] data, string? description = null) {
    ArgumentNullException.ThrowIfNull(data);
    try {
      return _Open(data, description);
    } catch (InvalidDataException damaged) when (description != null) {
      throw new InvalidDataException($"The segments of {description} are damaged: {damaged.Message}", damaged);
    }
  }

  private static SegmentMedia _Open(byte[] data, string? description) {
    var span = data.AsSpan();

    if (TransportStreamContainer.MatchesSignature(span) == true || _LooksLikeTransportStream(span)) {
      var container = TransportStreamContainer.FromBytes(data);
      return new(TransportStreamContainer.Streams(container), () => _Named(TransportStreamContainer.ReadPackets(container), description));
    }

    if (_LooksLikeIsoMedia(span)) {
      var container = Mp4Container.FromBytes(data);
      return new(Mp4Container.Streams(container), () => _Named(Mp4Container.ReadPackets(container), description));
    }

    if (span.Length >= 4 && span[0] == 0x1A && span[1] == 0x45 && span[2] == 0xDF && span[3] == 0xA3) {
      var container = MatroskaContainer.FromBytes(data);
      return new(MatroskaContainer.Streams(container), () => _Named(MatroskaContainer.ReadPackets(container), description));
    }

    if (FileFormat.Hls.HlsPackedAudio.Matches(span))
      return FileFormat.Hls.HlsPackedAudio.Open(data);

    throw new NotSupportedException(
      $"The segments of {description ?? "this rendition"} are in a container this package does not read (first bytes {Convert.ToHexString(span[..Math.Min(8, span.Length)])}).");
  }

  /// <summary>Hands the packets on, saying which segment a damaged one came from when the reader refuses it.</summary>
  private static IEnumerable<CodedPacket> _Named(IEnumerable<CodedPacket> packets, string? description) {
    using var walk = packets.GetEnumerator();
    while (true) {
      try {
        if (!walk.MoveNext())
          yield break;
      } catch (InvalidDataException damaged) when (description != null) {
        throw new InvalidDataException($"The segments of {description} are damaged: {damaged.Message}", damaged);
      }

      yield return walk.Current;
    }
  }

  /// <summary>A copy of a stream description under another index.</summary>
  internal static MediaStreamInfo Reindex(MediaStreamInfo stream, int index, string? language = null, string? name = null)
    => new() {
      Index = index,
      Kind = stream.Kind,
      Codec = stream.Codec,
      Handler = stream.Handler,
      CodecId = stream.CodecId,
      TimeBase = stream.TimeBase,
      FrameRate = stream.FrameRate,
      DeclaredFrameCount = stream.DeclaredFrameCount,
      Width = stream.Width,
      Height = stream.Height,
      BitsPerPixel = stream.BitsPerPixel,
      SampleRate = stream.SampleRate,
      Channels = stream.Channels,
      BitsPerSample = stream.BitsPerSample,
      CodecPrivateData = stream.CodecPrivateData,
      CodecPrivateAdditions = stream.CodecPrivateAdditions,
      ContainerPrivateData = stream.ContainerPrivateData,
      Language = stream.Language ?? language,
      Name = stream.Name ?? name,
    };

  /// <summary>
  /// Walks several renditions as one film: each rendition's packets renumbered past the streams of
  /// the ones before it, all of them interleaved by decode time.
  /// </summary>
  /// <remarks>
  /// Interleaved the way FFmpeg's HLS and DASH demuxers hand them out — whichever rendition's next
  /// packet is due first goes first — so that a multi-rendition presentation plays in order rather
  /// than one whole rendition after another. Lazy: one pending packet per rendition is held.
  /// </remarks>
  /// <param name="parts">Each rendition: its first stream index, its stream descriptions and its packets.</param>
  internal static IEnumerable<CodedPacket> Interleave(IReadOnlyList<(int FirstStream, IReadOnlyList<MediaStreamInfo> Streams, Func<IEnumerable<CodedPacket>> Packets)> parts) {
    if (parts.Count == 1) {
      var (first, _, packets) = parts[0];
      foreach (var packet in packets())
        yield return first == 0 ? packet : packet with { StreamIndex = packet.StreamIndex + first };
      yield break;
    }

    var fronts = new IEnumerator<CodedPacket>[parts.Count];
    var live = new bool[parts.Count];
    try {
      for (var i = 0; i < parts.Count; ++i) {
        fronts[i] = parts[i].Packets().GetEnumerator();
        live[i] = fronts[i].MoveNext();
      }

      while (true) {
        var chosen = -1;
        var chosenTime = double.MaxValue;
        for (var i = 0; i < parts.Count; ++i) {
          if (!live[i])
            continue;

          var time = _Seconds(fronts[i].Current, parts[i].Streams);
          if (chosen < 0 || time < chosenTime) {
            chosen = i;
            chosenTime = time;
          }
        }

        if (chosen < 0)
          yield break;

        var packet = fronts[chosen].Current;
        yield return packet with { StreamIndex = packet.StreamIndex + parts[chosen].FirstStream };
        live[chosen] = fronts[chosen].MoveNext();
      }
    } finally {
      foreach (var front in fronts)
        front?.Dispose();
    }
  }

  /// <summary>A packet's decode time in seconds, or minus infinity where it states none (it goes first).</summary>
  internal static double _Seconds(CodedPacket packet, IReadOnlyList<MediaStreamInfo> streams) {
    var time = packet.DecodeTimestamp ?? packet.PresentationTimestamp;
    if (time == null || (uint)packet.StreamIndex >= (uint)streams.Count)
      return double.NegativeInfinity;

    var timeBase = streams[packet.StreamIndex].TimeBase;
    return timeBase.IsKnown ? (double)time.Value * timeBase.Numerator / timeBase.Denominator : time.Value;
  }

  /// <summary>A transport stream whose first packet is not a PAT still has its sync byte every 188 bytes.</summary>
  private static bool _LooksLikeTransportStream(ReadOnlySpan<byte> data)
    => data.Length >= 188 * 2 && data[0] == 0x47 && data[188] == 0x47 && (data.Length < 188 * 3 || data[376] == 0x47);

  /// <summary>An ISO base media file, or an fMP4 media segment opening on <c>styp</c>, <c>sidx</c> or <c>moof</c>.</summary>
  private static bool _LooksLikeIsoMedia(ReadOnlySpan<byte> data) {
    if (data.Length < 8)
      return false;

    var type = data.Slice(4, 4);
    return type.SequenceEqual("ftyp"u8) || type.SequenceEqual("styp"u8) || type.SequenceEqual("moov"u8)
           || type.SequenceEqual("moof"u8) || type.SequenceEqual("sidx"u8) || type.SequenceEqual("free"u8);
  }
}
