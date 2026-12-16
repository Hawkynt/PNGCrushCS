using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Cup;

/// <summary>Copies existing CUP playback blocks and their original headers; does not encode pictures or sound.</summary>
[VerifiedBy(ConformanceOracle.None)]
public sealed class CupWriter : IVideoContainerWriter<CupWriter> {

  private readonly MemoryStream _output = new();
  private readonly ReadOnlyMemory<byte> _bank;
  private readonly long _dataHeader;
  private long _timestamp;
  private int _period;
  private bool _bankWritten;
  private bool _finished;

  private CupWriter(IReadOnlyList<MediaStreamInfo> streams) {
    ArgumentNullException.ThrowIfNull(streams);
    if (streams.Count is < 1 or > 2 || streams[0].Index != 0
        || streams[0].Kind != MediaStreamKind.Video || streams[0].Codec != CupContainer.VideoCodec)
      throw new NotSupportedException("CUP packet copy requires its original CUP video stream and optional SFXB bank.");

    var video = streams[0];
    var headers = video.ContainerPrivateData;
    if (headers.IsEmpty)
      throw new NotSupportedException("CUP packet copy requires the original BEAN child headers.");

    _WriteHeader(this._output, "BEAN"u8, checked((uint)headers.Length + 16));
    this._output.Write(headers.Span);
    this._dataHeader = this._output.Position;
    _WriteHeader(this._output, "DATA"u8, 8);

    var original = CupContainer.FromBytes(this._output.ToArray());
    var expected = CupContainer.Streams(original);
    if (expected.Count != streams.Count || video.Width != expected[0].Width || video.Height != expected[0].Height
        || video.TimeBase != expected[0].TimeBase || video.FrameRate != expected[0].FrameRate
        || !video.CodecPrivateData.Span.SequenceEqual(expected[0].CodecPrivateData.Span))
      throw new NotSupportedException("CUP stream descriptions disagree with the original headers.");

    this._period = BinaryPrimitives.ReadUInt16LittleEndian(headers.Span[8..]);
    if (streams.Count == 2) {
      if (streams[1].Index != 1 || streams[1].Kind != MediaStreamKind.Audio || streams[1].Codec != CupContainer.BankCodec)
        throw new NotSupportedException("CUP's second stream must be its original SFXB bank.");
      foreach (var packet in CupContainer.ReadPackets(original, 1))
        this._bank = packet.Data;
    }
  }

  public static string PrimaryExtension => ".cup";
  public static string[] FileExtensions => [".cup"];

  public static CupWriter Create(IReadOnlyList<MediaStreamInfo> streams, VideoMetadata metadata) {
    ArgumentNullException.ThrowIfNull(metadata);
    return new(streams);
  }

  public void WritePacket(CodedPacket packet) {
    if (this._finished)
      throw new InvalidOperationException("The CUP writer has already finished.");
    if (packet.StreamIndex == 1) {
      if (this._bank.IsEmpty || this._bankWritten || this._timestamp != 0
          || !packet.Data.Span.SequenceEqual(this._bank.Span))
        throw new InvalidDataException("CUP SFXB packet must match the original bank and precede the video blocks.");
      this._bankWritten = true;
      return;
    }
    if (packet.StreamIndex != 0)
      throw new InvalidDataException($"CUP cannot carry stream {packet.StreamIndex}.");
    if (!this._bank.IsEmpty && !this._bankWritten)
      throw new InvalidDataException("CUP SFXB bank packet is missing.");

    var period = CupContainer.BlockPeriod(packet.Data.Span, this._period);
    if (packet.PresentationTimestamp != this._timestamp || packet.DecodeTimestamp != this._timestamp
        || packet.Duration != period || packet.IsKeyFrame || !packet.ContainerPrivateData.IsEmpty)
      throw new InvalidDataException("CUP packet timing or flags disagree with its playback commands.");

    _WriteHeader(this._output, "BLOK"u8, checked((uint)packet.Data.Length + 8));
    this._output.Write(packet.Data.Span);
    this._period = period;
    this._timestamp += period;
  }

  public byte[] Finish() {
    if (this._finished)
      throw new InvalidOperationException("The CUP writer has already finished.");
    if (!this._bank.IsEmpty && !this._bankWritten)
      throw new InvalidDataException("CUP SFXB bank packet is missing.");

    this._finished = true;
    var output = this._output.ToArray();
    BinaryPrimitives.WriteUInt32BigEndian(output.AsSpan(4), (uint)output.Length);
    BinaryPrimitives.WriteUInt32BigEndian(output.AsSpan((int)this._dataHeader + 4), (uint)(output.Length - this._dataHeader));
    return output;
  }

  private static void _WriteHeader(Stream output, ReadOnlySpan<byte> tag, uint length) {
    Span<byte> header = stackalloc byte[8];
    tag.CopyTo(header);
    BinaryPrimitives.WriteUInt32BigEndian(header[4..], length);
    output.Write(header);
  }
}
