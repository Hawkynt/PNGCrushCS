using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;
using Hawkynt.FileFormats.Video;

namespace FileFormat.Hls;

/// <summary>
/// HLS packed audio (RFC 8216 §3.4): an audio elementary stream — ADTS AAC, MPEG audio, AC-3 or
/// E-AC-3 — with no container round it, each segment opened by an ID3 tag stating the timestamp of
/// its first frame.
/// </summary>
/// <remarks>
/// The timestamp is the 33-bit, 90 kHz value of an ID3v2 <c>PRIV</c> frame owned by
/// <c>com.apple.streaming.transportStreamTimestamp</c> (RFC 8216 §3.4), the same clock an MPEG-TS
/// segment's PES timestamps count in; frames after it advance by their own durations. Frame lengths
/// come from each frame's own header: ADTS states it, MPEG audio derives it from bit rate, sample
/// rate and padding (ISO/IEC 11172-3 §2.4.3.1), AC-3 from its frame size code table (ATSC A/52
/// Table 5.18) and E-AC-3 states it as <c>frmsiz</c>. A second ID3 tag — the next segment's — resets
/// the clock to the time it states.
/// </remarks>
internal static class HlsPackedAudio {

  private const string _TIMESTAMP_OWNER = "com.apple.streaming.transportStreamTimestamp";

  private enum Kind { None, Adts, MpegAudio, Ac3, EAc3 }

  /// <summary>Whether the bytes start like packed audio: an ID3 tag, or an audio frame sync.</summary>
  internal static bool Matches(ReadOnlySpan<byte> data) {
    if (data.Length >= 10 && data[0] == 'I' && data[1] == 'D' && data[2] == '3')
      return true;

    return _KindAt(data, 0) != Kind.None;
  }

  /// <summary>Opens a concatenation of packed audio segments.</summary>
  internal static SegmentMedia Open(byte[] data) {
    var kind = Kind.None;
    var sampleRate = 0;
    var channels = 0;
    foreach (var frame in _Frames(data)) {
      kind = frame.Kind;
      sampleRate = frame.SampleRate;
      channels = frame.Channels;
      break;
    }

    if (kind == Kind.None)
      throw new InvalidDataException("The packed audio segments hold no ADTS, MPEG audio, AC-3 or E-AC-3 frame.");

    var (codec, streamType) = kind switch {
      Kind.Adts => (CodecTag.FromCharacters("mp4a"), 0x0Fu),
      Kind.MpegAudio => (new CodecTag(0x03), 0x03u),
      Kind.Ac3 => (CodecTag.FromCharacters("ac-3"), 0x81u),
      _ => (CodecTag.FromCharacters("ec-3"), 0x87u),
    };

    MediaStreamInfo[] streams = [new() {
      Index = 0,
      Kind = MediaStreamKind.Audio,
      Codec = codec,
      Handler = new(streamType),
      TimeBase = new(1, 90_000),
      SampleRate = sampleRate,
      Channels = channels,
    }];

    return new(streams, () => _Packets(data));
  }

  private readonly record struct Frame(Kind Kind, int Offset, int Length, int SampleRate, int Channels, int Samples, long? Timestamp);

  private static IEnumerable<CodedPacket> _Packets(byte[] data) {
    var memory = new ReadOnlyMemory<byte>(data);
    long? clock = null;
    var remainder = 0L;
    foreach (var frame in _Frames(data)) {
      if (frame.Timestamp is { } stated) {
        clock = stated;
        remainder = 0;
      }

      var duration = frame.SampleRate > 0 ? (frame.Samples * 90_000L + remainder) / frame.SampleRate : 0;
      if (frame.SampleRate > 0)
        remainder = (frame.Samples * 90_000L + remainder) % frame.SampleRate;

      yield return new(0, memory.Slice(frame.Offset, frame.Length), clock, clock, duration, IsKeyFrame: true);
      if (clock != null)
        clock += duration;
    }
  }

