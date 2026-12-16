using System;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;
using Hawkynt.FileFormats.Video;

namespace FileFormat.Flv;

/// <summary>Writes original-header FLV 1 tags for video and AAC audio streams.</summary>
/// <remarks>
/// The file opens with an <c>onMetaData</c> script tag where the metadata carries anything to say,
/// so that what <see cref="FlvReader"/> reads out of one is what a remux writes back into the next.
/// See <see cref="Amf0Writer"/> for which fields cross and which deliberately do not.
/// </remarks>
[VerifiedBy(ConformanceOracle.FFmpeg)]
public sealed class FlvWriter : IVideoContainerWriter<FlvWriter> {

  private readonly IReadOnlyList<MediaStreamInfo> _streams;
  private readonly int[] _formats;
  private readonly MemoryStream _output = new();
  private bool _finished;

  private FlvWriter(IReadOnlyList<MediaStreamInfo> streams, VideoMetadata metadata, bool includeStreamMeasurements = false, bool includeTimedData = false) {
    ArgumentNullException.ThrowIfNull(streams);
    ArgumentNullException.ThrowIfNull(metadata);
    if (streams.Count == 0 || streams.Count > (includeTimedData ? 3 : 2))
      throw new NotSupportedException("FLV carries at most one audio and one video stream, plus one AMF0 data stream in HDS.");

    var videoSeen = false;
    var audioSeen = false;
    var dataSeen = false;
    this._formats = new int[streams.Count];
    for (var i = 0; i < streams.Count; ++i) {
      var stream = streams[i] ?? throw new ArgumentException($"Stream {i} is null.", nameof(streams));
      if (stream.Index != i)
        throw new ArgumentException($"FLV streams must be indexed densely from zero; position {i} has index {stream.Index}.", nameof(streams));

      switch (stream.Kind) {
        case MediaStreamKind.Video when !videoSeen:
          videoSeen = true;
          this._formats[i] = _VideoFormat(stream);
          if (this._formats[i] == 7 && stream.CodecPrivateData.IsEmpty)
            throw new NotSupportedException("FLV AVC needs an AVCDecoderConfigurationRecord in CodecPrivateData.");
          break;
        case MediaStreamKind.Audio when !audioSeen:
          audioSeen = true;
          this._formats[i] = _AudioFormat(stream, includeTimedData);
          if (this._formats[i] != 10 && !includeTimedData)
            throw new NotSupportedException("This FLV writer currently emits AAC audio; other FLV audio mappings need sample-rate/channel fields the stream model does not preserve.");
          if (this._formats[i] == 10 && stream.CodecPrivateData.IsEmpty)
            throw new NotSupportedException("FLV AAC needs an AudioSpecificConfig in CodecPrivateData.");
          if (this._formats[i] != 10)
            _ = _OriginalAudioHeader(stream, this._formats[i], default);
          break;
        case MediaStreamKind.Data when includeTimedData && !dataSeen:
          if (!stream.Codec.EqualsIgnoringCase(CodecTag.FromCharacters("AMF0")))
            throw new NotSupportedException($"HDS script data requires AMF0, not '{stream.Codec}'.");
          dataSeen = true;
          break;
        case MediaStreamKind.Video:
          throw new NotSupportedException("FLV has only one video tag stream.");
        case MediaStreamKind.Audio:
          throw new NotSupportedException("FLV has only one audio tag stream.");
        default:
          throw new NotSupportedException($"FLV cannot carry {stream.Kind} through its original audio/video tag headers.");
      }
    }

    this._streams = streams;

    ContainerWriterTools.WriteAscii(this._output, "FLV");
    this._output.WriteByte(1);
    this._output.WriteByte((byte)((videoSeen ? 1 : 0) | (audioSeen ? 4 : 0)));
    ContainerWriterTools.WriteUInt32BigEndian(this._output, 9);
    ContainerWriterTools.WriteUInt32BigEndian(this._output, 0);

    // What the file says about itself goes ahead of everything else, which is where every writer of
    // the format puts it and where a reader looks for it without walking the film. Without this a
    // remux read the title, the author and the comments out of one container and dropped them into
    // nothing.
    var announcement = Amf0Writer.OnMetaData(metadata, includeStreamMeasurements ? streams : null);
    if (announcement != null)
      this._WriteTag(18, 0, announcement);

    // Configuration tags are the first declaration an FLV has of these streams. Emit them in stream
    // order so reading the file back gives the same stream indices the caller supplied.
    for (var i = 0; i < streams.Count; ++i) {
      var stream = streams[i];
      if (stream.Kind == MediaStreamKind.Video && this._formats[i] == 7)
        this._WriteTag(9, 0, _AvcBody(stream, null, sequenceHeader: true));
      else if (stream.Kind == MediaStreamKind.Audio && this._formats[i] == 10)
        this._WriteTag(8, 0, _AacBody(stream, null, sequenceHeader: true));
    }
  }

