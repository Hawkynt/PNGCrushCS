using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Text;
using FileFormat.Core;
using Hawkynt.FileFormats.Video;

namespace FileFormat.R3d;

/// <summary>Writes one-part R3D clips: RED1 from any REDCODE stream, RED2 as a packet-copy remux.</summary>
/// <remarks>
/// A RED1 clip is the header atom, the REDV/REDA atoms in packet order, the RDVO/RDVS/RDAO/RDAS
/// offset and size tables and a 56-byte REOB footer, which is what FFmpeg's demuxer (the layout's
/// LGPL reference) seeks to and the camera files on samples.ffmpeg.org end with. A stream read from
/// an R3D file carries its header atom, and each packet its atom prefix, so a remux reproduces them;
/// a new stream gets a header built from its description.
/// <para/>
/// RED2 is written only from a RED2 source: its header, frame headers and per-frame metadata carry
/// camera fields whose meaning is not public, so they are copied, never synthesised. The writer pads
/// every atom to the 4 KiB block, writes a frame index (RII) of block and size per frame and a REOB
/// footer in the part's last block, as telemetry-parser documents and the camera file shows.
/// </remarks>
[VerifiedBy(ConformanceOracle.FFmpeg)]
public sealed class R3dWriter : IVideoContainerWriter<R3dWriter> {

  private const int _RED1_HEADER = 316;
  private const int _RED1_VIDEO_PREFIX = 12;
  private const int _RED1_AUDIO_PREFIX = 24;

  /// <summary>RED1 index tables are written in 512-byte units, as the camera writes them.</summary>
  private const int _RED1_TABLE_UNIT = 512;

  private readonly MediaStreamInfo _video;
  private readonly MediaStreamInfo? _audio;
  private readonly byte[] _header;
  private readonly int _generation;
  private readonly List<CodedPacket> _packets = [];
  private bool _finished;

  private R3dWriter(IReadOnlyList<MediaStreamInfo> streams, VideoMetadata metadata) {
    ArgumentNullException.ThrowIfNull(streams);
    ArgumentNullException.ThrowIfNull(metadata);
    if (streams.Count is < 1 or > 2 || streams[0].Index != 0 || streams[0].Kind != MediaStreamKind.Video
        || !streams[0].Codec.Equals(CodecTag.FromCharacters("REDV")))
      throw new NotSupportedException("R3D carries one REDCODE (REDV) video stream at index zero and at most one audio stream.");
    this._video = streams[0];
    var original = this._video.ContainerPrivateData.Span;
    this._generation = original.Length >= 8 && original.Slice(4, 4).SequenceEqual("RED2"u8) ? 2 : 1;

    if (streams.Count == 2) {
      var audio = streams[1];
      if (this._generation == 2)
        throw new NotSupportedException("R3D RED2 audio is not written: its atom layout is not established.");
      if (audio.Index != 1 || audio.Kind != MediaStreamKind.Audio
          || !string.Equals(audio.CodecId, "pcm_s32be", StringComparison.OrdinalIgnoreCase)
          || audio.Channels is <= 0 or > byte.MaxValue || audio.SampleRate <= 0)
        throw new NotSupportedException("R3D RED1 audio must be big-endian signed 32-bit PCM with 1 to 255 channels.");
      this._audio = audio;
    }

    this._header = this._generation == 2 ? _Red2Header(this._video) : _Red1Header(this._video, this._audio);
  }

  public static string PrimaryExtension => R3dContainer.PrimaryExtension;
  public static string[] FileExtensions => [".r3d"];

  public static R3dWriter Create(IReadOnlyList<MediaStreamInfo> streams, VideoMetadata metadata) => new(streams, metadata);

