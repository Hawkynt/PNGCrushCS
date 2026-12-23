using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using FileFormat.Codecs;
using FileFormat.Core;

namespace FileFormat.Xmv;

/// <summary>Writes Microsoft Xbox XMV: one WMV2 video stream and at most one Xbox ADPCM or PCM track.</summary>
/// <remarks>
/// Each picture goes into a packet of its own, with the audio handed in after it until the next
/// picture; the first picture's packet states the coding tools taken from the stream's WMV2 extension
/// header.
/// Pictures are padded with zero bytes to whole 32-bit words and stored word-swapped, as XMV keeps
/// them. One audio track at most, because XMV reads a later track stated empty in a packet as the
/// size of the track before it, so two tracks could not each skip a packet independently.
/// </remarks>
[VerifiedBy(ConformanceOracle.FFmpeg)]
public sealed class XmvWriter : IVideoContainerWriter<XmvWriter> {

  private const int _VERSION = 4;
  private const int _MAX_DELTA = 0x7FFF;
  private const int _MAX_WORDS = 0x20000;
  private const int _MAX_FIELD = 0x7FFFFF;

  private sealed class _Slot {
    internal byte[]? Picture;
    internal uint Delta;
    internal readonly MemoryStream Audio = new();
  }

  private readonly MediaStreamInfo _video;
  private readonly MediaStreamInfo? _audio;
  private readonly uint _tools;
  private readonly List<_Slot> _slots = [];
  private _Slot? _pending;
  private long _lastMilliseconds;
  private long _frames;
  private bool _finished;

  private XmvWriter(IReadOnlyList<MediaStreamInfo> streams) {
    ArgumentNullException.ThrowIfNull(streams);
    MediaStreamInfo? video = null, audio = null;
    foreach (var stream in streams) {
      ArgumentNullException.ThrowIfNull(stream);
      switch (stream.Kind) {
        case MediaStreamKind.Video when video == null:
          video = stream;
          break;
        case MediaStreamKind.Audio when audio == null:
          audio = stream;
          break;
        default:
          throw new NotSupportedException($"XMV carries one WMV2 video stream and at most one audio track; stream {stream.Index} is one too many.");
      }
    }

    if (video == null || !video.Codec.EqualsIgnoringCase(XmvContainer.VideoCodec))
      throw new NotSupportedException("XMV needs a Windows Media Video 8 (WMV2) stream.");
    if (video.Width is <= 0 or > 0x10000 || video.Height is <= 0 or > 0x10000)
      throw new NotSupportedException($"XMV cannot state a picture size of {video.Width}x{video.Height}.");
    var extension = Wmv2VideoDecoder.ExtensionOf(video);
    if (extension.Length < 4)
      throw new NotSupportedException("XMV needs the WMV2 stream's four-byte extension header to state its coding tools.");
    this._tools = XmvContainer.FromWmv2Extension(extension);
    if ((this._tools >> 6 & 7) == 0)
      throw new NotSupportedException("The WMV2 extension header states nought slices a picture.");

    if (audio != null) {
      var tag = audio.Codec.Value;
      if (tag is not (XmvContainer.WaveAdpcmXbox or XmvContainer.WavePcm))
        throw new NotSupportedException($"XMV carries Xbox IMA ADPCM (WAVE tag 0x0069) or PCM (0x0001) sound, not {audio.Codec}.");
      if (audio.Channels is <= 0 or >= ushort.MaxValue / XmvContainer.AdpcmBlockAlign || audio.SampleRate <= 0)
        throw new NotSupportedException($"XMV cannot state {audio.Channels} channel(s) at {audio.SampleRate} Hz.");
      if (tag == XmvContainer.WavePcm && audio.BitsPerSample is not (8 or 16))
        throw new NotSupportedException("XMV PCM sound is 8 or 16 bits a sample.");
      if (audio.Index == video.Index)
        throw new NotSupportedException("XMV's video and audio streams need distinct indices.");
    }

    this._video = video;
    this._audio = audio;
  }

  public static string PrimaryExtension => XmvContainer.PrimaryExtension;
  public static string[] FileExtensions => XmvContainer.FileExtensions;

  public static XmvWriter Create(IReadOnlyList<MediaStreamInfo> streams, VideoMetadata metadata) {
    ArgumentNullException.ThrowIfNull(metadata);
    return new(streams);
  }

  public void WritePacket(CodedPacket packet) {
    if (this._finished)
      throw new InvalidOperationException("The XMV writer has already been finished.");

    if (packet.StreamIndex == this._video.Index) {
      if (packet.Data.IsEmpty)
        return;
      var words = (packet.Data.Length + 3) / 4;
      if (words > _MAX_WORDS)
        throw new NotSupportedException($"An XMV picture is at most {_MAX_WORDS * 4} bytes; this one is {packet.Data.Length}.");

      var milliseconds = this._MillisecondsOf(packet);
      var delta = milliseconds - this._lastMilliseconds;
      if (delta is < 0 or > _MAX_DELTA)
        throw new NotSupportedException($"XMV states a picture's time as 0 to {_MAX_DELTA} ms after the one before; this one is {delta} ms.");
      this._lastMilliseconds = milliseconds;
      ++this._frames;

      var picture = new byte[words * 4];
      packet.Data.Span.CopyTo(picture);
      XmvContainer.SwapWords(picture);
      var slot = this._pending is { Picture: null } waiting ? waiting : new _Slot();
      slot.Picture = picture;
      slot.Delta = (uint)delta;
      if (slot != this._pending)
        this._slots.Add(slot);
      this._pending = slot;
      return;
    }

    if (this._audio != null && packet.StreamIndex == this._audio.Index) {
      if (this._pending == null)
        this._slots.Add(this._pending = new());
      this._pending.Audio.Write(packet.Data.Span);
      if (this._pending.Audio.Length > _MAX_FIELD)
        throw new NotSupportedException($"XMV states at most {_MAX_FIELD} bytes of sound a packet.");
      return;
    }

    throw new NotSupportedException($"XMV has no stream {packet.StreamIndex}.");
  }

