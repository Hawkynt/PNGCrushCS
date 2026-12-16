using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FileFormat.Core;
using Hawkynt.FileFormats.Video;

namespace FileFormat.BethsoftVid;

/// <summary>Packet-copy muxer for native Bethesda VID RLE and mono PCM.</summary>
public sealed class BethsoftVidWriter : IVideoContainerWriter<BethsoftVidWriter> {
  private readonly MemoryStream _output = new();
  private readonly MediaStreamInfo _video;
  private readonly MediaStreamInfo? _audio;
  private readonly int _delay;
  private int _rate = BethsoftVidContainer.DefaultRate;
  private int _count;
  private int _nextIndex;
  private bool _audioStarted;
  private bool _videoStarted;
  private bool _finished;
  private long _videoTime;
  private long _audioTime;

  private BethsoftVidWriter(IReadOnlyList<MediaStreamInfo> streams) {
    ArgumentNullException.ThrowIfNull(streams);
    // A lone video stream keeps whatever index its source gave it; two streams must be numbered in
    // the order the native demuxer would discover them, so the first block decides the index.
    if (streams.Count is < 1 or > 2 || streams.Count == 2 && streams.Where((s, i) => s.Index != i).Any())
      throw new NotSupportedException("Bethesda VID needs one video and at most one audio stream with consecutive indices.");
    var video = streams.Where(s => s.Kind == MediaStreamKind.Video).ToArray();
    if (video.Length != 1 || video[0].Codec != BethsoftVidContainer.VideoCodec)
      throw new NotSupportedException("Bethesda VID requires native VID RLE video.");
    this._video = video[0];
    this._nextIndex = streams.Count == 1 ? this._video.Index : 0;
    if (this._video.Width is <= 0 or > ushort.MaxValue || this._video.Height is <= 0 or > ushort.MaxValue
        || (long)this._video.Width * this._video.Height > int.MaxValue)
      throw new NotSupportedException("Bethesda VID dimensions cannot be represented.");
    if (streams.Count == 2) {
      this._audio = streams[1 - this._video.Index];
      if (this._audio.Kind != MediaStreamKind.Audio || this._audio.Codec != BethsoftVidContainer.AudioCodec
          || this._audio.Channels != 1 || this._audio.BitsPerSample != 8 || this._audio.SampleRate <= 0
          || this._audio.TimeBase != new Rational(1, this._audio.SampleRate))
        throw new NotSupportedException("Bethesda VID supports only unsigned 8-bit mono PCM with a sample clock.");
    }
    var extra = this._video.ContainerPrivateData.Span;
    if (extra.Length is not (0 or 4))
      throw new NotSupportedException("Bethesda VID stream header data must contain four bytes.");
    this._delay = extra.IsEmpty ? 0 : BethsoftVidContainer.Read16(extra, 0);
    this._output.Write("VID\0\x02"u8);
    ContainerWriterTools.WriteUInt16LittleEndian(this._output, 0);
    ContainerWriterTools.WriteUInt16LittleEndian(this._output, (ushort)this._video.Width);
    ContainerWriterTools.WriteUInt16LittleEndian(this._output, (ushort)this._video.Height);
    if (extra.IsEmpty) {
      ContainerWriterTools.WriteUInt16LittleEndian(this._output, 0);
      ContainerWriterTools.WriteUInt16LittleEndian(this._output, 14);
    } else
      this._output.Write(extra);
  }

  public static string PrimaryExtension => ".vid";
  public static string[] FileExtensions => [".vid"];
  public static BethsoftVidWriter Create(IReadOnlyList<MediaStreamInfo> streams, VideoMetadata metadata) => new(streams);

  private static void _CheckTime(CodedPacket packet, long expected) {
    if (packet.PresentationTimestamp is { } pts && pts != expected || packet.DecodeTimestamp is { } dts && dts != expected)
      throw new NotSupportedException("Bethesda VID cannot store timestamp gaps or reordered packets.");
  }