  private static IEnumerable<Frame> _Frames(byte[] data) {
    var at = 0;
    long? pendingTimestamp = null;
    while (at < data.Length) {
      if (at + 10 <= data.Length && data[at] == 'I' && data[at + 1] == 'D' && data[at + 2] == '3') {
        var size = (data[at + 6] & 0x7F) << 21 | (data[at + 7] & 0x7F) << 14 | (data[at + 8] & 0x7F) << 7 | data[at + 9] & 0x7F;
        var footer = (data[at + 5] & 0x10) != 0 ? 10 : 0;
        var end = at + 10 + size + footer;
        if (end > data.Length)
          throw new InvalidDataException($"The ID3 tag at offset {at} runs past the end of the packed audio.");

        pendingTimestamp = _Timestamp(data.AsSpan(at + 10, size)) ?? pendingTimestamp;
        at = end;
        continue;
      }

      var kind = _KindAt(data, at);
      if (kind == Kind.None) {
        // Not a frame sync: a byte of junk between frames. Resynchronise rather than give up, as a
        // raw audio demuxer does.
        ++at;
        continue;
      }

      var (length, sampleRate, channels, samples) = _Header(kind, data.AsSpan(at));
      if (length <= 0 || at + length > data.Length) {
        ++at;
        continue;
      }

      yield return new(kind, at, length, sampleRate, channels, samples, pendingTimestamp);
      pendingTimestamp = null;
      at += length;
    }
  }

  /// <summary>The <c>PRIV</c> transport stream timestamp in an ID3v2.3/2.4 tag body, if it has one.</summary>
  private static long? _Timestamp(ReadOnlySpan<byte> tag) {
    var at = 0;
    while (at + 10 <= tag.Length) {
      var id = tag.Slice(at, 4);
      if (id[0] == 0)
        break;

      var size = (int)BinaryPrimitives.ReadUInt32BigEndian(tag[(at + 4)..]);
      if (size < 0 || at + 10 + size > tag.Length)
        break;

      var body = tag.Slice(at + 10, size);
      if (id.SequenceEqual("PRIV"u8)) {
        var zero = body.IndexOf((byte)0);
        if (zero > 0 && System.Text.Encoding.Latin1.GetString(body[..zero]) == _TIMESTAMP_OWNER && body.Length >= zero + 9)
          return (long)(BinaryPrimitives.ReadUInt64BigEndian(body[(zero + 1)..]) & 0x1_FFFF_FFFFUL);
      }

      at += 10 + size;
    }

    return null;
  }

  private static Kind _KindAt(ReadOnlySpan<byte> data, int at) {
    if (at + 7 > data.Length)
      return Kind.None;

    var b0 = data[at];
    var b1 = data[at + 1];
    if (b0 == 0x0B && b1 == 0x77) {
      var bsid = data[at + 5] >> 3;
      return bsid <= 10 ? Kind.Ac3 : bsid <= 16 ? Kind.EAc3 : Kind.None;
    }

    if (b0 != 0xFF || (b1 & 0xE0) != 0xE0)
      return Kind.None;

    var layer = (b1 >> 1) & 3;
    if (layer == 0)
      return (b1 & 0xF0) == 0xF0 && ((data[at + 2] >> 2) & 0xF) < 13 ? Kind.Adts : Kind.None;

    var bitrateIndex = data[at + 2] >> 4;
    var rateIndex = (data[at + 2] >> 2) & 3;
    return bitrateIndex is > 0 and < 15 && rateIndex != 3 ? Kind.MpegAudio : Kind.None;
  }

  private static readonly int[] _AdtsRates = [96000, 88200, 64000, 48000, 44100, 32000, 24000, 22050, 16000, 12000, 11025, 8000, 7350];

  // ISO/IEC 11172-3 and 13818-3 bit rate tables, kbit/s: [version 1 | version 2/2.5][layer 1..3][index].
  private static readonly int[,,] _MpegBitrates = {
    {
      { 0, 32, 64, 96, 128, 160, 192, 224, 256, 288, 320, 352, 384, 416, 448 },
      { 0, 32, 48, 56, 64, 80, 96, 112, 128, 160, 192, 224, 256, 320, 384 },
      { 0, 32, 40, 48, 56, 64, 80, 96, 112, 128, 160, 192, 224, 256, 320 },
    },
    {
      { 0, 32, 48, 56, 64, 80, 96, 112, 128, 144, 160, 176, 192, 224, 256 },
      { 0, 8, 16, 24, 32, 40, 48, 56, 64, 80, 96, 112, 128, 144, 160 },
      { 0, 8, 16, 24, 32, 40, 48, 56, 64, 80, 96, 112, 128, 144, 160 },
    },
  };

