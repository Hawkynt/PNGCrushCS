using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;
using Hawkynt.FileFormats.Video;

namespace FileFormat.Dxa;

/// <summary>Muxes opaque DXA frame packets and optional WAVE audio.</summary>
// No successful independent writer validation has yet been recorded.
[VerifiedBy(ConformanceOracle.None)]
public sealed class DxaWriter : IVideoContainerWriter<DxaWriter> {

  private readonly byte[] _header = new byte[15];
  private readonly MediaStreamInfo? _audio;
  private readonly bool _omitSoundMarker;
  private readonly MemoryStream _videoData = new();
  private readonly MemoryStream _audioData = new();
  private int _frames;
  private bool _finished;

  private DxaWriter(IReadOnlyList<MediaStreamInfo> streams) {
    ArgumentNullException.ThrowIfNull(streams);
    if (streams.Count is < 1 or > 2 || streams[0].Index != 0 || streams[0].Kind != MediaStreamKind.Video
        || streams[0].Codec != DxaContainer.Codec)
      throw new NotSupportedException("DXA requires one DEXA video stream at index zero and optional WAVE audio.");
    var video = streams[0];
    if (streams.Count == 2) {
      if (streams[1].Index != 1 || streams[1].Kind != MediaStreamKind.Audio)
        throw new NotSupportedException("DXA's second stream must be WAVE audio at index one.");
      this._audio = streams[1];
    }
    if (!video.CodecPrivateData.IsEmpty)
      throw new NotSupportedException("DXA has no out-of-band video codec configuration.");
    var timeBase = video.TimeBase.IsKnown ? video.TimeBase : new Rational(video.FrameRate.Denominator, video.FrameRate.Numerator);
    if (timeBase.Numerator <= 0 || timeBase.Denominator <= 0)
      throw new NotSupportedException("DXA requires a positive frame interval.");
    var gcd = ContainerWriterTools.GreatestCommonDivisor(timeBase.Numerator, timeBase.Denominator);
    timeBase = new(timeBase.Numerator / gcd, timeBase.Denominator / gcd);
    var privateData = video.ContainerPrivateData.Span;
    byte flags = 0;
    int interval;
    if (!privateData.IsEmpty) {
      if (privateData.Length != 5 && (privateData.Length != 6 || privateData[5] != 1))
        throw new NotSupportedException("Unknown DXA video container configuration.");
      flags = privateData[0];
      this._omitSoundMarker = privateData.Length == 6;
      if (this._omitSoundMarker && this._audio != null)
        throw new NotSupportedException("DXA direct-video layout cannot carry embedded audio.");
      interval = BinaryPrimitives.ReadInt32BigEndian(privateData[1..]);
      if (DxaContainer.TimeBase(interval) != timeBase)
        throw new NotSupportedException("DXA packet-copy requires unchanged timing.");
    } else {
      var scaled = (Int128)timeBase.Numerator * 1000;
      if (scaled % timeBase.Denominator == 0 && scaled / timeBase.Denominator <= int.MaxValue)
        interval = (int)(scaled / timeBase.Denominator);
      else {
        scaled *= 100;
        if (scaled % timeBase.Denominator != 0 || scaled / timeBase.Denominator > int.MaxValue)
          throw new NotSupportedException("DXA cannot represent the supplied frame interval exactly.");
        interval = -(int)(scaled / timeBase.Denominator);
      }
    }
    var height = (long)video.Height * ((flags & 0xC0) == 0 ? 1 : 2);
    if (video.Width is <= 0 or > ushort.MaxValue || height is <= 0 or > ushort.MaxValue)
      throw new NotSupportedException("DXA dimensions must fit the 16-bit header.");
    "DEXA"u8.CopyTo(this._header);
    this._header[4] = flags;
    BinaryPrimitives.WriteInt32BigEndian(this._header.AsSpan(7), interval);
    BinaryPrimitives.WriteUInt16BigEndian(this._header.AsSpan(11), (ushort)video.Width);
    BinaryPrimitives.WriteUInt16BigEndian(this._header.AsSpan(13), (ushort)height);
  }

  public static string PrimaryExtension => ".dxa";
  public static string[] FileExtensions => [".dxa"];

  public static DxaWriter Create(IReadOnlyList<MediaStreamInfo> streams, VideoMetadata metadata) {
    ArgumentNullException.ThrowIfNull(metadata);
    return new(streams);
  }

  public void WritePacket(CodedPacket packet) {
    if (this._finished)
      throw new InvalidOperationException("The DXA writer has already finished.");
    switch (packet.StreamIndex) {
      case 0:
        if (this._frames == ushort.MaxValue
            || packet.PresentationTimestamp is { } pts && pts != this._frames
            || packet.DecodeTimestamp is { } dts && dts != this._frames
            || packet.Duration is { } duration && duration != 1)
          throw new InvalidDataException("DXA video requires consecutive frame ticks and at most 65535 frames.");
        if (DxaContainer.PacketLength(packet.Data.Span, out _, out var palette) != packet.Data.Length)
          throw new InvalidDataException("DXA video packet must hold exactly one frame.");
        if (!packet.ContainerPrivateData.IsEmpty) {
          if (palette || !packet.ContainerPrivateData.Span.SequenceEqual("NULL"u8))
            throw new NotSupportedException("DXA video packet metadata must be an unchanged-palette NULL tag.");
          this._videoData.Write(packet.ContainerPrivateData.Span);
        }
        this._videoData.Write(packet.Data.Span);
        ++this._frames;
        break;
      case 1 when this._audio != null:
        if (!packet.ContainerPrivateData.IsEmpty)
          throw new NotSupportedException("DXA WAVE cannot store extra packet metadata.");
        this._audioData.Write(packet.Data.Span);
        break;
      default:
        throw new NotSupportedException($"DXA cannot store packet stream {packet.StreamIndex}.");
    }
  }

  public byte[] Finish() {
    if (this._finished)
      throw new InvalidOperationException("The DXA writer has already finished.");
    this._finished = true;
    if (this._frames == 0)
      throw new InvalidDataException("DXA requires at least one video frame.");
    BinaryPrimitives.WriteUInt16BigEndian(this._header.AsSpan(5), (ushort)this._frames);
    using var output = new MemoryStream();
    output.Write(this._header);
    if (this._audio == null) {
      if (!this._omitSoundMarker)
        output.Write("NULL"u8);
    }
    else {
      var wave = DxaWave.Build(this._audio, this._audioData.ToArray());
      output.Write("WAVE"u8);
      ContainerWriterTools.WriteUInt32BigEndian(output, (uint)wave.Length);
      output.Write(wave);
    }
    this._videoData.Position = 0;
    this._videoData.CopyTo(output);
    return output.ToArray();
  }
}
