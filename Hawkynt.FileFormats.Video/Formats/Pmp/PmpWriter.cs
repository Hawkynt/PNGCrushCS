using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FileFormat.Core;
using FileFormat.H264Video;
using FileFormat.Mpeg4Video;
using Hawkynt.FileFormats.Video;

namespace FileFormat.Pmp;

/// <summary>Writes version-one PMP groups, preserving native framing or interleaving new tracks by their sample clocks.</summary>
[VerifiedBy(ConformanceOracle.FFmpeg)]
public sealed class PmpWriter : IVideoContainerWriter<PmpWriter> {

  private readonly IReadOnlyList<MediaStreamInfo> _streams;
  private readonly List<uint> _index = [];
  private readonly MemoryStream _groups = new();
  private readonly List<CodedPacket>[] _audio;
  private readonly List<CodedPacket> _pendingVideo = [];
  private readonly List<CodedPacket>[] _pendingAudio;
  private readonly bool _repack;
  private readonly uint _videoCodec;
  private readonly uint _audioCodec;
  private readonly uint _scale;
  private readonly uint _rate;
  private readonly uint _audioScale;
  private readonly uint _sampleRate;
  private readonly uint _stereo;
  private readonly uint _declaredMaximum;
  private readonly Rational _inputTimeBase;
  private readonly long[] _audioTimestamps;
  private CodedPacket? _video;
  private int _maximum;
  private int _lastTrack;
  private bool _finished;

  private PmpWriter(IReadOnlyList<MediaStreamInfo> streams, VideoMetadata metadata) {
    ArgumentNullException.ThrowIfNull(streams);
    ArgumentNullException.ThrowIfNull(metadata);
    if (streams.Count is 0 or > 65536 || streams[0].Index != 0 || streams[0].Kind != MediaStreamKind.Video)
      throw new NotSupportedException("PMP requires video stream zero followed by audio tracks.");
    var video = streams[0];
    this._streams = streams.ToArray();
    this._videoCodec = _VideoCodec(video.Codec);
    if (video.Width <= 0 || video.Height <= 0)
      throw new NotSupportedException("PMP requires positive video dimensions.");
    var frameTime = video.FrameRate.IsKnown
      ? new Rational(video.FrameRate.Denominator, video.FrameRate.Numerator)
      : video.TimeBase;
    if (!frameTime.IsKnown || frameTime.Numerator is <= 0 or > int.MaxValue || frameTime.Denominator is <= 0 or > int.MaxValue)
      throw new NotSupportedException("PMP requires a positive fixed frame interval.");
    this._scale = (uint)frameTime.Numerator;
    this._rate = (uint)frameTime.Denominator;
    this._inputTimeBase = video.TimeBase.IsKnown ? video.TimeBase : frameTime;
    _ValidateTimeBase(this._inputTimeBase);
    this._audio = new List<CodedPacket>[streams.Count - 1];
    this._audioTimestamps = new long[this._audio.Length];

    var privateData = video.ContainerPrivateData;
    this._repack = privateData.IsEmpty && this._audio.Length != 0;
    this._pendingAudio = this._repack ? new List<CodedPacket>[this._audio.Length] : [];
    if (!privateData.IsEmpty) {
      if (privateData.Length != 24 || PmpContainer._Word(privateData.Span, 4) != (uint)this._audio.Length)
        throw new NotSupportedException("PMP cannot interpret these container-private audio header fields.");
      this._audioCodec = PmpContainer._Word(privateData.Span, 0);
      this._declaredMaximum = PmpContainer._Word(privateData.Span, 8);
      this._audioScale = PmpContainer._Word(privateData.Span, 12);
      this._sampleRate = PmpContainer._Word(privateData.Span, 16);
      this._stereo = PmpContainer._Word(privateData.Span, 20);
    } else if (this._audio.Length != 0) {
      var audio = streams[1];
      this._audioCodec = _AudioCodec(audio.Codec);
      this._audioScale = this._audioCodec == 0 ? (audio.SampleRate < 32000 ? 576u : 1152u) : 1024u;
      this._sampleRate = checked((uint)Math.Max(0, audio.SampleRate));
      this._stereo = audio.Channels == 2 ? 1u : 0u;
    } else {
      this._audioScale = 1152;
      this._sampleRate = 44100;
      this._stereo = 1;
    }

    for (var i = 1; i < streams.Count; ++i) {
      var audio = streams[i];
      if (audio.Index != i || audio.Kind != MediaStreamKind.Audio)
        throw new NotSupportedException("PMP supports only contiguous audio tracks after its video stream.");
      if (_AudioCodec(audio.Codec) != this._audioCodec || audio.SampleRate <= 0 || audio.SampleRate != this._sampleRate
          || audio.Channels is < 1 or > 2 || audio.Channels != this._stereo + 1
          || this._audioScale is 0 or > int.MaxValue)
        throw new NotSupportedException("PMP audio tracks must share codec, sample rate and mono/stereo geometry.");
      if (!audio.ContainerPrivateData.IsEmpty)
        throw new NotSupportedException("PMP cannot carry foreign audio container-private data.");
      if (audio.TimeBase.IsKnown)
        _ValidateTimeBase(audio.TimeBase);
      this._audio[i - 1] = [];
      if (this._repack)
        this._pendingAudio[i - 1] = [];
    }
  }

