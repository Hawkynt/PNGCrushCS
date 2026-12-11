using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Pva;

/// <summary>Writes MPEG-2 video (and optional MP2 audio) packets into a TechnoTrend PVA (<c>.pva</c>) stream.</summary>
[VerifiedBy(ConformanceOracle.FFmpeg)]
public sealed class PvaWriter : IVideoContainerWriter<PvaWriter> {

  private const int _MaxVideoChunkWithoutPts = PvaContainer.MaxPayloadLength;
  private const int _MaxVideoChunkWithPts = PvaContainer.MaxPayloadLength - 4;

  private readonly IReadOnlyList<MediaStreamInfo> _streams;
  private readonly MemoryStream _output = new();
  private byte _videoCounter;
  private byte _audioCounter;
  private long _videoOrdinal;
  private bool _finished;

  private PvaWriter(IReadOnlyList<MediaStreamInfo> streams, VideoMetadata metadata) {
    ArgumentNullException.ThrowIfNull(streams);
    ArgumentNullException.ThrowIfNull(metadata);
    if (streams.Count is < 1 or > 2)
      throw new NotSupportedException($"TechnoTrend PVA carries one MPEG-2 video stream and at most one MP2 audio stream; received {streams.Count}.");

    var video = streams[0];
    if (video.Index != 0 || video.Kind != MediaStreamKind.Video)
      throw new NotSupportedException("TechnoTrend PVA stream 0 must be MPEG-2 video.");

    var tag = video.Codec;
    if (!tag.EqualsIgnoringCase(CodecTag.FromCharacters("MPG2"))
        && !tag.EqualsIgnoringCase(CodecTag.FromCharacters("MPEG"))
        && !tag.EqualsIgnoringCase(CodecTag.FromCharacters("mp2v"))
        && !tag.EqualsIgnoringCase(CodecTag.FromCharacters("m2v1")))
      throw new NotSupportedException($"TechnoTrend PVA carries MPEG-2 video ('MPG2'), not '{tag}'.");

    if (streams.Count == 2 && (streams[1].Index != 1 || streams[1].Kind != MediaStreamKind.Audio))
      throw new NotSupportedException("TechnoTrend PVA optional stream 1 must be audio.");

    this._streams = streams;
  }

  public static string PrimaryExtension => ".pva";
  public static string[] FileExtensions => [".pva"];

  public static PvaWriter Create(IReadOnlyList<MediaStreamInfo> streams, VideoMetadata metadata)
    => new(streams, metadata);

  public void WritePacket(CodedPacket packet) {
    if (this._finished)
      throw new InvalidOperationException("TechnoTrend PVA writer has already been finished.");
    if ((uint)packet.StreamIndex >= (uint)this._streams.Count)
      throw new ArgumentOutOfRangeException(nameof(packet), packet.StreamIndex, "Packet names no declared PVA stream.");
    if (packet.Data.IsEmpty)
      return;

    if (packet.StreamIndex == 0)
      this._WriteVideoPacket(packet);
    else
      this._WriteAudioPacket(packet);
  }

  public byte[] Finish() {
    if (this._finished)
      throw new InvalidOperationException("TechnoTrend PVA writer has already been finished.");
    if (this._output.Length == 0)
      throw new InvalidDataException("TechnoTrend PVA requires at least one packet.");

    this._finished = true;
    return this._output.ToArray();
  }

