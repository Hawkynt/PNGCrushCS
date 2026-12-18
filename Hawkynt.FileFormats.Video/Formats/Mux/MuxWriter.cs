using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Mux;

/// <summary>Writes Infogrames MUX movies: native packet copies under their original header, or new movies under a built one.</summary>
/// <remarks>
/// A stream carrying its original header (as the demuxer exposes it) is copied exactly into that
/// header. A stream without one, such as the output of the MUX video encoder, gets the header and
/// frame index of the original Chaos Control movies: one index entry per sync-terminated group
/// with flag bit 1 for a group holding a picture and bit 0 for a group holding anything, a final
/// entry for the EOF chunk, the header padded to whole 2048-byte sectors, the playback timer
/// initializer derived from the video time base, and the buffer sizes those movies declare
/// (raised where a larger movie needs more). Audio, when present, is unsigned 8-bit mono PCM.
/// </remarks>
[VerifiedBy(ConformanceOracle.NaGameTool)]
public sealed class MuxWriter : IVideoContainerWriter<MuxWriter> {

  private const int _SECTOR = 2048;
  private const int _FIXED_HEADER = 32;
  private const int _VIDEO_BUFFER = 394216;
  private const int _LOAD_BUFFER = 500000;
  private const int _SOUND_BUFFERS = 8;

  private readonly MemoryStream _output = new();
  private readonly IReadOnlyList<MediaStreamInfo> _streams;
  private readonly bool _native;
  private long _frame;
  private long _samples;
  private bool _ended;
  private bool _finished;

  // State of a built movie: the groups' offsets and flags, relative to the body.
  private readonly List<(long Offset, uint Flags)> _groups = [];
  private long _groupStart = -1;
  private uint _groupFlags;
  private int _maxAudio;
  private long _maxVideo;
  private bool _audioStarted;

  private MuxWriter(IReadOnlyList<MediaStreamInfo> streams, VideoMetadata metadata) {
    ArgumentNullException.ThrowIfNull(streams);
    ArgumentNullException.ThrowIfNull(metadata);
    if (streams.Count is < 1 or > 2 || streams[0].Index != 0
        || streams[0].Kind != MediaStreamKind.Video || streams[0].Codec != MuxContainer.VideoCodec)
      throw new NotSupportedException("MUX writing requires MUX video packets.");
    if (streams.Count == 2 && (streams[1].Index != 1 || streams[1].Kind != MediaStreamKind.Audio
        || streams[1].Codec != MuxContainer.AudioCodec || streams[1].SampleRate is <= 0 or > ushort.MaxValue
        || streams[1].BitsPerSample != 8 || streams[1].Channels != 1))
      throw new NotSupportedException("MUX audio is unsigned 8-bit mono PCM at a 16-bit sample rate.");

    this._streams = streams;
    this._native = !streams[0].ContainerPrivateData.IsEmpty;
    if (!this._native) {
      if (streams[0].Width is <= 0 or > ushort.MaxValue || streams[0].Height is <= 0 or > ushort.MaxValue)
        throw new NotSupportedException("MUX picture dimensions are 16-bit.");
      _Timer(streams[0]);
      return;
    }

    var header = streams[0].ContainerPrivateData;
    var native = MuxContainer.Streams(MuxContainer.FromSpan(header.Span));
    if (header.Length != native[0].ContainerPrivateData.Length || streams.Count != native.Count
        || streams[0].Width != native[0].Width || streams[0].Height != native[0].Height)
      throw new NotSupportedException("MUX stream geometry and original header must agree.");
    if (streams.Count == 2 && streams[1].SampleRate != native[1].SampleRate)
      throw new NotSupportedException("MUX writing requires the original unsigned mono PCM stream.");
    this._output.Write(header.Span);
  }

  public static string PrimaryExtension => ".mux";
  public static string[] FileExtensions => [".mux"];

