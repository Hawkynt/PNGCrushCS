using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FileFormat.Core;

namespace FileFormat.Moflex;

/// <summary>Writes a minimal MOFLEX packet-copy stream, without a hardware seek table.</summary>
[VerifiedBy(ConformanceOracle.None)]
public sealed class MoflexWriter : IVideoContainerWriter<MoflexWriter> {

  private const int _BLOCK_SIZE = 16384;
  private readonly MemoryStream _output = new();
  private readonly byte[][] _descriptors;
  private readonly Rational[] _timeBases;
  private int _counter;
  private bool _finished;

  private MoflexWriter(IReadOnlyList<MediaStreamInfo> streams) {
    if (streams.Count is < 1 or > 256)
      throw new NotSupportedException("MOFLEX needs between one and 256 endpoints.");
    this._descriptors = new byte[streams.Count][];
    this._timeBases = new Rational[streams.Count];
    for (var i = 0; i < streams.Count; ++i) {
      var stream = streams[i];
      if (stream.Index != i || stream.Kind is not (MediaStreamKind.Video or MediaStreamKind.Audio))
        throw new NotSupportedException($"MOFLEX mux cannot reproduce endpoint {stream.Index} ({stream.Kind}), including timeline seek offsets.");
      if (!stream.CodecPrivateData.IsEmpty || stream.Language != null || stream.Name != null)
        throw new NotSupportedException($"MOFLEX cannot store codec private data, language or name for endpoint {i}.");

      var descriptor = stream.ContainerPrivateData.IsEmpty
        ? _BuildDescriptor(stream)
        : stream.ContainerPrivateData.ToArray();
      if (descriptor.Length < 3 || descriptor[1] != i || (descriptor[0] switch {
        1 => descriptor.Length != 13,
        2 => descriptor.Length != 7,
        3 => descriptor.Length != 14,
        _ => true,
      }))
        throw new InvalidDataException($"Invalid MOFLEX descriptor for endpoint {i}.");
      var declared = MoflexContainer.Describe(descriptor);
      if (declared.Kind != stream.Kind || declared.Width != stream.Width || declared.Height != stream.Height
          || declared.SampleRate != stream.SampleRate || declared.Channels != stream.Channels
          || (stream.Codec != CodecTag.None && declared.Codec != stream.Codec)
          || (stream.CodecId != null && declared.CodecId != stream.CodecId))
        throw new NotSupportedException($"MOFLEX endpoint {i} does not match its retained descriptor.");
      this._descriptors[i] = descriptor;
      this._timeBases[i] = stream.TimeBase.IsKnown ? stream.TimeBase : declared.TimeBase;
      if (this._timeBases[i].Numerator <= 0 || this._timeBases[i].Denominator <= 0
          || this._timeBases[i].Numerator > uint.MaxValue || this._timeBases[i].Denominator > uint.MaxValue)
        throw new NotSupportedException("MOFLEX needs a positive, bounded source time base.");
    }
  }

  public static string PrimaryExtension => ".moflex";
  public static string[] FileExtensions => [".moflex"];

  public static MoflexWriter Create(IReadOnlyList<MediaStreamInfo> streams, VideoMetadata metadata) {
    ArgumentNullException.ThrowIfNull(streams);
    ArgumentNullException.ThrowIfNull(metadata);
    if (metadata.Title != null || metadata.Artist != null || metadata.Album != null || metadata.EncodedBy != null
        || metadata.CreationTime != null || metadata.Duration != null || metadata.CoverArt.Count != 0
        || metadata.TextEntries.Count != 0 || metadata.Streams.Any(s => s.Language != null || s.Name != null))
      throw new NotSupportedException("MOFLEX fixture mux cannot represent the supplied metadata.");
    return new(streams);
  }

  private static byte[] _BuildDescriptor(MediaStreamInfo stream) {
    if (stream.Kind == MediaStreamKind.Video) {
      if (stream.CodecId != "mobiclip" && stream.Codec != CodecTag.FromCharacters("MOBI"))
        throw new NotSupportedException($"MOFLEX video codec {stream.CodecId ?? stream.Codec.ToString()} is not supported for mux.");
      var rate = stream.FrameRate.IsKnown ? stream.FrameRate : new Rational(stream.TimeBase.Denominator, stream.TimeBase.Numerator);
      if (rate.Numerator is <= 0 or > ushort.MaxValue || rate.Denominator is <= 0 or > ushort.MaxValue
          || stream.Width is <= 0 or > ushort.MaxValue || stream.Height is <= 0 or > ushort.MaxValue)
        throw new NotSupportedException("MOFLEX video geometry and frame rate must fit unsigned 16-bit fields.");
      var d = new byte[13];
      d[0] = 1;
      d[1] = (byte)stream.Index;
      BinaryPrimitives.WriteUInt16BigEndian(d.AsSpan(3), (ushort)rate.Numerator);
      BinaryPrimitives.WriteUInt16BigEndian(d.AsSpan(5), (ushort)rate.Denominator);
      BinaryPrimitives.WriteUInt16BigEndian(d.AsSpan(7), (ushort)stream.Width);
      BinaryPrimitives.WriteUInt16BigEndian(d.AsSpan(9), (ushort)stream.Height);
      d[11] = d[12] = 1;
      return d;
    }

    var codec = stream.CodecId switch {
      "fastaudio" => 0, "adpcm_ima_moflex" => 1, "pcm_s16le" => 2,
      null when stream.Codec == CodecTag.FromCharacters("FAST") => 0,
      null when stream.Codec == CodecTag.FromCharacters("IMOF") => 1,
      null when stream.Codec == CodecTag.FromCharacters("s16l") => 2,
      _ => throw new NotSupportedException($"MOFLEX audio codec {stream.CodecId ?? stream.Codec.ToString()} is not supported for mux."),
    };
    if (stream.SampleRate is <= 0 or > 0x1000000 || stream.Channels is <= 0 or > 256)
      throw new NotSupportedException("MOFLEX audio geometry does not fit its descriptor.");
    var sampleRate = stream.SampleRate - 1;
    return [2, (byte)stream.Index, (byte)codec, (byte)(sampleRate >> 16), (byte)(sampleRate >> 8), (byte)sampleRate, (byte)(stream.Channels - 1)];
  }

