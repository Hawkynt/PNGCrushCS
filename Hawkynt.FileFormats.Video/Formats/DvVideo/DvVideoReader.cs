using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using FileFormat.Codecs.Dv;
using FileFormat.Core;

namespace FileFormat.DvVideo;

/// <summary>Parses raw DV DIF frames, audio DIF blocks, subcode timecode and recording date packs.</summary>
internal static class DvVideoReader {

  private const int _DIF_BLOCK_SIZE = DvProfile.DifBlockSize;
  private const int _DIF_SEQUENCE_BLOCKS = 150;
  private const int _DIF_SEQUENCE_SIZE = _DIF_SEQUENCE_BLOCKS * _DIF_BLOCK_SIZE; // 12,000 bytes
  private const int _AUDIO_BLOCKS_PER_SEQUENCE = 9;
  private const int _AUDIO_PAYLOAD_OFFSET = 8;
  private const int _AUDIO_PAYLOAD_SIZE = 72;

  private static readonly CodecTag _VIDEO_CODEC = CodecTag.FromCharacters("dvsd");
  private static readonly CodecTag _AUDIO_CODEC = CodecTag.FromCharacters("sowt"); // 16-bit signed little-endian PCM

  // IEC 61834-2 Table 17 (525/60) & Table 18 (625/50) audio sample de-shuffling indices.
  private static readonly int[,] _SHUFFLE_525 = {
    { 0, 15, 30, 10, 25, 40, 5, 20, 35 },
    { 3, 18, 33, 13, 28, 43, 8, 23, 38 },
    { 6, 21, 36, 1, 16, 31, 11, 26, 41 },
    { 9, 24, 39, 4, 19, 34, 14, 29, 44 },
    { 12, 27, 42, 7, 22, 37, 2, 17, 32 },
  };

  private static readonly int[,] _SHUFFLE_625 = {
    { 0, 18, 36, 13, 31, 49, 8, 26, 44 },
    { 3, 21, 39, 16, 34, 52, 11, 29, 47 },
    { 6, 24, 42, 1, 19, 37, 14, 32, 50 },
    { 9, 27, 45, 4, 22, 40, 17, 35, 53 },
    { 12, 30, 48, 7, 25, 43, 2, 20, 38 },
    { 15, 33, 51, 10, 28, 46, 5, 23, 41 },
  };

  private static readonly int[] _SAMPLE_RATES = [48_000, 44_100, 32_000];
  private static readonly int[] _MIN_SAMPLES_525 = [1580, 1452, 1053];
  private static readonly int[] _MIN_SAMPLES_625 = [1896, 1742, 1264];

  internal readonly record struct AudioHeaderInfo(
    int SampleRate,
    int Channels,
    int SamplesPerFrame,
    bool Is12Bit,
    bool IsLocked,
    bool Is625);

  internal static bool LooksLikeDvStream(ReadOnlySpan<byte> header) {
    // Check DIF Header block 0 (ID0=0x1F, ID1=0x07, ID2=0x00, byte3&0x7F == 0x3F).
    if (header.Length < 8)
      return false;

    if ((header[0] & 0xE0) != 0x00 || (header[0] & 0x0F) != 0x0F)
      return false;
    if (header[1] != 0x07 || header[2] != 0x00)
      return false;
    if ((header[3] & 0x7F) != 0x3F)
      return false;

    // If we have at least two DIF blocks, verify subcode block 0 header at offset 80 (SCT = 1, DBN = 0).
    if (header.Length >= _DIF_BLOCK_SIZE + 3) {
      if ((header[_DIF_BLOCK_SIZE] & 0xE0) != 0x20 || header[_DIF_BLOCK_SIZE + 2] != 0x00)
        return false;
    }

    // If we have the full 6-block identification window, confirm DvProfile recognises it.
    if (header.Length >= DvProfile.IdentificationBytes) {
      try {
        _ = DvProfile.Identify(header);
      } catch (InvalidDataException) {
        return false;
      } catch (NotSupportedException) {
        return false;
      }
    }

    return true;
  }

  internal static DvVideoContainer FromSpan(ReadOnlySpan<byte> data)
    => _Open(data.ToArray());