  public static MuxWriter Create(IReadOnlyList<MediaStreamInfo> streams, VideoMetadata metadata)
    => new(streams, metadata);

  public void WritePacket(CodedPacket packet) {
    if (this._finished || this._ended)
      throw new InvalidOperationException("MUX writer cannot write past EOF.");
    if ((uint)packet.StreamIndex >= (uint)this._streams.Count)
      throw new NotSupportedException("MUX packet names an undeclared stream.");
    var audio = packet.StreamIndex == 1;
    var data = packet.Data.Span;
    byte type;
    if (audio) {
      if (packet.ContainerPrivateData.Length == 2)
        type = packet.ContainerPrivateData.Span[0];
      else if (packet.ContainerPrivateData.IsEmpty && !this._native)
        type = (byte)(this._audioStarted ? 0x06 : 0x07);
      else
        throw new NotSupportedException("MUX audio needs its original chunk type and subtype.");
      if (type is not (0x06 or 0x07))
        throw new NotSupportedException($"MUX audio chunk 0x{type:X2} is unsupported.");
    } else {
      if (!packet.ContainerPrivateData.IsEmpty || data.Length < 6
          || BinaryPrimitives.ReadUInt32LittleEndian(data[2..]) != data.Length - 6)
        throw new InvalidDataException("MUX video needs a complete native command chunk.");
      type = data[0];
      if (type is not (0x65 or 0x70 or 0x64 or 0x6F or 0x05 or 0x04))
        throw new NotSupportedException($"MUX video chunk 0x{type:X2} is unsupported.");
    }

    if (this._native) {
      var timestamp = audio ? this._samples : this._frame;
      var duration = audio ? data.Length : type == 0x05 ? 1 : 0;
      if (packet.PresentationTimestamp != timestamp || packet.DecodeTimestamp != timestamp || packet.Duration != duration)
        throw new NotSupportedException("MUX exact-layout copy cannot change packet timestamps or durations.");
    } else if (type != 0x04) {
      if (this._groupStart < 0) {
        this._groupStart = this._output.Length;
        this._groupFlags = 0;
      }
      if (type != 0x05)
        this._groupFlags |= 1;
      if (type is 0x64 or 0x6F) {
        this._groupFlags |= 2;
        this._maxVideo = Math.Max(this._maxVideo, data.Length - 6);
      }
      if (audio)
        this._maxAudio = Math.Max(this._maxAudio, data.Length);
    }

    if (audio) {
      Span<byte> header = stackalloc byte[6];
      if (packet.ContainerPrivateData.Length == 2)
        packet.ContainerPrivateData.Span.CopyTo(header);
      else
        header[0] = type;
      BinaryPrimitives.WriteUInt32LittleEndian(header[2..], (uint)data.Length);
      this._output.Write(header);
      this._audioStarted = true;
    } else if (type == 0x04 && !this._native)
      this._EndGroups();
    this._output.Write(data);
    if (audio)
      this._samples += packet.Data.Length;
    else if (type == 0x05) {
      ++this._frame;
      if (!this._native) {
        this._groups.Add((this._groupStart, this._groupFlags));
        this._groupStart = -1;
      }
    } else if (type == 0x04)
      this._ended = true;
  }

  public byte[] Finish() {
    if (this._finished)
      throw new InvalidOperationException("MUX writer has already been finished.");
    if (!this._ended) {
      if (this._native)
        throw new InvalidDataException("MUX packet copy requires the original EOF chunk.");
      this._EndGroups();
      this._output.Write([0x04, 0, 0, 0, 0, 0]);
      this._ended = true;
    }

    this._finished = true;
    var result = this._native ? this._output.ToArray() : this._Build();
    // Reject edits that invalidate the retained frame offsets or chunk layout.
    foreach (var packet in MuxContainer.ReadPackets(MuxContainer.FromBytes(result))) {
      // Walking the entire result validates the index and chunk boundaries.
    }
    return result;
  }

