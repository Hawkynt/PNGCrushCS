using System;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Usm;

/// <summary>Writes a USM packet-copy fixture, not a Sofdec elementary-stream encoder.</summary>
[VerifiedBy(ConformanceOracle.None)]
public sealed class UsmWriter : IVideoContainerWriter<UsmWriter> {
  private sealed record _Track(string Tag, byte Channel, uint Rate, uint CodecId) {
    internal uint FrameCount;
    internal uint PayloadBytes;
    internal List<uint[]> KeyFrames { get; } = [];
  }
  private readonly Dictionary<int, _Track> _tracks = new();
  private readonly MemoryStream _output = new();
  private bool _finished;
  private readonly UsmMask? _mask;
  private readonly int _packetStart;
  private readonly int _directoryLength;

  private UsmWriter(IReadOnlyList<MediaStreamInfo> streams, VideoMetadata metadata, ulong? key = null) {
    this._mask = key is { } value ? new UsmMask(value) : null;
    ArgumentNullException.ThrowIfNull(streams);
    ArgumentNullException.ThrowIfNull(metadata);
    if (streams.Count == 0)
      throw new NotSupportedException("USM needs at least one stream.");
    if (metadata.Title != null || metadata.Artist != null || metadata.Album != null || metadata.EncodedBy != null
        || metadata.CreationTime != null || metadata.CoverArt.Count != 0 || metadata.TextEntries.Count != 0)
      throw new NotSupportedException("USM fixture muxing cannot preserve descriptive file metadata.");
    var channels = new Dictionary<string, int>();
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
        (MediaStreamKind.Video, "MPG1" or "MPG2") => 1u,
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
      var track = new _Track(tag, (byte)channel, (uint)stream.TimeBase.Denominator, id);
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

    }
    this._WriteDirectory(this._output, 0);
    this._directoryLength = checked((int)this._output.Position);
    foreach (var (stream, track, header) in headers) {
      UsmChunk.Write(this._output, track.Tag, track.Channel, 1, 0, track.Rate, header);
    }
    foreach (var track in this._tracks.Values)
      _WriteEnd(this._output, track, "#HEADER END     ===============\0"u8);
    this._packetStart = checked((int)this._output.Position);
    foreach (var (stream, track, _) in headers)
      if (!stream.CodecPrivateData.IsEmpty) {
        track.PayloadBytes = checked((uint)stream.CodecPrivateData.Length);
        UsmChunk.Write(this._output, track.Tag, track.Channel, 0, 0, track.Rate, stream.CodecPrivateData.Span);
      }
  }

  public static string PrimaryExtension => ".usm";
  public static string[] FileExtensions => [".usm"];
  public static UsmWriter Create(IReadOnlyList<MediaStreamInfo> streams, VideoMetadata metadata) => new(streams, metadata);

  /// <summary>Creates a fixture with payload-byte masking for video, alpha and ADX.</summary>
  public static UsmWriter Create(IReadOnlyList<MediaStreamInfo> streams, VideoMetadata metadata, ulong key)
    => new(streams, metadata, key);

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
    if (track.Tag is "@SFV" or "@ALP") {
      if (packet.IsKeyFrame)
        track.KeyFrames.Add([checked((uint)this._output.Position), track.FrameCount, 0, 0]);
      ++track.FrameCount;
    }
    var payload = packet.Data;
    if (this._mask is { } mask) {
      if (track.Tag is "@SFV" or "@ALP")
        payload = mask.Video(payload, payload, UsmMaskLayout.PayloadBytes, encrypt: true);
      else if (track.Tag == "@SFA" && track.CodecId == 2)
        payload = mask.Audio(payload, payload, UsmMaskLayout.PayloadBytes);
    }
    track.PayloadBytes = checked(track.PayloadBytes + (uint)payload.Length);
    UsmChunk.Write(this._output, track.Tag, track.Channel, 0, (uint)timestamp, track.Rate, payload.Span);
  }

  public byte[] Finish() {
    if (this._finished)
      throw new InvalidOperationException("The USM writer has already finished.");
    this._finished = true;
    foreach (var track in this._tracks.Values)
      _WriteEnd(this._output, track, "#CONTENTS END   ===============\0"u8);
    using var index = new MemoryStream();
    this._WriteIndex(index, 0);
    var size = checked((uint)index.Length);
    index.SetLength(0);
    index.Position = 0;
    this._WriteIndex(index, size);
    using var result = new MemoryStream();
    var bytes = this._output.GetBuffer().AsSpan(0, checked((int)this._output.Length));
    this._WriteDirectory(result, checked((uint)(this._output.Length + index.Length)));
    if (result.Position != this._directoryLength)
      throw new InvalidOperationException("USM directory size changed during finalization.");
    result.Write(bytes[this._directoryLength..this._packetStart]);
    result.Write(index.GetBuffer().AsSpan(0, checked((int)index.Length)));
    result.Write(bytes[this._packetStart..]);
    return result.ToArray();
  }

  private void _WriteIndex(Stream output, uint shift) {
    foreach (var track in this._tracks.Values) {
      if (track.KeyFrames.Count == 0)
        continue;
      var rows = new List<uint[]>(track.KeyFrames.Count);
      foreach (var row in track.KeyFrames)
        rows.Add([checked(row[0] + shift), row[1], 0, 0]);
      var table = UsmUtf.Write("VIDEO_SEEKINFO", ["ofs_byte", "ofs_frmid", "num_skip", "resv"], rows, [6, 5, 3, 3]);
      UsmChunk.Write(output, track.Tag, track.Channel, 3, 0, track.Rate, table);
      _WriteEnd(output, track, "#METADATA END   ===============\0"u8);
    }
  }

  private void _WriteDirectory(Stream output, uint fileSize) {
    List<uint[]> rows = [[0, 0, fileSize, 0, 0, ushort.MaxValue, 1, 0, 0]];
    List<string> names = ["movie.usm"];
    foreach (var track in this._tracks.Values) {
      var tag = System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(System.Text.Encoding.ASCII.GetBytes(track.Tag));
      rows.Add([0, 0, track.PayloadBytes, 0, tag, track.Channel, 1, 0, 0]);
      names.Add($"{track.Tag[1..]}_{track.Channel:D3}.bin");
    }
    var directory = UsmUtf.Write("CRIUSF_DIR_STREAM",
      ["fmtver", "filename", "filesize", "datasize", "stmid", "chno", "minchk", "minbuf", "avbps"],
      rows, [4, 10, 4, 4, 4, 2, 2, 4, 4], names);
    UsmChunk.Write(output, "CRID", 0, 1, 0, 0, directory, alignment: 0x800);
  }

  private static void _WriteEnd(Stream output, _Track track, ReadOnlySpan<byte> marker)
    => UsmChunk.Write(output, track.Tag, track.Channel, 2, 0, track.Rate, marker);

  private static uint _Unsigned(long value) => value is >= 0 and <= uint.MaxValue
    ? (uint)value : throw new NotSupportedException("USM metadata field exceeds uint32.");
}