  /// <summary>The packet's time in milliseconds; a packet without one comes a frame after the last.</summary>
  private long _MillisecondsOf(CodedPacket packet) {
    var timeBase = this._video.TimeBase;
    if (packet.PresentationTimestamp is { } pts && timeBase.IsKnown && timeBase.Denominator > 0)
      return (long)Math.Round((double)pts * timeBase.Numerator * 1000 / timeBase.Denominator, MidpointRounding.AwayFromZero);

    var rate = this._video.FrameRate;
    var step = rate.IsKnown && rate.Numerator > 0 ? (long)Math.Round(1000.0 * rate.Denominator / rate.Numerator) : 40;
    return this._frames == 0 ? 0 : this._lastMilliseconds + step;
  }

  public byte[] Finish() {
    if (this._finished)
      throw new InvalidOperationException("The XMV writer has already been finished.");
    this._finished = true;

    var tracks = this._audio == null ? 0 : 1;
    var packets = new List<byte[]>(this._slots.Count);
    var toolsStated = false;
    foreach (var slot in this._slots) {
      var tools = !toolsStated && slot.Picture != null;
      toolsStated |= tools;
      packets.Add(this._Packet(slot, tools, tracks));
    }

    var headerSize = XmvContainer.MinimumHeaderSize + tracks * XmvContainer.TrackDescriptorSize;
    // The header and the first packet count as one, as the format has it.
    var first = headerSize + (packets.Count > 0 ? packets[0].Length : 0);
    var maximum = first;
    for (var i = 1; i < packets.Count; ++i)
      maximum = Math.Max(maximum, packets[i].Length);
    for (var i = 0; i < packets.Count; ++i)
      BinaryPrimitives.WriteUInt32LittleEndian(packets[i], i + 1 < packets.Count ? (uint)packets[i + 1].Length : 0u);

    var header = new byte[headerSize];
    BinaryPrimitives.WriteUInt32LittleEndian(header, packets.Count > 1 ? (uint)packets[1].Length : 0u);
    BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(4), (uint)first);
    BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(8), (uint)maximum);
    "xobX"u8.CopyTo(header.AsSpan(12));
    BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(16), _VERSION);
    BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(20), (uint)this._video.Width);
    BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(24), (uint)this._video.Height);
    BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(28), (uint)Math.Min(this._lastMilliseconds, uint.MaxValue));
    BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(32), (ushort)tracks);
    if (this._audio is { } audio) {
      var descriptor = header.AsSpan(XmvContainer.MinimumHeaderSize);
      BinaryPrimitives.WriteUInt16LittleEndian(descriptor, (ushort)audio.Codec.Value);
      BinaryPrimitives.WriteUInt16LittleEndian(descriptor[2..], (ushort)audio.Channels);
      BinaryPrimitives.WriteInt32LittleEndian(descriptor[4..], audio.SampleRate);
      var bits = audio.BitsPerSample > 0 ? audio.BitsPerSample : audio.Codec.Value == XmvContainer.WaveAdpcmXbox ? 4 : 16;
      BinaryPrimitives.WriteUInt16LittleEndian(descriptor[8..], (ushort)bits);
    }

    using var output = new MemoryStream();
    output.Write(header);
    foreach (var packet in packets)
      output.Write(packet);
    return output.ToArray();
  }

  private byte[] _Packet(_Slot slot, bool tools, int tracks) {
    var video = slot.Picture == null ? 0 : (tools ? 4 : 0) + 4 + slot.Picture.Length;
    var audio = (int)slot.Audio.Length;
    // A packet's stated video size counts four bytes more for each audio track than it holds.
    var stated = video + 4 * tracks;
    if (stated > _MAX_FIELD)
      throw new NotSupportedException($"An XMV packet states at most {_MAX_FIELD} bytes of video.");

    var headerSize = 12 + 4 * tracks;
    var packet = new byte[headerSize + video + audio];
    var frames = slot.Picture == null ? 0u : 1u;
    BinaryPrimitives.WriteUInt32LittleEndian(packet.AsSpan(4), (uint)stated | frames << 23 | (tools ? 0x80000000u : 0));
    if (tracks > 0)
      BinaryPrimitives.WriteUInt32LittleEndian(packet.AsSpan(12), (uint)audio);

    var at = headerSize;
    if (tools) {
      BinaryPrimitives.WriteUInt32LittleEndian(packet.AsSpan(at), this._tools);
      at += 4;
    }

    if (slot.Picture != null) {
      BinaryPrimitives.WriteUInt32LittleEndian(packet.AsSpan(at), (uint)(slot.Picture.Length / 4 - 1) | slot.Delta << 17);
      slot.Picture.CopyTo(packet, at + 4);
      at += 4 + slot.Picture.Length;
    }

    slot.Audio.GetBuffer().AsSpan(0, audio).CopyTo(packet.AsSpan(at));
    return packet;
  }
}