  internal static DvVideoContainer FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return _Open(data);
  }

  /// <summary>Hands out every whole DIF frame, and the audio de-shuffled out of each.</summary>
  /// <remarks>
  /// A file cut short mid-frame ends at its last whole frame. FFmpeg hands the stump out as one more
  /// frame-sized packet; a DV frame is a fixed size and decodes only whole, so the stump is not a
  /// picture here and is not carried into a remux either.
  /// </remarks>
  internal static IEnumerable<CodedPacket> ReadPackets(DvVideoContainer container, int? streamIndexFilter) {
    var data = container.Data;
    var profile = container.Profile;
    var frameSize = profile.FrameSize;
    var totalFrames = data.Length / frameSize;
    long audioSampleOffset = 0;

    for (var frameIndex = 0; frameIndex < totalFrames; ++frameIndex) {
      var offset = frameIndex * frameSize;
      var frameMemory = data.Slice(offset, frameSize);

      if (streamIndexFilter is null or 0) {
        yield return new(
          StreamIndex: 0,
          Data: frameMemory,
          PresentationTimestamp: frameIndex,
          DecodeTimestamp: frameIndex,
          IsKeyFrame: true);
      }

      if (container.HasAudio && streamIndexFilter is null or 1) {
        if (_TryExtractAudioFrame(frameMemory.Span, profile, out var pcmBytes, out var sampleCount)) {
          yield return new(
            StreamIndex: 1,
            Data: pcmBytes,
            PresentationTimestamp: audioSampleOffset,
            DecodeTimestamp: audioSampleOffset,
            IsKeyFrame: true);
          audioSampleOffset += sampleCount;
        }
      }
    }
  }

  /// <summary>Expands a 12-bit nonlinear DV audio sample to signed 16-bit PCM per IEC 61834-2 Table 15.</summary>
  internal static short Expand12BitSample(int code12) {
    var y = code12 & 0xFFF;
    if (y == 0x800)
      return 0;

    if (y <= 0x1FF)
      return (short)y;

    if (y <= 0x7FF) {
      var shift = (y >> 8) - 1;
      return (short)((y - (shift << 8)) << shift);
    }

    // Negative codes 0x801..0xFFF are exact negation of (0x1000 - y).
    var abs = 0x1000 - y;
    if (abs <= 0x1FF)
      return (short)-abs;

    var negShift = (abs >> 8) - 1;
    return (short)-((abs - (negShift << 8)) << negShift);
  }

  /// <summary>Shuffles 16-bit little-endian stereo PCM samples into the audio DIF blocks of a DV frame.</summary>
  internal static void EmbedAudio16BitStereo(
    Span<byte> frame,
    DvProfile profile,
    ReadOnlySpan<byte> pcmS16Le,
    int sampleRate,
    bool locked = true) {
    var rateIndex = sampleRate switch {
      48_000 => 0,
      44_100 => 1,
      32_000 => 2,
      _ => throw new NotSupportedException($"DV audio supports 48000, 44100 or 32000 Hz, not {sampleRate} Hz."),
    };

    var is625 = profile.SequenceFlag == 1;
    var half = is625 ? 6 : 5;
    var stride = half * _AUDIO_BLOCKS_PER_SEQUENCE;
    var table = is625 ? _SHUFFLE_625 : _SHUFFLE_525;
    var minSamples = is625 ? _MIN_SAMPLES_625[rateIndex] : _MIN_SAMPLES_525[rateIndex];
    var totalSamples = pcmS16Le.Length / 4; // 2 channels * 2 bytes
    var afSize = Math.Clamp(totalSamples - minSamples, 0, 0x3F);

    // Build AAUX Source (0x50) and AAUX Source Control (0x51) packs.
    ReadOnlySpan<byte> aauxSource = [
      0x50,
      (byte)((locked ? 0x00 : 0x80) | 0x40 | afSize),
      0x00, // SM=0, CHN=0 (1 ch per half -> stereo), PA=0, AUDIO_MODE=0
      (byte)(0xC0 | (is625 ? 0x20 : 0x00)), // ML=1, 50/60, STYPE=0 (2ch)
      (byte)(0x80 | (rateIndex << 3)), // EF=1, TC=0, SMP=rateIndex, QU=0 (16-bit)
    ];

    ReadOnlySpan<byte> aauxControl = [0x51, 0x33, 0xCF, 0xA0, 0xFF];

    var sequences = profile.SequencesPerChannel;
    for (var ds = 0; ds < sequences; ++ds) {
      var seqBase = ds * _DIF_SEQUENCE_SIZE;
      var channel = ds < half ? 0 : 1;
      var localDs = ds < half ? ds : ds - half;

      for (var b = 0; b < _AUDIO_BLOCKS_PER_SEQUENCE; ++b) {
        var blockOffset = seqBase + (6 + 16 * b) * _DIF_BLOCK_SIZE;
        frame[blockOffset] = 0x76; // SCT=3 (audio)
        frame[blockOffset + 1] = (byte)((ds << 4) | 0x07);
        frame[blockOffset + 2] = (byte)b;

        // Place AAUX Source / Control packs in their standard IEC 61834 positions.
        var pack = ((ds & 1) == 0 ? b : b + 3) switch {
          3 => aauxSource,
          4 => aauxControl,
          _ => default,
        };
        if (!pack.IsEmpty)
          pack.CopyTo(frame.Slice(blockOffset + 3, 5));
        else
          frame.Slice(blockOffset + 3, 5).Fill(0xFF);

        var baseSample = table[localDs, b];
        var payload = frame.Slice(blockOffset + _AUDIO_PAYLOAD_OFFSET, _AUDIO_PAYLOAD_SIZE);
        for (var i = 0; i < 36; ++i) {
          var sampleIdx = baseSample + i * stride;
          short sample = 0;
          var byteIdx = sampleIdx * 4 + channel * 2;
          if (byteIdx + 2 <= pcmS16Le.Length)
            sample = BinaryPrimitives.ReadInt16LittleEndian(pcmS16Le.Slice(byteIdx, 2));

          BinaryPrimitives.WriteInt16BigEndian(payload.Slice(i * 2, 2), sample);
        }
      }
    }
  }

  private static DvVideoContainer _Open(ReadOnlyMemory<byte> data) {
    if (!LooksLikeDvStream(data.Span))
      throw new InvalidDataException("The stream does not begin with a valid DV DIF header block.");

    if (data.Length < DvProfile.IdentificationBytes)
      throw new InvalidDataException(
        $"A DV stream requires at least {DvProfile.IdentificationBytes} bytes to identify its profile; found {data.Length}.");

    var profile = DvProfile.Identify(data.Span);
    if (data.Length < profile.FrameSize)
      throw new InvalidDataException(
        $"This {profile.Name} stream requires {profile.FrameSize} bytes per frame, but only {data.Length} bytes are present.");

    var firstFrame = data.Span[..profile.FrameSize];
    var frameCount = data.Length / profile.FrameSize;
    var frameRate = new Rational(profile.FrameRateNumerator, profile.FrameRateDenominator);
    var timeBase = new Rational(profile.FrameRateDenominator, profile.FrameRateNumerator);

    var streams = new List<MediaStreamInfo>(2) {
      new() {
        Index = 0,
        Kind = MediaStreamKind.Video,
        Codec = _VIDEO_CODEC,
        CodecId = "dvvideo",
        Width = profile.Width,
        Height = profile.Height,
        FrameRate = frameRate,
        TimeBase = timeBase,
        DeclaredFrameCount = frameCount,
      },
    };

    var streamMetas = new List<MediaStreamMetadata>(2) {
      new(0, MediaStreamKind.Video, _VIDEO_CODEC),
    };

    var hasAudio = _TryReadAudioHeader(firstFrame, profile, out var audioHeader);
    if (hasAudio) {
      streams.Add(new() {
        Index = 1,
        Kind = MediaStreamKind.Audio,
        Codec = _AUDIO_CODEC,
        CodecId = "pcm_s16le",
        SampleRate = audioHeader.SampleRate,
        Channels = audioHeader.Channels,
        BitsPerSample = 16,
        TimeBase = new Rational(1, audioHeader.SampleRate),
      });
      streamMetas.Add(new(1, MediaStreamKind.Audio, _AUDIO_CODEC));
    }

    var textEntries = new List<TextMetadataEntry>();
    var timecode = _TryExtractTimecode(firstFrame, profile);
    if (timecode != null)
      textEntries.Add(new("timecode", timecode));

    DateTimeOffset? creationTime = null;
    var recDate = _TryExtractRecordingDateTime(firstFrame, profile);
    if (recDate != null) {
      textEntries.Add(new("recording_time", recDate));
      if (DateTimeOffset.TryParse(recDate, out var parsedDate))
        creationTime = parsedDate;
    }

    var metadata = new VideoMetadata {
      CreationTime = creationTime,
      TextEntries = textEntries,
      Streams = streamMetas,
    };

    return new(data, profile, [.. streams], metadata, hasAudio);
  }

  internal static bool _TryReadAudioHeader(ReadOnlySpan<byte> frame, DvProfile profile, out AudioHeaderInfo info) {
    info = default;
    var sequences = Math.Min(profile.SequencesPerChannel, frame.Length / _DIF_SEQUENCE_SIZE);
    for (var ds = 0; ds < sequences; ++ds) {
      var seqBase = ds * _DIF_SEQUENCE_SIZE;
      for (var b = 0; b < _AUDIO_BLOCKS_PER_SEQUENCE; ++b) {
        var blockOffset = seqBase + (6 + 16 * b) * _DIF_BLOCK_SIZE;
        if (blockOffset + 8 > frame.Length)
          continue;

        // Verify audio DIF block (SCT == 3) and AAUX Source pack (0x50).
        if ((frame[blockOffset] & 0xE0) != 0x60 || frame[blockOffset + 3] != 0x50)
          continue;

        var pc1 = frame[blockOffset + 4];
        var pc2 = frame[blockOffset + 5];
        var pc3 = frame[blockOffset + 6];
        var pc4 = frame[blockOffset + 7];

        // Invalid/absent AAUX pack has 0xFF bytes.
        if (pc1 == 0xFF && pc2 == 0xFF && pc3 == 0xFF && pc4 == 0xFF)
          continue;

        var quant = pc4 & 0x07;
        var smp = (pc4 >> 3) & 0x07;
        if (quant > 1 || smp > 2)
          continue;

        // Audio mode 0x0F indicates no valid audio in this channel pair.
        if ((pc2 & 0x0F) == 0x0F)
          continue;

        var is625 = ((pc3 >> 5) & 1) != 0 || profile.SequenceFlag == 1;
        var sampleRate = _SAMPLE_RATES[smp];
        var minSamples = is625 ? _MIN_SAMPLES_625[smp] : _MIN_SAMPLES_525[smp];
        var afSize = pc1 & 0x3F;
        var samples = minSamples + afSize;
        var is12Bit = quant == 1;
        var stype = pc3 & 0x1F;
        var chn = (pc2 >> 5) & 0x03;
        var channels = is12Bit && chn == 1 ? 4 : (stype == 2 ? 4 : 2);
        var isLocked = (pc1 & 0x80) == 0;

        info = new(sampleRate, channels, samples, is12Bit, isLocked, is625);
        return true;
      }
    }

    return false;
  }

  private static bool _TryExtractAudioFrame(
    ReadOnlySpan<byte> frame,
    DvProfile profile,
    out byte[] pcmBytes,
    out int sampleCount) {
    pcmBytes = [];
    sampleCount = 0;

    if (!_TryReadAudioHeader(frame, profile, out var header))
      return false;

    var is625 = header.Is625;
    var half = is625 ? 6 : 5;
    var stride = half * _AUDIO_BLOCKS_PER_SEQUENCE;
    var table = is625 ? _SHUFFLE_625 : _SHUFFLE_525;
    var maxSamples = header.Is12Bit ? 24 * stride : 36 * stride;
    var samples = Math.Min(header.SamplesPerFrame, maxSamples);
    if (samples <= 0)
      return false;

    var channels = header.Is12Bit ? Math.Min(header.Channels, 4) : 2;
    var pcm = new byte[samples * channels * 2];
    var sequences = Math.Min(half * 2, frame.Length / _DIF_SEQUENCE_SIZE);

    if (!header.Is12Bit) {
      for (var ds = 0; ds < sequences; ++ds) {
        var seqBase = ds * _DIF_SEQUENCE_SIZE;
        var ch = ds < half ? 0 : 1;
        var localDs = ds < half ? ds : ds - half;

        for (var b = 0; b < _AUDIO_BLOCKS_PER_SEQUENCE; ++b) {
          var blockOffset = seqBase + (6 + 16 * b) * _DIF_BLOCK_SIZE;
          if (blockOffset + _DIF_BLOCK_SIZE > frame.Length)
            continue;

          var baseIdx = table[localDs, b];
          var payload = frame.Slice(blockOffset + _AUDIO_PAYLOAD_OFFSET, _AUDIO_PAYLOAD_SIZE);
          for (var i = 0; i < 36; ++i) {
            var sampleIdx = baseIdx + i * stride;
            if (sampleIdx >= samples)
              break;

            var raw = BinaryPrimitives.ReadUInt16BigEndian(payload.Slice(i * 2, 2));
            var sample = raw == 0x8000 ? (short)0 : unchecked((short)raw);
            BinaryPrimitives.WriteInt16LittleEndian(pcm.AsSpan(sampleIdx * channels * 2 + ch * 2, 2), sample);
          }
        }
      }
    } else {
      // 12-bit nonlinear: 3 bytes encode 2 samples (channel pair within each half).
      for (var ds = 0; ds < sequences; ++ds) {
        var seqBase = ds * _DIF_SEQUENCE_SIZE;
        var chBase = ds < half ? 0 : 2;
        if (chBase >= channels)
          continue;

        var localDs = ds < half ? ds : ds - half;
        for (var b = 0; b < _AUDIO_BLOCKS_PER_SEQUENCE; ++b) {
          var blockOffset = seqBase + (6 + 16 * b) * _DIF_BLOCK_SIZE;
          if (blockOffset + _DIF_BLOCK_SIZE > frame.Length)
            continue;

          var baseIdx = table[localDs, b];
          var payload = frame.Slice(blockOffset + _AUDIO_PAYLOAD_OFFSET, _AUDIO_PAYLOAD_SIZE);
          for (var i = 0; i < 24; ++i) {
            var sampleIdx = baseIdx + i * stride;
            if (sampleIdx >= samples)
              break;

            var b0 = payload[i * 3];
            var b1 = payload[i * 3 + 1];
            var b2 = payload[i * 3 + 2];
            var s0 = Expand12BitSample((b0 << 4) | (b2 >> 4));
            var s1 = Expand12BitSample((b1 << 4) | (b2 & 0x0F));

            var dst = sampleIdx * channels * 2 + chBase * 2;
            BinaryPrimitives.WriteInt16LittleEndian(pcm.AsSpan(dst, 2), s0);
            if (chBase + 1 < channels)
              BinaryPrimitives.WriteInt16LittleEndian(pcm.AsSpan(dst + 2, 2), s1);
          }
        }
      }
    }

    pcmBytes = pcm;
    sampleCount = samples;
    return true;
  }

  private static string? _TryExtractTimecode(ReadOnlySpan<byte> frame, DvProfile profile) {
    // Subcode blocks sit at DIF blocks 1 and 2 of each DIF sequence; each has 6 8-byte SSYBs starting at byte 3.
    var sequences = Math.Min(profile.SequencesPerChannel, frame.Length / _DIF_SEQUENCE_SIZE);
    for (var ds = 0; ds < sequences; ++ds) {
      var seqBase = ds * _DIF_SEQUENCE_SIZE;
      for (var sb = 1; sb <= 2; ++sb) {
        var blockOffset = seqBase + sb * _DIF_BLOCK_SIZE;
        if (blockOffset + _DIF_BLOCK_SIZE > frame.Length)
          continue;

        for (var ssyb = 0; ssyb < 6; ++ssyb) {
          var packOffset = blockOffset + 3 + ssyb * 8 + 3;
          if (frame[packOffset] != 0x13)
            continue;

          var pc1 = frame[packOffset + 1];
          var pc2 = frame[packOffset + 2];
          var pc3 = frame[packOffset + 3];
          var pc4 = frame[packOffset + 4];
          if (pc1 == 0xFF || pc2 == 0xFF || pc3 == 0xFF || pc4 == 0xFF)
            continue;

          var dropFrame = (pc1 & 0x40) != 0;
          var ff = _Bcd(pc1 & 0x3F);
          var ss = _Bcd(pc2 & 0x7F);
          var mm = _Bcd(pc3 & 0x7F);
          var hh = _Bcd(pc4 & 0x3F);
          if (ff < 0 || ss < 0 || mm < 0 || hh < 0 || ss >= 60 || mm >= 60 || hh >= 24)
            continue;

          var sep = dropFrame ? ';' : ':';
          return $"{hh:D2}:{mm:D2}:{ss:D2}{sep}{ff:D2}";
        }
      }
    }

    return null;
  }

  private static string? _TryExtractRecordingDateTime(ReadOnlySpan<byte> frame, DvProfile profile) {
    string? date = null;
    string? time = null;

    var sequences = Math.Min(profile.SequencesPerChannel, frame.Length / _DIF_SEQUENCE_SIZE);
    for (var ds = 0; ds < sequences && (date == null || time == null); ++ds) {
      var seqBase = ds * _DIF_SEQUENCE_SIZE;

      // VAUX blocks sit at DIF blocks 3, 4, 5; each carries 15 5-byte packs starting at byte 3.
      for (var vb = 3; vb <= 5 && (date == null || time == null); ++vb) {
        var blockOffset = seqBase + vb * _DIF_BLOCK_SIZE;
        if (blockOffset + _DIF_BLOCK_SIZE > frame.Length)
          continue;

        for (var p = 0; p < 15; ++p) {
          var packOffset = blockOffset + 3 + p * 5;
          var id = frame[packOffset];
          if (date == null && id is 0x62 or 0x52)
            date = _TryParseDatePack(frame.Slice(packOffset, 5));
          else if (time == null && id is 0x63 or 0x53)
            time = _TryParseTimePack(frame.Slice(packOffset, 5));
        }
      }

      // Also check AAUX packs in audio DIF blocks if VAUX had no rec date/time.
      for (var ab = 0; ab < _AUDIO_BLOCKS_PER_SEQUENCE && (date == null || time == null); ++ab) {
        var packOffset = seqBase + (6 + 16 * ab) * _DIF_BLOCK_SIZE + 3;
        if (packOffset + 5 > frame.Length)
          continue;

        var id = frame[packOffset];
        if (date == null && id is 0x52 or 0x62)
          date = _TryParseDatePack(frame.Slice(packOffset, 5));
        else if (time == null && id is 0x53 or 0x63)
          time = _TryParseTimePack(frame.Slice(packOffset, 5));
      }
    }

    if (date != null && time != null)
      return $"{date} {time}";
    return date ?? time;
  }

  private static string? _TryParseDatePack(ReadOnlySpan<byte> pack) {
    var day = _Bcd(pack[2] & 0x3F);
    var month = _Bcd(pack[3] & 0x1F);
    var year = _Bcd(pack[4]);
    if (day is < 1 or > 31 || month is < 1 or > 12 || year < 0)
      return null;

    var fullYear = year < 75 ? 2000 + year : 1900 + year;
    return $"{fullYear:D4}-{month:D2}-{day:D2}";
  }

  private static string? _TryParseTimePack(ReadOnlySpan<byte> pack) {
    var ss = _Bcd(pack[2] & 0x7F);
    var mm = _Bcd(pack[3] & 0x7F);
    var hh = _Bcd(pack[4] & 0x3F);
    if (ss is < 0 or >= 60 || mm is < 0 or >= 60 || hh is < 0 or >= 24)
      return null;

    return $"{hh:D2}:{mm:D2}:{ss:D2}";
  }

  private static int _Bcd(int value) {
    var hi = (value >> 4) & 0x0F;
    var lo = value & 0x0F;
    if (hi > 9 || lo > 9)
      return -1;
    return hi * 10 + lo;
  }
}