  private void _WriteVideoPacket(CodedPacket packet) {
    var pts90k = _ToPts90k(packet.PresentationTimestamp ?? this._videoOrdinal, this._streams[0]);
    ++this._videoOrdinal;

    var remaining = packet.Data.Span;
    var first = true;
    Span<byte> hdr = stackalloc byte[PvaContainer.HeaderSize + 4];

    while (!remaining.IsEmpty) {
      var maxChunk = first ? _MaxVideoChunkWithPts : _MaxVideoChunkWithoutPts;
      var chunkLen = Math.Min(remaining.Length, maxChunk);

      BinaryPrimitives.WriteUInt16BigEndian(hdr[0..2], PvaContainer.MagicAv);
      hdr[2] = PvaContainer.StreamVideo;
      hdr[3] = this._videoCounter++;
      hdr[4] = PvaContainer.ReservedByte;
      hdr[5] = first ? PvaContainer.PtsFlag : (byte)0;
      BinaryPrimitives.WriteUInt16BigEndian(hdr[6..8], checked((ushort)(chunkLen + (first ? 4 : 0))));

      if (first) {
        BinaryPrimitives.WriteUInt32BigEndian(hdr[8..12], pts90k);
        this._output.Write(hdr[..12]);
        first = false;
      } else {
        this._output.Write(hdr[..8]);
      }

      this._output.Write(remaining[..chunkLen]);
      remaining = remaining[chunkLen..];
    }
  }

  private void _WriteAudioPacket(CodedPacket packet) {
    var pts90k = _ToPts90k(packet.PresentationTimestamp ?? 0, this._streams[1]);
    var payload = packet.Data.Span;
    const int pesHeaderSize = 14; // 9B PES fixed header + 5B PTS
    var pesPacketLen = checked((ushort)Math.Min(ushort.MaxValue, 3 + 5 + payload.Length));

    Span<byte> pes = stackalloc byte[pesHeaderSize];
    pes[0] = 0x00; pes[1] = 0x00; pes[2] = 0x01; pes[3] = 0xC0;
    BinaryPrimitives.WriteUInt16BigEndian(pes[4..6], pesPacketLen);
    pes[6] = 0x80; pes[7] = 0x80; // PTS present flag in low byte of pes_flags (0x0080)
    pes[8] = 5;    // pes_header_data_length
    _WritePesPts(pes[9..14], pts90k);

    var combined = new byte[pesHeaderSize + payload.Length];
    pes.CopyTo(combined);
    payload.CopyTo(combined.AsSpan(pesHeaderSize));

    var remaining = combined.AsSpan();
    Span<byte> hdr = stackalloc byte[PvaContainer.HeaderSize];
    while (!remaining.IsEmpty) {
      var chunkLen = Math.Min(remaining.Length, PvaContainer.MaxPayloadLength);
      BinaryPrimitives.WriteUInt16BigEndian(hdr[0..2], PvaContainer.MagicAv);
      hdr[2] = PvaContainer.StreamAudio;
      hdr[3] = this._audioCounter++;
      hdr[4] = PvaContainer.ReservedByte;
      hdr[5] = 0;
      BinaryPrimitives.WriteUInt16BigEndian(hdr[6..8], (ushort)chunkLen);
      this._output.Write(hdr);
      this._output.Write(remaining[..chunkLen]);
      remaining = remaining[chunkLen..];
    }
  }

  private static uint _ToPts90k(long timestamp, MediaStreamInfo stream) {
    if (timestamp <= 0)
      return 0;
    if (stream.TimeBase is { IsKnown: true, Numerator: > 0, Denominator: > 0 })
      return unchecked((uint)Math.Round(timestamp * 90000.0 * stream.TimeBase.Numerator / stream.TimeBase.Denominator));
    if (stream.FrameRate is { IsKnown: true, Numerator: > 0, Denominator: > 0 })
      return unchecked((uint)Math.Round(timestamp * 90000.0 * stream.FrameRate.Denominator / stream.FrameRate.Numerator));
    return unchecked((uint)(timestamp * 3600));
  }

  private static void _WritePesPts(Span<byte> dest, long pts) {
    dest[0] = (byte)(0x21 | (((pts >> 30) & 0x07) << 1));
    dest[1] = (byte)((pts >> 22) & 0xFF);
    dest[2] = (byte)(0x01 | (((pts >> 15) & 0x7F) << 1));
    dest[3] = (byte)((pts >> 7) & 0xFF);
    dest[4] = (byte)(0x01 | ((pts & 0x7F) << 1));
  }
}
