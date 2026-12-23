using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;
using Hawkynt.FileFormats.Video;

namespace FileFormat.Bink;

/// <summary>
/// Writes a Bink file from demux-shaped packets: one Bink video stream (any revision, Bink 1 or 2) at
/// stream 0 and up to 256 Bink Audio tracks after it, packet for packet.
/// </summary>
/// <remarks>
/// The layout is <see cref="BinkReader"/>'s, written the way RAD's own files and the LGPL Bink muxer in
/// the mobipeg fork of FFmpeg (<c>libavformat/binkenc.c</c>) write it: the index has one entry more than
/// there are frames, the last being the file's end; the first frame and every key-frame packet set bit
/// zero of their entry; every frame states every track's length word, zero where a track has no packet
/// for that frame. Audio packets that arrive before a video packet belong to that video packet's frame,
/// at most one per track, which is the order <see cref="BinkReader"/> hands them out in.
/// <para/>
/// Frames start on even offsets because bit zero of an index entry is the key-frame flag, so a frame of
/// odd length is padded with one zero byte at its end; RAD's frames, and the video packets this package's
/// Bink encoder writes, are whole multiples of four already, so a remux changes no byte of them.
/// <para/>
/// Header words no stream field holds come from the streams' container private data where a Bink reader
/// put them (see <see cref="BinkContainer"/>); otherwise the second frame-count word is the frame count,
/// the extra word of the later revisions is zero, an audio track's maximum decoded size is the largest
/// count its packets state, its id is its position, and its flags say 16-bit, stereo or mono, DCT or RDFT
/// from the stream's own fields.
/// </remarks>
public sealed class BinkWriter : IVideoContainerWriter<BinkWriter> {

  private const int _HEADER_LENGTH = 44;
  private const int _MAXIMUM_TRACKS = 256;
  private const ushort _AUDIO_FLAG_16_BIT = 0x4000;

  private readonly IReadOnlyList<MediaStreamInfo> _streams;
  private readonly List<CodedPacket> _packets = [];
  private bool _finished;

  private BinkWriter(IReadOnlyList<MediaStreamInfo> streams) {
    ArgumentNullException.ThrowIfNull(streams);
    if (streams.Count == 0 || streams[0].Index != 0 || streams[0].Kind != MediaStreamKind.Video || !_IsBinkVideo(streams[0].Codec))
      throw new NotSupportedException("A Bink file needs Bink video (BIKb..BIKk or KB2a..KB2n) at stream 0.");
    if (streams[0].Width is <= 0 or > 7680 || streams[0].Height is <= 0 or > 4800)
      throw new NotSupportedException($"A Bink picture is 1..7680 by 1..4800 pixels; {streams[0].Width}x{streams[0].Height} was asked for.");
    if (streams.Count - 1 > _MAXIMUM_TRACKS)
      throw new NotSupportedException("A Bink file carries at most 256 audio tracks.");

    for (var i = 1; i < streams.Count; ++i) {
      var stream = streams[i];
      if (stream.Index != i || stream.Kind != MediaStreamKind.Audio
          || !(stream.Codec.EqualsIgnoringCase(BinkContainer.AudioDctCodec) || stream.Codec.EqualsIgnoringCase(BinkContainer.AudioRdftCodec)))
        throw new NotSupportedException($"Bink stream {i} must be Bink Audio (BKAD or BKAR).");
      if (stream.SampleRate is <= 0 or > ushort.MaxValue && stream.ContainerPrivateData.Length < 12)
        throw new NotSupportedException($"Bink audio stream {i} needs a sample rate of 1..65535 Hz.");
    }

    this._streams = streams;
  }

  public static string PrimaryExtension => ".bik";

  public static string[] FileExtensions => [".bik", ".bk2"];

  public static BinkWriter Create(IReadOnlyList<MediaStreamInfo> streams, VideoMetadata metadata) => new(streams);

  public void WritePacket(CodedPacket packet) {
    if (this._finished)
      throw new InvalidOperationException("This Bink writer has already been finished.");
    if ((uint)packet.StreamIndex >= (uint)this._streams.Count)
      throw new ArgumentOutOfRangeException(nameof(packet), $"No stream {packet.StreamIndex} was declared.");
    this._packets.Add(packet);
  }