  public static string PrimaryExtension => ".pmp";
  public static string[] FileExtensions => [".pmp"];

  public static PmpWriter Create(IReadOnlyList<MediaStreamInfo> streams, VideoMetadata metadata) => new(streams, metadata);

  public void WritePacket(CodedPacket packet) {
    if (this._finished)
      throw new InvalidOperationException("The PMP writer has already finished.");
    if (packet.StreamIndex < 0 || packet.StreamIndex >= this._streams.Count)
      throw new InvalidDataException($"PMP does not have stream {packet.StreamIndex}.");
    if (packet.StreamIndex == 0) {
      if (!this._repack)
        this._FlushGroup();
      var ordinal = this._repack ? this._pendingVideo.Count : this._index.Count;
      var expected = (Int128)ordinal * this._scale * this._inputTimeBase.Denominator;
      var divisor = (Int128)this._rate * this._inputTimeBase.Numerator;
      if (divisor <= 0 || (packet.DecodeTimestamp ?? packet.PresentationTimestamp) is long timestamp && (Int128)timestamp * divisor != expected)
        throw new NotSupportedException("PMP cannot represent discontinuous video decode timestamps.");
      if (!packet.ContainerPrivateData.IsEmpty && (this._repack || packet.ContainerPrivateData.Length != 9))
        throw new NotSupportedException("PMP group-private data requires a native PMP stream description and must contain the count and two delay words.");
      // Convert only out-of-band configuration; already in-band packets are copied verbatim.
      var video = this._streams[0];
      if (!video.CodecPrivateData.IsEmpty) {
        byte[] bytes;
        if (this._videoCodec == 1) {
          var writer = H264VideoWriter.Create([video], VideoMetadata.Empty);
          writer.WritePacket(packet with { ContainerPrivateData = default });
          bytes = writer.Finish();
        } else {
          var writer = Mpeg4VideoWriter.Create([video], VideoMetadata.Empty);
          writer.WritePacket(packet with { ContainerPrivateData = default });
          bytes = writer.Finish();
        }
        packet = packet with { Data = bytes };
      }
      if (this._repack)
        this._pendingVideo.Add(packet);
      else
        this._video = packet;
      this._lastTrack = 0;
      return;
    }

    if (!this._repack && (this._video == null || packet.StreamIndex < this._lastTrack))
      throw new InvalidDataException("PMP packets must be grouped video first, then audio in track order.");
    if (!packet.ContainerPrivateData.IsEmpty)
      throw new NotSupportedException("PMP audio packets cannot carry container-private data.");
    var track = packet.StreamIndex - 1;
    var stream = this._streams[packet.StreamIndex];
    var expectedAudio = this._audioTimestamps[track];
    var timeBase = stream.TimeBase.IsKnown ? stream.TimeBase : new Rational(1, stream.SampleRate);
    if ((packet.PresentationTimestamp ?? packet.DecodeTimestamp) is long audioTimestamp
        && (Int128)audioTimestamp * timeBase.Numerator * this._sampleRate != (Int128)expectedAudio * timeBase.Denominator)
      throw new NotSupportedException("PMP cannot represent discontinuous audio timestamps.");
    if (packet.Duration is long duration
        && (Int128)duration * timeBase.Numerator * this._sampleRate != (Int128)this._audioScale * timeBase.Denominator)
      throw new NotSupportedException("PMP requires a fixed sample count per coded audio packet.");
    if (this._repack)
      this._pendingAudio[track].Add(packet);
    else {
      if (this._audio[track].Count == byte.MaxValue)
        throw new NotSupportedException("PMP stores at most 255 audio frames per track in a group.");
      this._audio[track].Add(packet);
    }
    this._audioTimestamps[track] += this._audioScale;
    this._lastTrack = packet.StreamIndex;
  }

  private static void _ValidateTimeBase(Rational timeBase) {
    if (timeBase.Numerator is <= 0 or > int.MaxValue || timeBase.Denominator is <= 0 or > int.MaxValue)
      throw new NotSupportedException("PMP requires positive timestamp units with 32-bit numerator and denominator.");
  }