  public static string PrimaryExtension => ".flv";
  public static string[] FileExtensions => [".flv", ".f4v"];

  public static FlvWriter Create(IReadOnlyList<MediaStreamInfo> streams, VideoMetadata metadata) => new(streams, metadata);

  internal static FlvWriter CreateWithStreamMeasurements(IReadOnlyList<MediaStreamInfo> streams, VideoMetadata metadata) => new(streams, metadata, true, true);

  public void WritePacket(CodedPacket packet) {
    if (this._finished)
      throw new InvalidOperationException("FLV writer has already been finished.");
    if ((uint)packet.StreamIndex >= (uint)this._streams.Count)
      throw new ArgumentOutOfRangeException(nameof(packet), packet.StreamIndex, "Packet names no declared FLV stream.");

    var stream = this._streams[packet.StreamIndex];
    var dts = packet.DecodeTimestamp ?? packet.PresentationTimestamp ?? 0;
    var timestamp = ContainerWriterTools.Rescale(dts, stream.TimeBase, 1000);
    if (timestamp is < 0 or > uint.MaxValue)
      throw new NotSupportedException($"FLV timestamp {timestamp} ms is outside its unsigned 32-bit timestamp field.");

    if (stream.Kind == MediaStreamKind.Data) {
      if (FlvReader.IsMetadata(packet.Data.Span))
        throw new NotSupportedException("HDS onMetaData is container metadata, not a timed script packet.");
      if (packet.PresentationTimestamp is { } pts && packet.DecodeTimestamp is { } decode && pts != decode)
        throw new NotSupportedException("HDS AMF0 data has one timestamp, not separate PTS and DTS.");
      this._WriteTag(18, checked((uint)timestamp), packet.Data.Span);
      return;
    }

    byte[] body;
    if (stream.Kind == MediaStreamKind.Video) {
      var format = this._formats[packet.StreamIndex];
      if (format == 7) {
        var pts = packet.PresentationTimestamp ?? dts;
        var composition = ContainerWriterTools.Rescale(pts - dts, stream.TimeBase, 1000);
        if (composition is < -0x800000 or > 0x7FFFFF)
          throw new NotSupportedException($"FLV AVC composition offset {composition} ms does not fit its signed 24-bit field.");
        body = _AvcBody(stream, packet, sequenceHeader: false, checked((int)composition));
      } else {
        var prefix = (byte)(((packet.IsKeyFrame ? 1 : 2) << 4) | format);
        // VP6 carries its crop byte between the tag header and the frame; it comes back from the
        // reader as the packet's container data, or from the stream for a frame that has none.
        var vp6 = format is 4 or 5;
        var extra = vp6 ? 1 : 0;
        body = new byte[packet.Data.Length + 1 + extra];
        body[0] = prefix;
        if (vp6)
          body[1] = packet.ContainerPrivateData.Length == 1 ? packet.ContainerPrivateData.Span[0]
            : stream.CodecPrivateData.Length == 1 ? stream.CodecPrivateData.Span[0] : (byte)0;
        packet.Data.CopyTo(body.AsMemory(1 + extra));
      }
      this._WriteTag(9, checked((uint)timestamp), body);
    } else {
      var format = this._formats[packet.StreamIndex];
      if (format == 10)
        body = _AacBody(stream, packet, sequenceHeader: false);
      else {
        body = new byte[packet.Data.Length + 1];
        body[0] = _OriginalAudioHeader(stream, format, packet.ContainerPrivateData);
        packet.Data.CopyTo(body.AsMemory(1));
      }
      this._WriteTag(8, checked((uint)timestamp), body);
    }
  }

  public byte[] Finish() {
    if (this._finished)
      throw new InvalidOperationException("FLV writer has already been finished.");
    this._finished = true;
    return this._output.ToArray();
  }

  private void _WriteTag(byte type, uint timestamp, ReadOnlySpan<byte> body) {
    if (body.Length > 0xFFFFFF)
      throw new NotSupportedException("One FLV tag may carry at most 16,777,215 bytes.");

    this._output.WriteByte(type);
    ContainerWriterTools.WriteUInt24BigEndian(this._output, body.Length);
    ContainerWriterTools.WriteUInt24BigEndian(this._output, (int)(timestamp & 0xFFFFFF));
    this._output.WriteByte((byte)(timestamp >> 24));
    ContainerWriterTools.WriteUInt24BigEndian(this._output, 0);
    this._output.Write(body);
    ContainerWriterTools.WriteUInt32BigEndian(this._output, checked((uint)(body.Length + 11)));
  }

  private static byte[] _AvcBody(MediaStreamInfo stream, CodedPacket? packet, bool sequenceHeader, int composition = 0) {
    var data = sequenceHeader ? stream.CodecPrivateData : packet!.Value.Data;
    var result = new byte[data.Length + 5];
    result[0] = (byte)(((sequenceHeader || packet!.Value.IsKeyFrame ? 1 : 2) << 4) | 7);
    result[1] = sequenceHeader ? (byte)0 : (byte)1;
    var encoded = composition & 0xFFFFFF;
    result[2] = (byte)(encoded >> 16);
    result[3] = (byte)(encoded >> 8);
    result[4] = (byte)encoded;
    data.CopyTo(result.AsMemory(5));
    return result;
  }