  public void WritePacket(CodedPacket packet) {
    if (this._finished)
      throw new InvalidOperationException("R3D writer has already been finished.");
    if (packet.StreamIndex != 0 && (packet.StreamIndex != 1 || this._audio == null))
      throw new ArgumentOutOfRangeException(nameof(packet), packet.StreamIndex, "Packet names no declared R3D stream.");
    if (packet.Data.IsEmpty)
      throw new InvalidDataException("R3D atoms cannot carry an empty packet.");
    this._packets.Add(packet);
  }

  public byte[] Finish() {
    if (this._finished)
      throw new InvalidOperationException("R3D writer has already been finished.");
    this._finished = true;
    return this._generation == 2 ? this._FinishRed2() : this._FinishRed1();
  }

  // ============================================================================================
  // RED1
  // ============================================================================================

  private static byte[] _Red1Header(MediaStreamInfo video, MediaStreamInfo? audio) {
    var original = video.ContainerPrivateData.Span;
    if (!original.IsEmpty) {
      if (original.Length < 8 + _RED1_HEADER || BinaryPrimitives.ReadUInt32BigEndian(original) != original.Length
          || !original.Slice(4, 4).SequenceEqual("RED1"u8))
        throw new NotSupportedException("The stream's container data is not an R3D RED1 header atom.");
      var copy = original.ToArray();
      var body = copy.AsSpan(8);
      if (BinaryPrimitives.ReadUInt32BigEndian(body[44..]) != video.Width
          || BinaryPrimitives.ReadUInt32BigEndian(body[48..]) != video.Height
          || video.TimeBase != new Rational(1, (int)BinaryPrimitives.ReadUInt32BigEndian(body[4..])))
        throw new NotSupportedException("R3D packet-copy remux requires the source clip's geometry and clock.");
      body[58] = (byte)(audio?.Channels ?? 0);
      return copy;
    }

    if (video.Width <= 0 || video.Height <= 0 || video.TimeBase.Numerator != 1 || video.TimeBase.Denominator <= 0)
      throw new NotSupportedException("A new R3D stream needs its picture size and a 1/N clock.");
    var header = new byte[8 + _RED1_HEADER];
    BinaryPrimitives.WriteUInt32BigEndian(header, (uint)header.Length);
    "RED1"u8.CopyTo(header.AsSpan(4));
    var fields = header.AsSpan(8);
    // Version 3.3 and the "R1" word are what the RED ONE camera files carry; FFmpeg reads past them.
    fields[0] = 3;
    fields[1] = 3;
    "R1"u8.CopyTo(fields[2..]);
    BinaryPrimitives.WriteUInt32BigEndian(fields[4..], (uint)video.TimeBase.Denominator);
    BinaryPrimitives.WriteUInt32BigEndian(fields[8..], 1);
    BinaryPrimitives.WriteUInt32BigEndian(fields[44..], (uint)video.Width);
    BinaryPrimitives.WriteUInt32BigEndian(fields[48..], (uint)video.Height);
    if (video.FrameRate.IsKnown && video.FrameRate.Numerator is > 0 and <= ushort.MaxValue
        && video.FrameRate.Denominator is > 0 and <= ushort.MaxValue) {
      BinaryPrimitives.WriteUInt16BigEndian(fields[54..], (ushort)video.FrameRate.Numerator);
      BinaryPrimitives.WriteUInt16BigEndian(fields[56..], (ushort)video.FrameRate.Denominator);
    }
    fields[58] = (byte)(audio?.Channels ?? 0);
    var name = Encoding.UTF8.GetBytes(video.Name ?? string.Empty);
    name.AsSpan(0, Math.Min(name.Length, 256)).CopyTo(fields[59..]);
    return header;
  }

