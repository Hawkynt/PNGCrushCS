using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;

namespace FileFormat.HighlanderFmv;

/// <summary>Copies coded Highlander FMV pictures and PCM into the documented chunk framing.</summary>
/// <remarks>No external tool has verified this writer. It does not encode images, change the fixed
/// palette, or invent timing information absent from the container.</remarks>
public sealed class HighlanderFmvWriter : IVideoContainerWriter<HighlanderFmvWriter> {
  private readonly MemoryStream _output = new();
  private readonly bool _hasAudio;
  private bool _finished;
  private long _frame, _sample;

  private HighlanderFmvWriter(IReadOnlyList<MediaStreamInfo> streams, VideoMetadata metadata) {
    ArgumentNullException.ThrowIfNull(streams);
    ArgumentNullException.ThrowIfNull(metadata);
    if (streams.Count is < 1 or > 2 || streams[0] is not {
          Index: 0, Kind: MediaStreamKind.Video, Width: HighlanderFmvContainer.Width, Height: HighlanderFmvContainer.Height
        } || streams[0].Codec != HighlanderFmvContainer.VideoCodec)
      throw new NotSupportedException("Highlander FMV requires 320x240 hl-fmv (HLFM) video at stream 0.");
    if ((streams[0].FrameRate.IsKnown && streams[0].FrameRate != new Rational(25, 2))
        || (streams[0].TimeBase.IsKnown && streams[0].TimeBase != new Rational(2, 25)))
      throw new NotSupportedException("Highlander FMV picture timing is fixed at 25/2 frames per second.");
    if (streams.Count == 2 && (streams[1] is not {
          Index: 1, Kind: MediaStreamKind.Audio, SampleRate: HighlanderFmvContainer.SampleRate, Channels: 1, BitsPerSample: 8
        } || streams[1].Codec != HighlanderFmvContainer.AudioCodec))
      throw new NotSupportedException("Highlander FMV supports only AUD1 8-bit PCM at stream 1.");

    if (streams.Count == 2 && streams[1].TimeBase.IsKnown && streams[1].TimeBase != new Rational(1, HighlanderFmvContainer.SampleRate))
      throw new NotSupportedException("Highlander FMV audio timing is fixed at 22050 samples per second.");

    foreach (var stream in streams) {
      if (!stream.ContainerPrivateData.IsEmpty)
        throw new NotSupportedException("Highlander FMV has no documented stream-private data fields.");
      if (!stream.CodecPrivateData.IsEmpty && (stream.Index != 1 || !stream.CodecPrivateData.Span.SequenceEqual(HighlanderFmvContainer.AudioFormat())))
        throw new NotSupportedException("Highlander FMV accepts only its derived unsigned 8-bit PCM codec description.");
    }

    this._hasAudio = streams.Count == 2;
    this._WriteChunk("FMV*"u8, []);
  }

  public static string PrimaryExtension => ".fmv";
  public static string[] FileExtensions => [".fmv"];

  public static HighlanderFmvWriter Create(IReadOnlyList<MediaStreamInfo> streams, VideoMetadata metadata)
    => new(streams, metadata);

  public void WritePacket(CodedPacket packet) {
    if (this._finished)
      throw new InvalidOperationException("Highlander FMV writer has already finished.");
    if (!packet.ContainerPrivateData.IsEmpty || packet.Fragments.Count != 1 || packet.Fragments[0] != 0)
      throw new NotSupportedException("Highlander FMV has no packet-private or fragment fields.");

    switch (packet.StreamIndex) {
      case 0:
        if (packet.Data.Length < 4)
          throw new InvalidDataException("Highlander FMV VID3 requires its compression size.");
        _CheckTiming(packet, this._frame, 1);
        this._WriteChunk("VID3"u8, packet.Data.Span);
        ++this._frame;
        break;
      case 1 when this._hasAudio:
        _CheckTiming(packet, this._sample, packet.Data.Length);
        this._WriteChunk("AUD1"u8, packet.Data.Span);
        this._sample += packet.Data.Length;
        break;
      default:
        throw new NotSupportedException($"Highlander FMV cannot carry packet stream {packet.StreamIndex}.");
    }
  }

  private static void _CheckTiming(CodedPacket packet, long timestamp, long duration) {
    if ((packet.PresentationTimestamp is { } pts && pts != timestamp)
        || (packet.DecodeTimestamp is { } dts && dts != timestamp)
        || (packet.Duration is { } stated && stated != duration))
      throw new NotSupportedException("Highlander FMV cannot store arbitrary packet timestamps or durations.");
  }

  private void _WriteChunk(ReadOnlySpan<byte> tag, ReadOnlySpan<byte> payload) {
    Span<byte> header = stackalloc byte[8];
    tag.CopyTo(header);
    BinaryPrimitives.WriteUInt32LittleEndian(header[4..], (uint)payload.Length);
    this._output.Write(header);
    this._output.Write(payload);
  }

  public byte[] Finish() {
    if (this._finished)
      throw new InvalidOperationException("Highlander FMV writer has already finished.");
    this._finished = true;
    this._WriteChunk("END*"u8, []);
    return this._output.ToArray();
  }
}
