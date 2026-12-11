using System;
using System.Collections.Generic;
using System.IO;
using FileFormat.Codecs.Dv;
using FileFormat.Core;

namespace FileFormat.DvVideo;

/// <summary>Writes raw DV DIF frames, optionally embedding 16-bit PCM audio into audio DIF blocks.</summary>
[VerifiedBy(ConformanceOracle.FFmpeg)]
public sealed class DvVideoWriter : IVideoContainerWriter<DvVideoWriter> {

  private static readonly CodecTag[] _ACCEPTED_VIDEO = [
    CodecTag.FromCharacters("dvsd"),
    CodecTag.FromCharacters("dv25"),
    CodecTag.FromCharacters("dv50"),
    CodecTag.FromCharacters("dvhd"),
    CodecTag.FromCharacters("dvh1"),
    CodecTag.FromCharacters("dvh2"),
    CodecTag.FromCharacters("dvh3"),
    CodecTag.FromCharacters("dvh4"),
    CodecTag.FromCharacters("dvh5"),
    CodecTag.FromCharacters("dvh6"),
    CodecTag.FromCharacters("dvhp"),
    CodecTag.FromCharacters("dvhq"),
    CodecTag.FromCharacters("dvsl"),
    CodecTag.FromCharacters("dvc "),
    CodecTag.FromCharacters("dvcp"),
    CodecTag.FromCharacters("CDVH"),
  ];

  private readonly int _videoStreamIndex;
  private readonly int? _audioStreamIndex;
  private readonly int _audioSampleRate;
  private readonly List<byte[]> _videoFrames = [];
  private readonly Queue<byte[]> _pendingAudio = new();
  private bool _finished;

  private DvVideoWriter(IReadOnlyList<MediaStreamInfo> streams, VideoMetadata metadata) {
    ArgumentNullException.ThrowIfNull(streams);
    ArgumentNullException.ThrowIfNull(metadata);

    if (streams.Count is < 1 or > 2)
      throw new NotSupportedException($"Raw DV DIF streams carry 1 video stream and optionally 1 PCM audio stream; {streams.Count} were supplied.");

    var videoIdx = -1;
    int? audioIdx = null;
    var sampleRate = 48_000;

    foreach (var stream in streams) {
      ArgumentNullException.ThrowIfNull(stream);
      if (stream.Kind == MediaStreamKind.Video) {
        if (videoIdx >= 0)
          throw new NotSupportedException("Raw DV DIF carries at most one video stream.");
        if (!_AcceptsVideo(stream))
          throw new NotSupportedException($"Raw DV DIF cannot carry video stream {stream.Index} as '{stream.Codec}'.");
        videoIdx = stream.Index;
      } else if (stream.Kind == MediaStreamKind.Audio) {
        if (audioIdx.HasValue)
          throw new NotSupportedException("Raw DV DIF carries at most one audio stream.");
        if (stream.SampleRate is not (0 or 48_000 or 44_100 or 32_000))
          throw new NotSupportedException($"Raw DV DIF audio supports 48000, 44100 or 32000 Hz, not {stream.SampleRate} Hz.");
        audioIdx = stream.Index;
        sampleRate = stream.SampleRate > 0 ? stream.SampleRate : 48_000;
      } else {
        throw new NotSupportedException($"Raw DV DIF does not support {stream.Kind} stream {stream.Index}.");
      }
    }

    if (videoIdx < 0)
      throw new NotSupportedException("Raw DV DIF requires a DV video stream.");

    this._videoStreamIndex = videoIdx;
    this._audioStreamIndex = audioIdx;
    this._audioSampleRate = sampleRate;
  }

  public static string PrimaryExtension => ".dv";
  public static string[] FileExtensions => [".dv", ".dif"];

  public static DvVideoWriter Create(IReadOnlyList<MediaStreamInfo> streams, VideoMetadata metadata)
    => new(streams, metadata);