  // Chunks after the last sync have no group of their own; the EOF entry starts at the EOF chunk.
  private void _EndGroups() {
    if (this._groupStart >= 0)
      throw new InvalidDataException("MUX commands after the last frame sync are not part of any frame.");
    this._groups.Add((this._output.Length, 1));
  }

  private byte[] _Build() {
    if (this._groups.Count < 2)
      throw new InvalidDataException("A MUX movie needs at least one frame.");
    var entries = this._groups.Count + 1;
    var headerSize = (_FIXED_HEADER + 4L * entries + _SECTOR - 1) / _SECTOR * _SECTOR;
    if (headerSize > ushort.MaxValue || entries > ushort.MaxValue)
      throw new NotSupportedException("MUX frame index holds at most 15862 frames.");
    var body = this._output.ToArray();
    if (headerSize + body.Length > 0x3FFFFFFF)
      throw new NotSupportedException("MUX frame offsets address at most 1 GiB.");

    var file = new byte[headerSize + body.Length];
    var header = file.AsSpan();
    BinaryPrimitives.WriteUInt32LittleEndian(header, 0xAA07);
    BinaryPrimitives.WriteUInt16LittleEndian(header[4..], (ushort)headerSize);
    BinaryPrimitives.WriteUInt16LittleEndian(header[6..], (ushort)entries);
    BinaryPrimitives.WriteUInt16LittleEndian(header[12..], _Timer(this._streams[0]));
    BinaryPrimitives.WriteUInt16LittleEndian(header[14..], (ushort)(this._streams.Count == 2 ? this._streams[1].SampleRate : 0));
    BinaryPrimitives.WriteUInt32LittleEndian(header[16..], (uint)Math.Max(_VIDEO_BUFFER, this._maxVideo));
    BinaryPrimitives.WriteUInt16LittleEndian(header[20..], (ushort)Math.Min(this._maxAudio, ushort.MaxValue));
    var largest = 0L;
    for (var i = 0; i + 1 < this._groups.Count; ++i)
      largest = Math.Max(largest, this._groups[i + 1].Offset - this._groups[i].Offset);
    BinaryPrimitives.WriteUInt32LittleEndian(header[22..], (uint)Math.Max(_LOAD_BUFFER, largest));
    BinaryPrimitives.WriteUInt16LittleEndian(header[26..], _SOUND_BUFFERS);
    BinaryPrimitives.WriteUInt16LittleEndian(header[28..], (ushort)this._streams[0].Width);
    BinaryPrimitives.WriteUInt16LittleEndian(header[30..], (ushort)this._streams[0].Height);
    for (var i = 0; i < this._groups.Count; ++i)
      BinaryPrimitives.WriteUInt32LittleEndian(header[(_FIXED_HEADER + 4 * i)..], (uint)(headerSize + this._groups[i].Offset) | this._groups[i].Flags << 30);
    BinaryPrimitives.WriteUInt32LittleEndian(header[(_FIXED_HEADER + 4 * this._groups.Count)..], uint.MaxValue);
    body.CopyTo(file, (int)headerSize);
    return file;
  }

  // The playback timer initializer counts ticks of the 1193182/12 Hz timer per frame.
  private static ushort _Timer(MediaStreamInfo stream) {
    var duration = stream.TimeBase.IsKnown && stream.TimeBase.Numerator > 0 && stream.TimeBase.Denominator > 0 ? stream.TimeBase
      : stream.FrameRate.IsKnown && stream.FrameRate.Numerator > 0 && stream.FrameRate.Denominator > 0
        ? new Rational(stream.FrameRate.Denominator, stream.FrameRate.Numerator)
        : new Rational(1, 15);
    var ticks = Math.Round((double)duration.Numerator * MuxContainer.TimerRate / duration.Denominator);
    if (ticks is < 1 or > ushort.MaxValue)
      throw new NotSupportedException("MUX frame duration must be between one timer tick and 0.65 seconds.");
    return (ushort)ticks;
  }
}