  private static readonly int[] _MpegRates = [44100, 48000, 32000];

  // ATSC A/52 Table 5.18: 16-bit words per frame for frmsizecod / 2 at 48, 44.1 and 32 kHz.
  private static readonly int[,] _Ac3Words = {
    { 64, 69, 96 }, { 80, 87, 120 }, { 96, 104, 144 }, { 112, 121, 168 }, { 128, 139, 192 }, { 160, 174, 240 },
    { 192, 208, 288 }, { 224, 243, 336 }, { 256, 278, 384 }, { 320, 348, 480 }, { 384, 417, 576 }, { 448, 487, 672 },
    { 512, 557, 768 }, { 640, 696, 960 }, { 768, 835, 1152 }, { 896, 975, 1344 }, { 1024, 1114, 1536 }, { 1152, 1253, 1728 },
    { 1280, 1393, 1920 },
  };

  private static readonly int[] _Ac3Rates = [48000, 44100, 32000];
  private static readonly int[] _Ac3Channels = [2, 1, 2, 3, 3, 4, 4, 5];

  private static (int Length, int SampleRate, int Channels, int Samples) _Header(Kind kind, ReadOnlySpan<byte> h) {
    switch (kind) {
      case Kind.Adts: {
        var rate = _AdtsRates[(h[2] >> 2) & 0xF];
        var channels = (h[2] & 1) << 2 | h[3] >> 6;
        var length = (h[3] & 3) << 11 | h[4] << 3 | h[5] >> 5;
        var blocks = (h[6] & 3) + 1;
        return (length, rate, channels, 1024 * blocks);
      }
      case Kind.MpegAudio: {
        var versionBits = (h[1] >> 3) & 3; // 3 = MPEG-1, 2 = MPEG-2, 0 = MPEG-2.5
        var layer = 4 - ((h[1] >> 1) & 3);
        var bitrate = _MpegBitrates[versionBits == 3 ? 0 : 1, layer - 1, h[2] >> 4] * 1000;
        var rate = _MpegRates[(h[2] >> 2) & 3] >> (versionBits == 3 ? 0 : versionBits == 2 ? 1 : 2);
        var padding = (h[2] >> 1) & 1;
        var channels = (h[3] >> 6) == 3 ? 1 : 2;
        if (layer == 1)
          return ((12 * bitrate / rate + padding) * 4, rate, channels, 384);

        var samples = layer == 3 && versionBits != 3 ? 576 : 1152;
        return (samples / 8 * bitrate / rate + padding, rate, channels, samples);
      }
      case Kind.Ac3: {
        var rateCode = h[4] >> 6;
        var sizeCode = h[4] & 0x3F;
        if (rateCode == 3 || sizeCode >= 38)
          return (0, 0, 0, 0);

        var words = _Ac3Words[sizeCode >> 1, rateCode];
        if (rateCode == 1 && (sizeCode & 1) != 0)
          ++words;
        var acmod = h[6] >> 5;
        return (words * 2, _Ac3Rates[rateCode], _Ac3Channels[acmod], 1536);
      }
      default: {
        var words = ((h[2] & 7) << 8 | h[3]) + 1;
        var rateCode = h[4] >> 6;
        var blocks = rateCode == 3 ? 6 : ((h[4] >> 4) & 3) switch { 0 => 1, 1 => 2, 2 => 3, _ => 6 };
        var rate = rateCode == 3 ? _Ac3Rates[(h[4] >> 4) & 3] / 2 : _Ac3Rates[rateCode];
        var acmod = (h[4] >> 1) & 7;
        return (words * 2, rate, _Ac3Channels[acmod], 256 * blocks);
      }
    }
  }
}