  public void WritePacket(CodedPacket packet) {
    if (this._finished)
      throw new InvalidOperationException("The MOFLEX writer has already been finished.");
    if ((uint)packet.StreamIndex >= (uint)this._descriptors.Length || packet.Data.IsEmpty)
      throw new InvalidDataException("MOFLEX packet needs a declared endpoint and nonempty payload.");
    if (!packet.ContainerPrivateData.IsEmpty || packet.DecodeTimestamp != null && packet.DecodeTimestamp != packet.PresentationTimestamp)
      throw new NotSupportedException("MOFLEX mux cannot represent separate DTS or packet-private data.");
    var timestamp = packet.PresentationTimestamp is { } pts
      ? MoflexContainer.ToMicroseconds(pts, this._timeBases[packet.StreamIndex])
      : -1;
    if (packet.PresentationTimestamp != null && (timestamp < 0 || timestamp == long.MaxValue))
      throw new NotSupportedException("MOFLEX mux cannot represent this timestamp.");
    this._WriteSync(timestamp < 0 ? 0UL : (ulong)timestamp + 1);
    var remaining = packet.Data;
    while (!remaining.IsEmpty) {
      var length = Math.Min(8192, remaining.Length);
      var last = length == remaining.Length;
      this._output.WriteByte((byte)((this._counter << 2) | 1));
      this._WriteEndpoint(packet.StreamIndex, last, length, packet.IsKeyFrame);
      this._output.Write(remaining.Span[..length]);
      this._output.WriteByte(0);
      remaining = remaining[length..];
    }
    this._counter = (this._counter + 1) & 63;
  }

  private void _WriteSync(ulong timestamp) {
    Span<byte> header = stackalloc byte[14];
    BinaryPrimitives.WriteUInt16BigEndian(header, 0x4C32);
    var checksum = (ushort)(0xAAAA ^ timestamp ^ (timestamp >> 16) ^ (timestamp >> 32) ^ (timestamp >> 48));
    BinaryPrimitives.WriteUInt16BigEndian(header[2..], checksum);
    BinaryPrimitives.WriteUInt64BigEndian(header[4..], timestamp);
    BinaryPrimitives.WriteUInt16BigEndian(header[12..], _BLOCK_SIZE - 1);
    this._output.Write(header);
    foreach (var descriptor in this._descriptors) {
      this._output.WriteByte(descriptor[0]);
      this._output.WriteByte((byte)(descriptor.Length - 1));
      this._output.Write(descriptor.AsSpan(1));
    }
    this._output.WriteByte(0);
    this._output.WriteByte(0);
  }

  private void _WriteEndpoint(int endpoint, bool last, int length, bool keyFrame) {
    var width = Math.Max(1, System.Numerics.BitOperations.Log2((uint)endpoint) + 1);
    ulong value = 0;
    var count = 0;
    _Append(1, width);
    _Append((uint)endpoint, width);
    _Append(last ? 1UL : 0, 1);
    if (last) {
      _Append(1, 1);
      _Append(keyFrame ? 0UL : 1, 1);
      _Append(0, 1);
      _Append(1, 1);
      _Append(0, 28);
    }
    _Append((uint)(length - 1), 13);
    var padding = (8 - count % 8) % 8;
    value <<= padding;
    for (var shift = count + padding - 8; shift >= 0; shift -= 8)
      this._output.WriteByte((byte)(value >> shift));

    void _Append(ulong bits, int bitCount) {
      value = (value << bitCount) | bits;
      count += bitCount;
    }
  }

  public byte[] Finish() {
    if (this._finished)
      throw new InvalidOperationException("The MOFLEX writer has already been finished.");
    this._finished = true;
    if (this._output.Length == 0) {
      this._WriteSync(0);
      this._output.WriteByte(1);
      this._output.WriteByte(0);
    }
    var result = this._output.ToArray();
    this._output.Dispose();
    return result;
  }
}
