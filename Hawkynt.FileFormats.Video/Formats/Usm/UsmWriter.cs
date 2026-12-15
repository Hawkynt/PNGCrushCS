using System;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Usm;

/// <summary>Writes an unmasked USM packet-copy fixture, not a Sofdec elementary-stream encoder.</summary>
public sealed class UsmWriter : IVideoContainerWriter<UsmWriter> {
  private readonly record struct _Track(string Tag, byte Channel, uint Rate);
  private readonly Dictionary<int, _Track> _tracks = new();
  private readonly MemoryStream _output = new();
  private bool _finished;

  private UsmWriter(IReadOnlyList<MediaStreamInfo> streams, VideoMetadata metadata) {
    ArgumentNullException.ThrowIfNull(streams);
    ArgumentNullException.ThrowIfNull(metadata);
    if (streams.Count == 0)
      throw new NotSupportedException("USM needs at least one stream.");
    if (metadata.Title != null || metadata.Artist != null || metadata.Album != null || metadata.EncodedBy != null
        || metadata.CreationTime != null || metadata.CoverArt.Count != 0 || metadata.TextEntries.Count != 0)
      throw new NotSupportedException("USM fixture muxing cannot preserve descriptive file metadata.");
    var channels = new Dictionary<string, int>();
    var directory = new List<uint[]> { [0, uint.MaxValue] };
    var headers = new List<(MediaStreamInfo Stream, _Track Track, byte[] Header)>();
    foreach (var stream in streams) {
      var tag = stream.Kind switch {
        MediaStreamKind.Video when stream.Handler == CodecTag.FromCharacters("@ALP") => "@ALP",
        MediaStreamKind.Video => "@SFV",
        MediaStreamKind.Audio => "@SFA",
        MediaStreamKind.Subtitle when stream.Codec == CodecTag.FromCharacters("@SBT") => "@SBT",
        MediaStreamKind.Data when stream.Codec == CodecTag.FromCharacters("@CUE") => "@CUE",
        _ => throw new NotSupportedException($"USM cannot mux stream {stream.Index}: {stream.Kind} / {stream.Codec}."),
      };
      var id = (stream.Kind, stream.Codec.ToString()) switch {
        (MediaStreamKind.Video, "MPG1") => 1u,
        (MediaStreamKind.Video, "H264") => 5u,
        (MediaStreamKind.Video, "VP90") => 9u,
        (MediaStreamKind.Audio, "ADX ") => 2u,
        (MediaStreamKind.Audio, "HCA ") => 4u,
        (MediaStreamKind.Subtitle or MediaStreamKind.Data, _) => 0u,
        _ => throw new NotSupportedException($"USM cannot mux codec '{stream.Codec}'."),
      };
      if (!stream.ContainerPrivateData.IsEmpty || (!stream.CodecPrivateData.IsEmpty && !(tag == "@SFA" && id == 2)))
        throw new NotSupportedException($"USM cannot mux private data for '{stream.Codec}'.");
      if (tag == "@SFA" && id == 2 && stream.CodecPrivateData.IsEmpty)
        throw new NotSupportedException("USM ADX needs its separate codec header.");
      if (stream.Language != null || (stream.Name != null && !(tag == "@ALP" && stream.Name == "Alpha")))
        throw new NotSupportedException("USM fixture muxing cannot preserve stream language or name.");
      if (stream.TimeBase.Numerator != 1 || stream.TimeBase.Denominator is <= 0 or > uint.MaxValue)
        throw new NotSupportedException("USM fixture muxing needs a time base of 1/positive uint32.");
      var channel = channels.GetValueOrDefault(tag);
      if (channel > byte.MaxValue)
        throw new NotSupportedException($"USM cannot represent another {tag} channel.");
      channels[tag] = channel + 1;
      var track = new _Track(tag, (byte)channel, (uint)stream.TimeBase.Denominator);
      if (!this._tracks.TryAdd(stream.Index, track))
        throw new InvalidDataException($"USM stream index {stream.Index} is repeated.");
      var header = stream.Kind switch {
        MediaStreamKind.Video => UsmUtf.Write("VIDEO_HDRINFO",
          ["mpeg_codec", "width", "height", "framerate_n", "framerate_d", "total_frames"],
          [[id, _Unsigned(stream.Width), _Unsigned(stream.Height), _Unsigned(stream.FrameRate.Numerator),
            _Unsigned(stream.FrameRate.Denominator), _Unsigned(stream.DeclaredFrameCount ?? 0)]]),
        MediaStreamKind.Audio => UsmUtf.Write("AUDIO_HDRINFO", ["audio_codec", "sampling_rate", "num_channels"],
          [[id, _Unsigned(stream.SampleRate), _Unsigned(stream.Channels)]]),
        _ => UsmUtf.Write("DATA_HDRINFO", ["reserved"], [[0]]),
      };
      headers.Add((stream, track, header));
      var tagNumber = System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(System.Text.Encoding.ASCII.GetBytes(tag));
      directory.Add([tagNumber, (uint)channel]);
    }
    UsmChunk.Write(this._output, "CRID", 0, 1, 0, 0, UsmUtf.Write("CRIUSF_DIR_STREAM", ["stmid", "chno"], directory));
    foreach (var (stream, track, header) in headers) {
      UsmChunk.Write(this._output, track.Tag, track.Channel, 1, 0, track.Rate, header);
      if (!stream.CodecPrivateData.IsEmpty)
        UsmChunk.Write(this._output, track.Tag, track.Channel, 0, 0, track.Rate, stream.CodecPrivateData.Span);
    }
  }

  public static string PrimaryExtension => ".usm";
  public static string[] FileExtensions => [".usm"];
  public static UsmWriter Create(IReadOnlyList<MediaStreamInfo> streams, VideoMetadata metadata) => new(streams, metadata);

  public void WritePacket(CodedPacket packet) {
    if (this._finished)
      throw new InvalidOperationException("The USM writer has already finished.");
    if (!this._tracks.TryGetValue(packet.StreamIndex, out var track))
      throw new InvalidDataException($"USM has no stream {packet.StreamIndex}.");
    if (packet.PresentationTimestamp is not { } timestamp || timestamp < 0 || timestamp > uint.MaxValue
        || (packet.DecodeTimestamp != null && packet.DecodeTimestamp != timestamp))
      throw new NotSupportedException("USM fixture muxing needs one unsigned 32-bit packet timestamp.");
    if (!packet.ContainerPrivateData.IsEmpty || packet.Fragments.Count != 1)
      throw new NotSupportedException("USM fixture muxing cannot represent packet private data or fragments.");
    UsmChunk.Write(this._output, track.Tag, track.Channel, 0, (uint)timestamp, track.Rate, packet.Data.Span);
  }

  public byte[] Finish() {
    if (this._finished)
      throw new InvalidOperationException("The USM writer has already finished.");
    this._finished = true;
    return this._output.ToArray();
  }

  private static uint _Unsigned(long value) => value is >= 0 and <= uint.MaxValue
    ? (uint)value : throw new NotSupportedException("USM metadata field exceeds uint32.");
}