  private void _FlushRepackedGroups() {
    var available = this._pendingAudio[0].Count;
    if (this._pendingAudio.Any(track => track.Count != available))
      throw new NotSupportedException("PMP requires the same number of coded audio frames in each track.");

    var consumed = 0;
    var denominator = (Int128)this._rate * this._audioScale;
    for (var frame = 0; frame < this._pendingVideo.Count; ++frame) {
      // Count audio frame starts strictly before this video interval's end. Keep the
      // calculation rational so NTSC and non-integral audio/video ratios never drift.
      var numerator = (Int128)(frame + 1) * this._scale * this._sampleRate;
      var boundary = (numerator + denominator - 1) / denominator;
      var end = boundary >= available ? available : (int)boundary;
      var count = end - consumed;
      if (count is <= 0 or > byte.MaxValue)
        throw new NotSupportedException("PMP requires one to 255 audio frames per track in every new group.");

      this._video = this._pendingVideo[frame];
      for (var track = 0; track < this._audio.Length; ++track)
        for (var i = consumed; i < end; ++i)
          this._audio[track].Add(this._pendingAudio[track][i]);

      this._FlushGroup();
      consumed = end;
    }

    if (consumed != available)
      throw new NotSupportedException("PMP cannot carry audio frames beginning after the video timeline.");
    this._pendingVideo.Clear();
    foreach (var track in this._pendingAudio)
      track.Clear();
  }

  private void _FlushGroup() {
    if (this._video is not { } video)
      return;
    var count = this._audio.Length == 0
      ? (video.ContainerPrivateData.IsEmpty ? 1 : video.ContainerPrivateData.Span[0])
      : this._audio[0].Count;
    if (this._audio.Any(a => a.Count != count))
      throw new NotSupportedException("PMP requires equal per-group audio packet counts for every track.");
    if (!video.ContainerPrivateData.IsEmpty && video.ContainerPrivateData.Span[0] != count)
      throw new InvalidDataException("PMP group-private audio count disagrees with supplied packets.");
    this._maximum = Math.Max(this._maximum, count);

    var size = 13L + 4L * count * this._audio.Length + video.Data.Length;
    foreach (var track in this._audio)
      foreach (var packet in track)
        size += packet.Data.Length;
    if (size > int.MaxValue)
      throw new NotSupportedException("PMP group exceeds its 31-bit index size.");

    this._index.Add(((uint)size << 1) | (video.IsKeyFrame ? 1u : 0u));
    this._groups.WriteByte((byte)count);
    if (video.ContainerPrivateData.IsEmpty) {
      ContainerWriterTools.WriteUInt32LittleEndian(this._groups, 0);
      ContainerWriterTools.WriteUInt32LittleEndian(this._groups, 0);
    } else
      this._groups.Write(video.ContainerPrivateData.Span[1..]);
    ContainerWriterTools.WriteUInt32LittleEndian(this._groups, (uint)video.Data.Length);
    foreach (var track in this._audio)
      foreach (var packet in track)
        ContainerWriterTools.WriteUInt32LittleEndian(this._groups, (uint)packet.Data.Length);
    this._groups.Write(video.Data.Span);
    foreach (var track in this._audio) {
      foreach (var packet in track)
        this._groups.Write(packet.Data.Span);
      track.Clear();
    }
    this._video = null;
  }

  public byte[] Finish() {
    if (this._finished)
      throw new InvalidOperationException("The PMP writer has already finished.");
    if (this._repack)
      this._FlushRepackedGroups();
    else
      this._FlushGroup();
    this._finished = true;
    using var output = new MemoryStream();
    output.Write("pmpm"u8);
    var video = this._streams[0];
    uint[] words = [1, this._videoCodec, (uint)this._index.Count, (uint)video.Width, (uint)video.Height,
      this._scale, this._rate, this._audioCodec, (uint)this._audio.Length,
      Math.Max(this._declaredMaximum, (uint)this._maximum), this._audioScale, this._sampleRate, this._stereo];
    foreach (var word in words)
      ContainerWriterTools.WriteUInt32LittleEndian(output, word);
    foreach (var entry in this._index)
      ContainerWriterTools.WriteUInt32LittleEndian(output, entry);
    this._groups.Position = 0;
    this._groups.CopyTo(output);
    this._groups.Dispose();
    return output.ToArray();
  }

  private static uint _VideoCodec(CodecTag tag) {
    if (tag.EqualsIgnoringCase(CodecTag.FromCharacters("H264")) || tag.EqualsIgnoringCase(CodecTag.FromCharacters("avc1"))
        || tag.EqualsIgnoringCase(CodecTag.FromCharacters("avc3")) || tag.EqualsIgnoringCase(CodecTag.FromCharacters("X264")))
      return 1;
    foreach (var name in new[] { "mp4v", "XVID", "DIVX", "DX50", "FMP4", "M4S2", "MP4S" })
      if (tag.EqualsIgnoringCase(CodecTag.FromCharacters(name)))
        return 0;
    throw new NotSupportedException($"PMP cannot carry video codec {tag}.");
  }

  private static uint _AudioCodec(CodecTag tag) {
    if (tag.EqualsIgnoringCase(CodecTag.FromCharacters(".mp3")) || tag.EqualsIgnoringCase(CodecTag.FromCharacters("MP3 "))
        || tag.Value == 0x55)
      return 0;
    if (tag.EqualsIgnoringCase(CodecTag.FromCharacters("mp4a")) || tag.EqualsIgnoringCase(CodecTag.FromCharacters("AAC ")))
      return 1;
    throw new NotSupportedException($"PMP cannot carry audio codec {tag}.");
  }
}