  private static byte[] _AacBody(MediaStreamInfo stream, CodedPacket? packet, bool sequenceHeader) {
    var data = sequenceHeader ? stream.CodecPrivateData : packet!.Value.Data;
    var result = new byte[data.Length + 2];
    // AAC ignores the legacy SoundRate/SoundSize/SoundType bits, but Adobe writers conventionally set
    // them to 44 kHz, 16-bit, stereo. SoundFormat=10 is the only part that identifies the codec.
    result[0] = 0xAF;
    result[1] = sequenceHeader ? (byte)0 : (byte)1;
    data.CopyTo(result.AsMemory(2));
    return result;
  }

  private static int _VideoFormat(MediaStreamInfo stream) {
    if (stream.Handler.Value is > 0 and <= 15)
      return (int)stream.Handler.Value;

    var code = stream.Codec;
    if (code.EqualsIgnoringCase(CodecTag.FromCharacters("MJPG"))) return 1;
    if (code.EqualsIgnoringCase(CodecTag.FromCharacters("FLV1"))) return 2;
    if (code.EqualsIgnoringCase(CodecTag.FromCharacters("FSV1"))) return 3;
    if (code.EqualsIgnoringCase(CodecTag.FromCharacters("VP6F"))) return 4;
    if (code.EqualsIgnoringCase(CodecTag.FromCharacters("VP6A"))) return 5;
    if (code.EqualsIgnoringCase(CodecTag.FromCharacters("FSV2"))) return 6;
    if (code.EqualsIgnoringCase(CodecTag.FromCharacters("H264")) || code.EqualsIgnoringCase(CodecTag.FromCharacters("avc1"))) return 7;
    throw new NotSupportedException($"FLV has no original-header video codec number for '{stream.Codec}'.");
  }

  private static int _AudioFormat(MediaStreamInfo stream, bool hds) {
    if (hds && stream.ContainerPrivateData.Length == 1) {
      var format = stream.ContainerPrivateData.Span[0] >> 4;
      if (stream.Codec.EqualsIgnoringCase(FlvReader._AudioCodec(format)))
        return format;
    }
    if (stream.Handler.Value is > 0 and <= 15)
      return (int)stream.Handler.Value;
    if (stream.Codec.EqualsIgnoringCase(CodecTag.FromCharacters("mp4a")))
      return 10;
    if (hds) {
      if (stream.Codec.EqualsIgnoringCase(CodecTag.FromCharacters(".mp3"))) return stream.SampleRate == 8000 ? 14 : 2;
      if (stream.Codec.EqualsIgnoringCase(CodecTag.FromCharacters("sowt"))) return 3;
      if (stream.Codec.EqualsIgnoringCase(CodecTag.FromCharacters("alaw"))) return 7;
      if (stream.Codec.EqualsIgnoringCase(CodecTag.FromCharacters("ulaw"))) return 8;
    }
    throw new NotSupportedException($"FLV has no supported audio mapping for '{stream.Codec}'.");
  }

  private static byte _OriginalAudioHeader(MediaStreamInfo stream, int format, ReadOnlyMemory<byte> packetHeader) {
    var saved = packetHeader.IsEmpty ? stream.ContainerPrivateData : packetHeader;
    if (!saved.IsEmpty) {
      if (saved.Length != 1 || saved.Span[0] >> 4 != format)
        throw new NotSupportedException("HDS audio container header does not match the declared SoundFormat.");
      return saved.Span[0];
    }
    if (format is not (1 or 2 or 3 or 4 or 5 or 6 or 7 or 8 or 11 or 14))
      throw new NotSupportedException($"HDS SoundFormat {format} requires its original header for opaque packet copy.");
    if (stream.Channels is not (1 or 2) || format == 3 && stream.BitsPerSample is not (8 or 16))
      throw new NotSupportedException("HDS original audio header needs a representable channel count and PCM sample size.");

    var rate = stream.SampleRate switch {
      5512 or 5513 => 0,
      11025 => 1,
      22050 => 2,
      44100 => 3,
      _ => -1,
    };
    if (format is 4 or 5 or 11 or 14) {
      var expectedRate = format is 4 or 11 ? 16000 : 8000;
      if (stream.SampleRate != expectedRate || stream.Channels != 1)
        throw new NotSupportedException($"HDS SoundFormat {format} requires mono {expectedRate} Hz.");
      rate = 0;
    }
    if (rate < 0)
      throw new NotSupportedException($"HDS SoundFormat {format} cannot signal {stream.SampleRate} Hz without an original header.");
    var size = format == 3 && stream.BitsPerSample == 8 ? 0 : 2;
    return (byte)(format << 4 | rate << 2 | size | (stream.Channels - 1));
  }
}
