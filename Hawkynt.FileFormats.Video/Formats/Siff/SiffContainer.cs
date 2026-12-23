using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FileFormat.Core;

namespace FileFormat.Siff;

/// <summary>Beam Software SIFF video and sound, with mixed-endian chunk framing.</summary>
/// <remarks>VBV1 packet layout follows FFmpeg's siff demuxer. See FORMAT.md and the adjacent notice.</remarks>
[FormatMimeType("video/x-siff", "audio/x-siff")]
public sealed class SiffContainer : IVideoContainerReader<SiffContainer> {
  private enum _Variant { Vb, Sound, Fcp }

  private readonly ReadOnlyMemory<byte> _data;
  private readonly _Variant _variant;
  private readonly ReadOnlyMemory<byte> _header;
  private readonly int _bodyStart;
  private readonly long _bodyEnd;
  private readonly int _frames;
  private readonly int _version;
  private readonly int _audioRate;
  private readonly int _audioBits;
  private readonly int _channels;
  private readonly IReadOnlyList<MediaStreamInfo> _streams;

  private SiffContainer(ReadOnlyMemory<byte> data, _Variant variant, int headerSize) {
    this._data = data;
    this._variant = variant;
    this._header = data.Slice(20, headerSize);
    this._bodyStart = 28 + headerSize;
    this._bodyEnd = this._bodyStart + (long)_Be32(data.Span, this._bodyStart - 4);
    var h = this._header.Span;
    var streams = new List<MediaStreamInfo>();
    if (variant != _Variant.Sound) {
      var version = variant == _Variant.Fcp ? 1 : _Le16(h, 0);
      this._version = version;
      if (version is not (1 or 2))
        throw new NotSupportedException($"SIFF VBHD version {version} is unsupported.");
      var width = _Le16(h, 2);
      var height = _Le16(h, 4);
      this._frames = _Le16(h, variant == _Variant.Fcp ? 6 : 10);
      if (width == 0 || height == 0 || this._frames == 0)
        throw new InvalidDataException("SIFF video dimensions and frame count must be positive.");
      streams.Add(new() {
        Index = 0, Kind = MediaStreamKind.Video,
        Codec = CodecTag.FromCharacters(variant == _Variant.Fcp ? "FCPK" : "VBV1"),
        Width = width, Height = height, BitsPerPixel = version * 8,
        DeclaredFrameCount = this._frames,
        TimeBase = variant == _Variant.Fcp || version == 2 ? new(1, 1000) : new(1, 12),
        FrameRate = variant == _Variant.Fcp || version == 2 ? Rational.Unknown : new(12, 1),
        CodecPrivateData = variant == _Variant.Fcp ? this._header[..2] : default,
        ContainerPrivateData = this._header,
      });
    }
    if (variant == _Variant.Vb) {
      this._audioRate = _Le16(h, 14);
      this._audioBits = h[12];
      this._channels = (h[13] & 1) + 1;
    } else if (variant == _Variant.Sound) {
      this._audioRate = _Le16(h, 4);
      this._audioBits = h[6];
      this._channels = (h[7] & 1) + 1;
      if (this._audioRate == 0 || this._audioBits == 0)
        throw new InvalidDataException("SIFF SHDR sample rate or depth is zero.");
    }
    if (variant == _Variant.Fcp) {
      this._audioRate = 22050; // NihAV's observed playback convention, not a header field.
      this._audioBits = 8;
      this._channels = 1;
    }
    if (this._audioRate > 0 && this._audioBits > 0) {
      if (this._audioBits is not (8 or 12 or 16))
        throw new NotSupportedException($"SIFF PCM depth {this._audioBits} is unsupported.");
      streams.Add(new() {
        Index = streams.Count, Kind = MediaStreamKind.Audio,
        Codec = CodecTag.FromCharacters(this._audioBits switch { 8 => "U8  ", 12 => "S12L", _ => "S16L" }),
        CodecId = this._audioBits switch { 8 => "pcm_u8", 12 => "siff_pcm_12", _ => "pcm_s16le" },
        SampleRate = this._audioRate, Channels = this._channels, BitsPerSample = this._audioBits,
        TimeBase = new(1, this._audioRate),
        ContainerPrivateData = variant == _Variant.Sound ? this._header : default,
      });
    }
    this._streams = streams.AsReadOnly();
  }

  public static string PrimaryExtension => ".vb";
  public static string[] FileExtensions => [".vb", ".son", ".fcp", ".vbc"];