  public byte[] Finish() {
    if (this._finished)
      throw new InvalidOperationException("This Bink writer has already been finished.");
    this._finished = true;

    var tracks = this._streams.Count - 1;
    var video = this._streams[0];
    var signature = video.Codec.Value;
    var revision = (char)(signature >> 24);
    var isBink2 = (signature & 0xFF) == 'K';
    var hasExtraWord = (!isBink2 && revision == 'k') || (isBink2 && revision >= 'i');

    var frames = new List<(byte[] Bytes, bool IsKey)>();
    var pending = new ReadOnlyMemory<byte>?[tracks];
    var largestDecoded = new uint[tracks];

    foreach (var packet in this._packets) {
      if (packet.StreamIndex != 0) {
        var track = packet.StreamIndex - 1;
        if (pending[track] != null)
          throw new InvalidDataException($"Two Bink audio packets for stream {packet.StreamIndex} arrived before the next video packet.");
        if (packet.Data.Length < 4)
          throw new InvalidDataException($"A Bink audio packet for stream {packet.StreamIndex} is shorter than its own four-byte decoded size.");
        pending[track] = packet.Data;
        largestDecoded[track] = Math.Max(largestDecoded[track], BinaryPrimitives.ReadUInt32LittleEndian(packet.Data.Span));
        continue;
      }

      var bytes = ContainerWriterTools.Build(frame => {
        for (var t = 0; t < tracks; ++t) {
          var audio = pending[t];
          ContainerWriterTools.WriteUInt32LittleEndian(frame, audio is { } a ? checked((uint)a.Length) : 0u);
          if (audio is { } present)
            frame.Write(present.Span);
        }

        frame.Write(packet.Data.Span);
        if (frame.Length % 2 != 0)
          frame.WriteByte(0);
      });
      frames.Add((bytes, frames.Count == 0 || packet.IsKeyFrame));
      Array.Clear(pending);
    }

    foreach (var audio in pending)
      if (audio != null)
        throw new InvalidDataException("The Bink film ends with audio packets that have no video packet after them.");
    if (frames.Count == 0)
      throw new InvalidDataException("A Bink file needs at least one video frame.");
    if (frames.Count > 1_000_000)
      throw new NotSupportedException("A Bink file holds at most 1,000,000 frames.");

    var headerLength = _HEADER_LENGTH + (hasExtraWord ? 4 : 0) + tracks * 12 + (frames.Count + 1) * 4;
    long total = headerLength;
    uint largest = 0;
    foreach (var frame in frames) {
      total += frame.Bytes.Length;
      largest = Math.Max(largest, (uint)frame.Bytes.Length);
    }
    if (total > uint.MaxValue)
      throw new NotSupportedException("A Bink file is limited to 4 GiB.");

    var (rateDividend, rateDivisor) = _FrameRate(video);
    var containerWords = video.ContainerPrivateData.Span;
    var secondCount = containerWords.Length >= 4 ? BinaryPrimitives.ReadUInt32LittleEndian(containerWords) : (uint)frames.Count;
    var extraWord = containerWords.Length >= 8 ? BinaryPrimitives.ReadUInt32LittleEndian(containerWords[4..]) : 0u;
    var videoFlags = video.CodecPrivateData.Length >= 4 ? BinaryPrimitives.ReadUInt32LittleEndian(video.CodecPrivateData.Span) : 0u;

    using var output = new MemoryStream((int)Math.Min(total, int.MaxValue));
    var header = new byte[_HEADER_LENGTH];
    BinaryPrimitives.WriteUInt32LittleEndian(header, signature);
    BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(4), (uint)(total - 8));
    BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(8), (uint)frames.Count);
    BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(12), largest);
    BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(16), secondCount);
    BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(20), (uint)video.Width);
    BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(24), (uint)video.Height);
    BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(28), rateDividend);
    BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(32), rateDivisor);
    BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(36), videoFlags);
    BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(40), (uint)tracks);
    output.Write(header);
    if (hasExtraWord)
      ContainerWriterTools.WriteUInt32LittleEndian(output, extraWord);

    var words = new byte[tracks][];
    for (var t = 0; t < tracks; ++t)
      words[t] = this._TrackWords(t, largestDecoded[t]);
    for (var t = 0; t < tracks; ++t)
      output.Write(words[t], 0, 4);
    for (var t = 0; t < tracks; ++t)
      output.Write(words[t], 4, 4);
    for (var t = 0; t < tracks; ++t)
      output.Write(words[t], 8, 4);

    long offset = headerLength;
    foreach (var frame in frames) {
      ContainerWriterTools.WriteUInt32LittleEndian(output, (uint)offset | (frame.IsKey ? 1u : 0u));
      offset += frame.Bytes.Length;
    }
    ContainerWriterTools.WriteUInt32LittleEndian(output, (uint)offset);

    foreach (var frame in frames)
      output.Write(frame.Bytes);

    return output.ToArray();
  }

  /// <summary>One track's twelve header bytes: maximum decoded size, sample rate, flags, id.</summary>
  private byte[] _TrackWords(int track, uint largestDecoded) {
    var stream = this._streams[1 + track];
    if (stream.ContainerPrivateData.Length >= 12)
      return stream.ContainerPrivateData[..12].ToArray();

    var flags = (ushort)(_AUDIO_FLAG_16_BIT
      | (stream.Channels == 2 ? BinkReader.AUDIO_FLAG_STEREO : 0)
      | (stream.Codec.EqualsIgnoringCase(BinkContainer.AudioDctCodec) ? BinkReader.AUDIO_FLAG_DCT : 0));
    var words = new byte[12];
    BinaryPrimitives.WriteUInt32LittleEndian(words, Math.Max(2u, largestDecoded));
    BinaryPrimitives.WriteUInt16LittleEndian(words.AsSpan(4), (ushort)stream.SampleRate);
    BinaryPrimitives.WriteUInt16LittleEndian(words.AsSpan(6), flags);
    BinaryPrimitives.WriteUInt32LittleEndian(words.AsSpan(8), (uint)track);
    return words;
  }

  private static (uint Dividend, uint Divisor) _FrameRate(MediaStreamInfo video) {
    if (video.FrameRate.IsKnown && video.FrameRate.Numerator > 0 && video.FrameRate.Denominator > 0)
      return (checked((uint)video.FrameRate.Numerator), checked((uint)video.FrameRate.Denominator));
    if (video.TimeBase.IsKnown && video.TimeBase.Numerator > 0 && video.TimeBase.Denominator > 0)
      return (checked((uint)video.TimeBase.Denominator), checked((uint)video.TimeBase.Numerator));
    throw new NotSupportedException("A Bink file needs a known frame rate.");
  }

  private static bool _IsBinkVideo(CodecTag tag) {
    var value = tag.Value;
    var letter = (char)(value >> 24);
    return (value & 0xFFFFFF) switch {
      0x4B4942 => letter is 'b' or 'f' or 'g' or 'h' or 'i' or 'k',
      0x32424B => letter is >= 'a' and <= 'n',
      _ => false,
    };
  }
}