  private byte[] _FinishRed1() {
    using var output = new MemoryStream();
    output.Write(this._header);
    var videoOffsets = new List<uint>();
    var videoSizes = new List<uint>();
    var audioOffsets = new List<uint>();
    var audioSizes = new List<uint>();
    foreach (var packet in this._packets) {
      var at = _Offset(output);
      var atom = packet.StreamIndex == 0 ? this._Red1Video(packet, videoOffsets.Count) : this._Red1Audio(packet, audioOffsets.Count);
      output.Write(atom);
      (packet.StreamIndex == 0 ? videoOffsets : audioOffsets).Add(at);
      (packet.StreamIndex == 0 ? videoSizes : audioSizes).Add((uint)atom.Length);
    }
    if (videoOffsets.Count == 0)
      throw new InvalidDataException("An R3D clip needs at least one video frame.");

    var tables = new uint[4];
    var lists = new[] { videoOffsets, videoSizes, audioOffsets, audioSizes };
    var tags = new[] { "RDVO", "RDVS", "RDAO", "RDAS" };
    for (var i = 0; i < 4; ++i) {
      tables[i] = _Offset(output);
      _WriteTable(output, tags[i], lists[i]);
    }

    var largest = 0u;
    foreach (var size in videoSizes)
      largest = Math.Max(largest, size);
    var footer = new byte[56];
    BinaryPrimitives.WriteUInt32BigEndian(footer, 56);
    "REOB"u8.CopyTo(footer.AsSpan(4));
    for (var i = 0; i < 4; ++i)
      BinaryPrimitives.WriteUInt32BigEndian(footer.AsSpan(8 + 4 * i), tables[i]);
    BinaryPrimitives.WriteUInt32BigEndian(footer.AsSpan(24), (uint)videoOffsets.Count);
    BinaryPrimitives.WriteUInt32BigEndian(footer.AsSpan(28), (uint)audioOffsets.Count);
    BinaryPrimitives.WriteUInt32BigEndian(footer.AsSpan(32), checked((uint)(output.Length + footer.Length)));
    BinaryPrimitives.WriteUInt32BigEndian(footer.AsSpan(36), largest);
    output.Write(footer);
    return output.ToArray();
  }

  private byte[] _Red1Video(CodedPacket packet, int ordinal) {
    var original = packet.ContainerPrivateData.Span;
    byte[] prefix;
    if (!original.IsEmpty) {
      var layout = original.Length >= _RED1_VIDEO_PREFIX && BinaryPrimitives.ReadUInt16BigEndian(original[10..]) > 4 ? 28 : _RED1_VIDEO_PREFIX;
      if (original.Length != layout)
        throw new NotSupportedException("The packet's container data is not an R3D REDV prefix.");
      prefix = original.ToArray();
    } else {
      prefix = new byte[_RED1_VIDEO_PREFIX];
      BinaryPrimitives.WriteUInt32BigEndian(prefix.AsSpan(4), (uint)(ordinal + 1));
      prefix[8] = 3;
      prefix[9] = 3;
    }
    BinaryPrimitives.WriteUInt32BigEndian(prefix, _Timestamp(packet, ordinal, this._video));
    return _Atom("REDV", prefix, packet.Data.Span);
  }

  private byte[] _Red1Audio(CodedPacket packet, int ordinal) {
    var audio = this._audio!;
    var frame = 4 * audio.Channels;
    var original = packet.ContainerPrivateData.Span;
    byte[] prefix;
    if (!original.IsEmpty) {
      if (original.Length != _RED1_AUDIO_PREFIX || BinaryPrimitives.ReadUInt32BigEndian(original[4..]) != audio.SampleRate)
        throw new NotSupportedException("The packet's container data is not an R3D REDA prefix at this sample rate.");
      prefix = original.ToArray();
    } else {
      if (packet.Data.Length % frame != 0)
        throw new InvalidDataException("R3D audio packets hold whole sample frames.");
      prefix = new byte[_RED1_AUDIO_PREFIX];
      BinaryPrimitives.WriteUInt32BigEndian(prefix.AsSpan(4), (uint)audio.SampleRate);
      BinaryPrimitives.WriteUInt32BigEndian(prefix.AsSpan(8), (uint)(packet.Data.Length / frame));
      BinaryPrimitives.WriteUInt32BigEndian(prefix.AsSpan(12), (uint)(ordinal + 1));
    }
    BinaryPrimitives.WriteUInt32BigEndian(prefix, _Timestamp(packet, ordinal, audio));
    return _Atom("REDA", prefix, packet.Data.Span);
  }