  public void WritePacket(CodedPacket packet) {
    if (this._finished)
      throw new InvalidOperationException("DV writer has already been finished.");

    if (packet.StreamIndex == this._videoStreamIndex) {
      var span = packet.Data.Span;
      if (!DvVideoReader.LooksLikeDvStream(span) || span.Length < DvProfile.IdentificationBytes)
        throw new InvalidDataException("Each DV video packet must be a complete DIF frame beginning with a DIF header block.");

      var profile = DvProfile.Identify(span);
      if (span.Length != profile.FrameSize)
        throw new InvalidDataException(
          $"DV frame for {profile.Name} must be exactly {profile.FrameSize} bytes; received {span.Length}.");

      var copy = span.ToArray();
      this._videoFrames.Add(copy);
      return;
    }

    if (this._audioStreamIndex.HasValue && packet.StreamIndex == this._audioStreamIndex.Value) {
      this._pendingAudio.Enqueue(packet.Data.ToArray());
      return;
    }

    throw new ArgumentOutOfRangeException(nameof(packet), packet.StreamIndex,
      $"Stream {packet.StreamIndex} was not declared when the DV writer was created.");
  }

  public byte[] Finish() {
    if (this._finished)
      throw new InvalidOperationException("DV writer has already been finished.");

    this._finished = true;

    using var output = new MemoryStream();
    for (var frameIndex = 0; frameIndex < this._videoFrames.Count; ++frameIndex) {
      var frame = this._videoFrames[frameIndex];
      var profile = DvProfile.Identify(frame);

      if (this._pendingAudio.TryDequeue(out var pcm) && pcm.Length > 0) {
        // Only overwrite audio DIF blocks when the frame does not already carry valid AAUX packs
        // (preserving exact packet-copy remuxing while supporting fresh video+audio muxing).
        if (!DvVideoReader._TryReadAudioHeader(frame, profile, out _))
          DvVideoReader.EmbedAudio16BitStereo(frame, profile, pcm, this._audioSampleRate);
      }

      // If the frame carries no Title Time Code (0x13) pack in its subcode blocks, populate a valid
      // sequential timecode so raw DV demuxers (including FFmpeg) do not report an invalid timecode.
      _EnsureTimecodePack(frame, profile, frameIndex);

      output.Write(frame);
    }

    return output.ToArray();
  }

  private static void _EnsureTimecodePack(Span<byte> frame, DvProfile profile, int frameIndex) {
    const int DIF_BLOCK_SIZE = DvProfile.DifBlockSize;
    const int DIF_SEQ_SIZE = 150 * DIF_BLOCK_SIZE;
    var sequences = Math.Min(profile.SequencesPerChannel, frame.Length / DIF_SEQ_SIZE);

    for (var ds = 0; ds < sequences; ++ds) {
      var seqBase = ds * DIF_SEQ_SIZE;
      for (var sb = 1; sb <= 2; ++sb) {
        var blockOffset = seqBase + sb * DIF_BLOCK_SIZE;
        for (var ssyb = 0; ssyb < 6; ++ssyb)
          if (frame[blockOffset + 3 + ssyb * 8 + 3] == 0x13)
            return;
      }
    }

    var fps = profile.SequenceFlag == 1 ? 25 : 30;
    var ff = frameIndex % fps;
    var totalSeconds = frameIndex / fps;
    var ss = totalSeconds % 60;
    var mm = (totalSeconds / 60) % 60;
    var hh = (totalSeconds / 3600) % 24;

    ReadOnlySpan<byte> pack = [
      0x13,
      (byte)(((ff / 10) << 4) | (ff % 10)),
      (byte)(0x80 | ((ss / 10) << 4) | (ss % 10)),
      (byte)(0x80 | ((mm / 10) << 4) | (mm % 10)),
      (byte)(0xC0 | ((hh / 10) << 4) | (hh % 10)),
    ];

    for (var ds = 0; ds < sequences; ++ds) {
      var seqBase = ds * DIF_SEQ_SIZE;
      for (var sb = 1; sb <= 2; ++sb) {
        var blockOffset = seqBase + sb * DIF_BLOCK_SIZE;
        for (var ssyb = 0; ssyb < 6; ++ssyb) {
          var packOffset = blockOffset + 3 + ssyb * 8 + 3;
          if (frame[packOffset] == 0xFF)
            pack.CopyTo(frame.Slice(packOffset, 5));
        }
      }
    }
  }

  private static bool _AcceptsVideo(MediaStreamInfo stream) {
    foreach (var tag in _ACCEPTED_VIDEO)
      if (stream.Codec.EqualsIgnoringCase(tag))
        return true;

    return stream.CodecId is "dvvideo" or "dv";
  }
}