  public void WritePacket(CodedPacket packet) {
    if (this._finished)
      throw new InvalidOperationException("Bethesda VID writer has finished.");
    var data = packet.Data.Span;
    if (packet.StreamIndex == this._video.Index) {
      _CheckTime(packet, this._videoTime);
      if (!this._videoStarted && (packet.StreamIndex != this._nextIndex || this._video.TimeBase != new Rational(185, this._rate)))
        throw new NotSupportedException("Bethesda VID video stream order or audio-derived time base is not representable.");
      var at = 0;
      if (data.Length > 0 && data[0] == 2) {
        BethsoftVidContainer.Require(data, 0, 769);
        at = 769;
      }
      BethsoftVidContainer.Require(data, at, 1);
      var type = data[at];
      if (!BethsoftVidContainer.IsPicture(type) || BethsoftVidContainer.PictureEnd(data, at + 1, type, this._video.Width, this._video.Height) != data.Length)
        throw new InvalidDataException("Invalid Bethesda VID picture packet.");
      if (packet.Duration is not { } duration || duration < this._delay || duration - this._delay > ushort.MaxValue || this._count == ushort.MaxValue)
        throw new NotSupportedException("Bethesda VID picture duration or count is not representable.");
      this._output.Write(data[..(at + 1)]);
      ContainerWriterTools.WriteUInt16LittleEndian(this._output, (ushort)(duration - this._delay));
      this._output.Write(data[(at + 1)..]);
      if (!this._videoStarted) {
        this._videoStarted = true;
        ++this._nextIndex;
      }
      ++this._count;
      this._videoTime += duration;
      return;
    }
    if (this._audio == null || packet.StreamIndex != this._audio.Index)
      throw new NotSupportedException("Unknown Bethesda VID packet stream.");
    _CheckTime(packet, this._audioTime);
    if (data.Length > ushort.MaxValue || packet.Duration is { } audioDuration && audioDuration != data.Length)
      throw new NotSupportedException("Bethesda VID PCM duration or block length is not representable.");
    var prefix = packet.ContainerPrivateData.Span;
    if (!this._audioStarted && packet.StreamIndex != this._nextIndex)
      throw new NotSupportedException("Bethesda VID audio stream order is not representable.");
    if (!this._audioStarted && prefix.IsEmpty && this._audio.SampleRate != this._rate) {
      for (var i = 0; i <= 255; ++i)
        if (BethsoftVidContainer.Rate((byte)i) == this._audio.SampleRate) {
          prefix = new byte[] { 0, 0, (byte)i };
          break;
        }
    }
    if (!prefix.IsEmpty && (prefix.Length != 3 || BethsoftVidContainer.Rate(prefix[2]) != this._audio.SampleRate))
      throw new NotSupportedException("Bethesda VID audio time constant is not representable.");
    if (prefix.IsEmpty && this._audio.SampleRate != this._rate)
      throw new NotSupportedException("Bethesda VID audio sample rate is not representable.");
    this._output.WriteByte(prefix.IsEmpty ? (byte)0x7d : (byte)0x7c);
    this._output.Write(prefix);
    ContainerWriterTools.WriteUInt16LittleEndian(this._output, (ushort)data.Length);
    this._output.Write(data);
    if (!prefix.IsEmpty)
      this._rate = BethsoftVidContainer.Rate(prefix[2]);
    if (!this._audioStarted) {
      this._audioStarted = true;
      ++this._nextIndex;
    }
    this._audioTime += data.Length;
  }

  public byte[] Finish() {
    if (this._finished)
      throw new InvalidOperationException("Bethesda VID writer has finished.");
    if (!this._videoStarted || this._audio != null && !this._audioStarted)
      throw new InvalidDataException("Bethesda VID declared streams must have packets.");
    this._finished = true;
    this._output.WriteByte(0x14);
    this._output.Position = 5;
    ContainerWriterTools.WriteUInt16LittleEndian(this._output, (ushort)this._count);
    return this._output.ToArray();
  }
}