  private static uint _Timestamp(CodedPacket packet, int ordinal, MediaStreamInfo stream) {
    var value = packet.DecodeTimestamp ?? packet.PresentationTimestamp;
    if (value == null) {
      if (stream.Kind != MediaStreamKind.Video || !stream.FrameRate.IsKnown)
        throw new InvalidDataException("R3D packets need timestamps on the clip's clock.");
      value = (long)ordinal * stream.TimeBase.Denominator * stream.FrameRate.Denominator / stream.FrameRate.Numerator;
    }
    return value is >= 0 and <= uint.MaxValue ? (uint)value : throw new NotSupportedException("R3D RED1 timestamps are unsigned 32-bit.");
  }

  private static void _WriteTable(Stream output, string tag, List<uint> values) {
    // A zero ends a table that the 512-byte unit pads; a full unit needs no terminator.
    var size = Math.Max(_RED1_TABLE_UNIT, (8 + 4 * values.Count + 4 + _RED1_TABLE_UNIT - 1) / _RED1_TABLE_UNIT * _RED1_TABLE_UNIT);
    var table = new byte[size];
    BinaryPrimitives.WriteUInt32BigEndian(table, (uint)size);
    Encoding.ASCII.GetBytes(tag).CopyTo(table, 4);
    for (var i = 0; i < values.Count; ++i)
      BinaryPrimitives.WriteUInt32BigEndian(table.AsSpan(8 + 4 * i), values[i]);
    output.Write(table);
  }

  // ============================================================================================
  // RED2
  // ============================================================================================

  private static byte[] _Red2Header(MediaStreamInfo video) {
    var original = video.ContainerPrivateData.Span;
    if (original.Length < 0x44 + 24 || BinaryPrimitives.ReadUInt32BigEndian(original) != original.Length
        || original[0x40] == 0 || !original.Slice(0x44, 3).SequenceEqual("rdi"u8))
      throw new NotSupportedException("The stream's container data is not an R3D RED2 header atom.");
    if (BinaryPrimitives.ReadUInt32BigEndian(original[(0x44 + 8)..]) != video.Width
        || BinaryPrimitives.ReadUInt32BigEndian(original[(0x44 + 12)..]) != video.Height
        || video.TimeBase != new Rational(1, R3dContainer.Red2Clock))
      throw new NotSupportedException("R3D RED2 packet-copy remux requires the source clip's geometry and clock.");
    return original.ToArray();
  }