  public static bool? MatchesSignature(ReadOnlySpan<byte> header)
    => header.Length >= 16 && header.StartsWith("SIFF"u8)
      && (header[8..16].SequenceEqual("VBV1VBHD"u8) || header[8..16].SequenceEqual("SOUNSHDR"u8)
        || header[8..16].SequenceEqual("FCPKFCHD"u8)) ? true : null;

  public static SiffContainer FromSpan(ReadOnlySpan<byte> data) => FromBytes(data.ToArray());

  public static SiffContainer FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    if (MatchesSignature(data) != true)
      throw new InvalidDataException("Not a SIFF VBV1, SOUN or FCPK file.");
    var variant = data.AsSpan(8, 4).SequenceEqual("VBV1"u8) ? _Variant.Vb
      : data.AsSpan(8, 4).SequenceEqual("SOUN"u8) ? _Variant.Sound : _Variant.Fcp;
    var minimum = variant switch { _Variant.Vb => 32, _Variant.Sound => 8, _ => 16 };
    if (data.Length < 28)
      throw new InvalidDataException("SIFF header is truncated.");
    var declaredSize = _Be32(data, 16);
    if (declaredSize < minimum || declaredSize > data.Length - 28)
      throw new InvalidDataException("SIFF header size is invalid.");
    var headerSize = (int)declaredSize;
    if (!data.AsSpan(20 + headerSize, 4).SequenceEqual("BODY"u8))
      throw new InvalidDataException("SIFF header length or BODY signature is invalid.");
    return new(data, variant, headerSize);
  }

  public static SiffContainer FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    return FromBytes(File.ReadAllBytes(file.FullName));
  }

  public static IReadOnlyList<MediaStreamInfo> Streams(SiffContainer container) => container._streams;

  public static VideoMetadata Metadata(SiffContainer container)
    => new() { Streams = container._streams.Select(s => new MediaStreamMetadata(s.Index, s.Kind, s.Codec)).ToArray() };

  public static IEnumerable<CodedPacket> ReadPackets(SiffContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    return container._variant switch {
      _Variant.Sound => container._ReadSound(),
      _Variant.Fcp => container._ReadFcp(),
      _ => container._ReadVb(),
    };
  }

  public static IEnumerable<CodedPacket> ReadPackets(SiffContainer container, int streamIndex)
    => ReadPackets(container).Where(p => p.StreamIndex == streamIndex);

  private IEnumerable<CodedPacket> _ReadVb() {
    var at = this._bodyStart;
    long samples = 0;
    long pts = 0;
    for (var frame = 0; frame < this._frames; ++frame) {
      this._Require(at, 6);
      var length = _Le32(this._data.Span, at);
      if (length < 6)
        throw new InvalidDataException("SIFF VB block length is smaller than its header.");
      this._Require(at, length);
      var end = at + (int)length;
      var flags = _Le16(this._data.Span, at + 4);
      var prefixLength = (flags & 1) != 0 ? 6 : 2;
      if (end - at - 4 < prefixLength)
        throw new InvalidDataException("SIFF VB motion vector is truncated.");
      var prefixAt = at + 4;
      at = prefixAt + prefixLength;
      CodedPacket? audioPacket = null;
      if ((flags & 4) != 0) {
        if (this._streams.Count != 2 || end - at < 4)
          throw new InvalidDataException("SIFF VB audio has no header or stream.");
        var audioLength = _Le32(this._data.Span, at);
        if (audioLength < 4 || audioLength > end - at)
          throw new InvalidDataException("SIFF VB audio runs outside its frame.");
        var payload = this._data.Slice(at + 4, (int)audioLength - 4);
        var duration = this._SampleCount(payload.Length);
        audioPacket = new(1, payload, samples, samples, duration, true);
        samples += duration;
        at += (int)audioLength;
      }
      ReadOnlyMemory<byte> video;
      if ((flags & 4) == 0)
        video = this._data.Slice(prefixAt, end - prefixAt);
      else {
        var joined = new byte[prefixLength + end - at];
        this._data.Span.Slice(prefixAt, prefixLength).CopyTo(joined);
        this._data.Span.Slice(at, end - at).CopyTo(joined.AsSpan(prefixLength));
        video = joined;
      }
      var durationTicks = VbDuration(video.Span, prefixLength, flags, this._version);
      if (audioPacket is { } audio)
        yield return audio;
      yield return new(0, video, pts, pts, durationTicks, frame == 0);
      pts += durationTicks;
      at = end;
    }
  }

  private IEnumerable<CodedPacket> _ReadSound() {
    var at = this._bodyStart;
    long samples = 0;
    var sampleBits = this._audioBits * this._channels;
    var framesPerGroup = sampleBits % 8 == 0 ? 1 : 2;
    var group = sampleBits * framesPerGroup / 8;
    var packetSize = Math.Max(1, this._audioRate / framesPerGroup) * group;
    while (at < this._bodyEnd) {
      var count = (int)Math.Min(packetSize, this._bodyEnd - at);
      this._Require(at, count);
      var duration = this._SampleCount(count);
      yield return new(0, this._data.Slice(at, count), samples, samples, duration, true);
      samples += duration;
      at += count;
    }
  }

  private IEnumerable<CodedPacket> _ReadFcp() {
    var at = this._bodyStart;
    long pts = 0, samples = 0;
    for (var frame = 0; frame < this._frames; ++frame) {
      this._Require(at, 2);
      var length = _Le16(this._data.Span, at);
      if (length < 9)
        throw new InvalidDataException("SIFF FCP frame length is smaller than its header and control byte.");
      this._Require(at, length);
      var packet = this._data.Slice(at + 2, length - 2);
      var (audioOffset, audioLength, duration) = FcpFields(packet.Span, (_Le16(this._header.Span, 0) & 0x2000) != 0);
      // Native video packets retain the audio bytes, like the reference packet layout.
      yield return new(0, packet, pts, pts, duration, frame == 0);
      if (audioLength != 0) {
        yield return new(1, packet.Slice(audioOffset, audioLength), samples, samples, audioLength, true);
        samples += audioLength;
      }
      pts += duration;
      at += length;
    }
  }

  internal static (int AudioOffset, int AudioLength, int Duration) FcpFields(ReadOnlySpan<byte> packet, bool motionPresent) {
    if (packet.Length < 6)
      throw new InvalidDataException("SIFF FCP header is truncated.");

    var audio = _Le16(packet, 0);
    var duration = _Le16(packet, 2);
    var colors = _Le16(packet, 4);
    var at = 6;
    if (colors != 0) {
      if (packet.Length < 8 || colors > 256 || _Le16(packet, 6) + colors > 256)
        throw new InvalidDataException("SIFF FCP palette is invalid.");
      at += 2 + 3 * colors;
    }
    var motion = motionPresent ? 4 : 0;
    if (at + audio + motion >= packet.Length)
      throw new InvalidDataException("SIFF FCP fields run outside the frame.");
    return (at, audio, duration == 0 ? 100 : duration);
  }

  internal static int VbDuration(ReadOnlySpan<byte> packet, int at, int flags, int version) {
    for (var mask = 8; mask <= 16; mask <<= 1) {
      if ((flags & mask) == 0)
        continue;
      if (packet.Length - at < 4)
        throw new InvalidDataException("SIFF VB subchunk header is truncated.");
      var length = _Le32(packet, at);
      if (length < 4 || length > packet.Length - at)
        throw new InvalidDataException("SIFF VB subchunk runs outside the frame.");
      at += (int)length;
    }
    var duration = 0;
    if ((flags & 32) != 0) {
      if (packet.Length - at < 2)
        throw new InvalidDataException("SIFF VB duration is truncated.");
      duration = _Le16(packet, at);
    }
    return version == 1 ? 1 : duration == 0 ? 80 : duration;
  }

  private long _SampleCount(int bytes) => PcmSampleCount(bytes, this._audioBits, this._channels);

  internal static long PcmSampleCount(int bytes, int depth, int channels) {
    var bits = (long)bytes * 8;
    var sampleBits = depth * channels;
    if (bits % sampleBits != 0)
      throw new InvalidDataException("SIFF PCM packet ends inside a sample group.");
    return bits / sampleBits;
  }

  private void _Require(int at, long length) {
    if (at < this._bodyStart || length < 0 || at + length > this._bodyEnd || at + length > this._data.Length)
      throw new InvalidDataException($"SIFF BODY is truncated at byte {at}.");
  }

  private static ushort _Le16(ReadOnlySpan<byte> data, int at) => BinaryPrimitives.ReadUInt16LittleEndian(data[at..]);
  private static uint _Le32(ReadOnlySpan<byte> data, int at) => BinaryPrimitives.ReadUInt32LittleEndian(data[at..]);
  private static uint _Be32(ReadOnlySpan<byte> data, int at) => BinaryPrimitives.ReadUInt32BigEndian(data[at..]);
}