  private byte[] _FinishRed2() {
    const int block = R3dContainer.Red2Block;
    using var output = new MemoryStream();
    output.Write(this._header);
    _Pad(output, block);

    var frames = new List<(long Offset, uint Size)>();
    foreach (var packet in this._packets) {
      var prefix = packet.ContainerPrivateData.ToArray();
      if (prefix.Length < R3dContainer.Red2FrameHeader
          || prefix.Length != R3dContainer.Red2FrameHeader + BinaryPrimitives.ReadUInt16BigEndian(prefix.AsSpan(86)))
        throw new NotSupportedException("RED2 frames are written only with the frame header and metadata they were read with.");
      var stamp = packet.DecodeTimestamp ?? packet.PresentationTimestamp;
      if (stamp is < 0)
        throw new NotSupportedException("R3D RED2 timestamps are unsigned.");
      if (stamp != null)
        BinaryPrimitives.WriteUInt64BigEndian(prefix.AsSpan(56), (ulong)stamp.Value);
      var atom = _Atom(R3dContainer.Red2FrameTag, prefix, packet.Data.Span);
      frames.Add((output.Length, (uint)atom.Length));
      output.Write(atom);
      _Pad(output, block);
    }
    if (frames.Count == 0)
      throw new InvalidDataException("An R3D clip needs at least one video frame.");

    var identity = this._header.AsSpan(8, 0x38);
    var indexAt = output.Length;
    var index = new byte[0x44 + 8 * frames.Count];
    BinaryPrimitives.WriteUInt32BigEndian(index, checked((uint)index.Length));
    Encoding.ASCII.GetBytes(R3dContainer.Red2IndexTag).CopyTo(index, 4);
    identity.CopyTo(index.AsSpan(8));
    index[0x40] = 1; // one u32 after each entry's block: the atom's size
    var largest = 0u;
    for (var i = 0; i < frames.Count; ++i) {
      BinaryPrimitives.WriteUInt32BigEndian(index.AsSpan(0x44 + 8 * i), checked((uint)(frames[i].Offset / block)));
      BinaryPrimitives.WriteUInt32BigEndian(index.AsSpan(0x48 + 8 * i), frames[i].Size);
      largest = Math.Max(largest, frames[i].Size);
    }
    output.Write(index);
    _Pad(output, block);

    // The camera repeats the clip metadata block after the footer's descriptors; it is kept when it
    // fits the footer's block.
    var metadata = R3dContainer.TryLocateRed2Metadata(this._header, out var start, out var size)
      ? this._header.AsSpan(start - 2, size + 2) : [];
    var footer = new byte[0x68 + (0x68 + metadata.Length <= block ? metadata.Length : 0)];
    BinaryPrimitives.WriteUInt32BigEndian(footer, (uint)footer.Length);
    "REOB"u8.CopyTo(footer.AsSpan(4));
    identity.CopyTo(footer.AsSpan(8));
    BinaryPrimitives.WriteUInt64BigEndian(footer.AsSpan(0x40), checked((ulong)(output.Length + block)));
    footer[0x4C] = 1;
    footer[0x4F] = 1;
    "rdi\u0001"u8.CopyTo(footer.AsSpan(0x50));
    BinaryPrimitives.WriteUInt32BigEndian(footer.AsSpan(0x54), checked((uint)(indexAt / block)));
    BinaryPrimitives.WriteUInt32BigEndian(footer.AsSpan(0x58), largest);
    BinaryPrimitives.WriteUInt32BigEndian(footer.AsSpan(0x5C), (uint)frames.Count);
    BinaryPrimitives.WriteUInt32BigEndian(footer.AsSpan(0x64), (uint)frames.Count);
    if (footer.Length > 0x68)
      metadata.CopyTo(footer.AsSpan(0x68));
    output.Write(footer);
    _Pad(output, block);
    return output.ToArray();
  }

  private static void _Pad(MemoryStream output, int block) {
    var remainder = (int)(output.Length % block);
    if (remainder != 0)
      output.Write(new byte[block - remainder]);
  }

  // ============================================================================================

  private static byte[] _Atom(string tag, ReadOnlySpan<byte> prefix, ReadOnlySpan<byte> payload) {
    var length = 8L + prefix.Length + payload.Length;
    if (length > uint.MaxValue)
      throw new NotSupportedException("An R3D atom cannot exceed 4 GiB.");
    var atom = new byte[length];
    BinaryPrimitives.WriteUInt32BigEndian(atom, (uint)length);
    Encoding.ASCII.GetBytes(tag).CopyTo(atom, 4);
    prefix.CopyTo(atom.AsSpan(8));
    payload.CopyTo(atom.AsSpan(8 + prefix.Length));
    return atom;
  }

  private static uint _Offset(MemoryStream output)
    => output.Length <= uint.MaxValue ? (uint)output.Length : throw new NotSupportedException("R3D RED1 offsets are 32-bit; the clip exceeds 4 GiB.");
}
