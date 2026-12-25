using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using FileFormat.Core;

namespace FileFormat.Vividas;

/// <summary>Writes a Vividas VIV file: one VP6 video track and optionally one Vorbis audio track.</summary>
/// <remarks>
/// The layout is the one the real files show and FFmpeg's demuxer reads: the <c>vividas03</c> header
/// with its name and key block, an optional type-22 block for the XML description, the obfuscated
/// track header and track index, then the sample blocks, each opened by a key frame. Vorbis packets
/// ride in the table of the video entry they follow, each stating its length in decoded PCM bytes —
/// taken from the packet's duration, or worked out from the Vorbis headers where the packet has none.
/// The fields whose meaning nobody has documented are written with the values every known file
/// carries (see SPEC.md). Vividas stores no timestamps: a picture's time is its position, so video
/// timestamps must count up from zero without a gap.
/// </remarks>
[VerifiedBy(ConformanceOracle.FFmpeg)]
public sealed class VividasWriter : IVideoContainerWriter<VividasWriter> {

  /// <summary>The key this writer obfuscates with. Any key reads back; a fixed one keeps output reproducible.</summary>
  internal const uint DefaultKey = 0x9E3779B9;
  private const uint _DESCRIPTION_KEY = 0x7F4A7C15;
  private const int _MAX_SUBPACKETS = 98;
  private const int _MAX_BLOCK_ENTRIES = 250;

  private static readonly CodecTag[] _VideoTags = [
    CodecTag.FromCharacters("VP60"), CodecTag.FromCharacters("VP61"), CodecTag.FromCharacters("VP62"),
  ];

  private readonly MediaStreamInfo _video;
  private readonly MediaStreamInfo? _audio;
  private readonly VideoMetadata _metadata;
  private readonly List<ReadOnlyMemory<byte>> _pictures = [];
  private readonly List<(ReadOnlyMemory<byte> Data, long PcmBytes, int Entry)> _sounds = [];
  private VorbisPacketClock? _clock;
  private ReadOnlyMemory<byte> _identification;
  private bool _finished;

  private VividasWriter(IReadOnlyList<MediaStreamInfo> streams, VideoMetadata metadata) {
    ArgumentNullException.ThrowIfNull(streams);
    ArgumentNullException.ThrowIfNull(metadata);

    MediaStreamInfo? video = null;
    foreach (var stream in streams) {
      if (!stream.ContainerPrivateData.IsEmpty)
        throw new NotSupportedException($"Vividas has no place for stream {stream.Index}'s container-private data.");

      if (stream.Kind == MediaStreamKind.Video && video == null) {
        if (!Array.Exists(_VideoTags, t => stream.Codec.EqualsIgnoringCase(t)))
          throw new NotSupportedException(
            $"Vividas carries VP6 in the bottom-up orientation (VP60, VP61 or VP62); stream {stream.Index} is {stream.Codec}."
            + (stream.Codec.EqualsIgnoringCase(CodecTag.FromCharacters("VP6F")) ? " Flash VP6 (VP6F) is coded top-down and would play upside down." : string.Empty));
        if (stream.Width is <= 0 or > ushort.MaxValue || stream.Height is <= 0 or > ushort.MaxValue)
          throw new NotSupportedException($"Vividas states the picture size in 16 bits; {stream.Width}x{stream.Height} does not fit.");
        var tb = stream.TimeBase.IsKnown ? stream.TimeBase
          : stream.FrameRate.IsKnown ? new Rational(stream.FrameRate.Denominator, stream.FrameRate.Numerator) : Rational.Unknown;
        if (!tb.IsKnown || tb.Numerator <= 0 || tb.Denominator <= 0 || tb.Numerator > uint.MaxValue || tb.Denominator > uint.MaxValue)
          throw new NotSupportedException("Vividas states the frame time as two 32-bit numbers; the video stream gives no usable time base.");
        video = stream;
      } else if (stream.Kind == MediaStreamKind.Audio && this._audio == null) {
        if (!string.Equals(stream.CodecId, VividasContainer.VorbisId, StringComparison.OrdinalIgnoreCase)
            && !string.Equals(stream.CodecId, "A_VORBIS", StringComparison.OrdinalIgnoreCase))
          throw new NotSupportedException($"Vividas carries Vorbis audio; stream {stream.Index} is {stream.CodecId ?? stream.Codec.ToString()}.");
        if (stream.SampleRate <= 0 || stream.Channels is <= 0 or > ushort.MaxValue)
          throw new NotSupportedException("Vividas states the audio channel count and sample rate; the audio stream gives none.");
        this._audio = stream;
        if (!stream.CodecPrivateData.IsEmpty)
          this._clock = VorbisPacketClock.FromLacedHeaders(stream.CodecPrivateData.Span);
      } else
        throw new NotSupportedException($"Vividas carries one VP6 video and one Vorbis audio track; stream {stream.Index} ({stream.Kind}) does not fit.");
    }

    this._video = video ?? throw new NotSupportedException("A Vividas file needs its VP6 video track.");
    this._metadata = metadata;
  }

  public static string PrimaryExtension => ".viv";
  public static string[] FileExtensions => [".viv"];

  public static VividasWriter Create(IReadOnlyList<MediaStreamInfo> streams, VideoMetadata metadata) => new(streams, metadata);

  private Rational _TimeBase => this._video.TimeBase.IsKnown
    ? this._video.TimeBase
    : new(this._video.FrameRate.Denominator, this._video.FrameRate.Numerator);

  public void WritePacket(CodedPacket packet) {
    if (this._finished)
      throw new InvalidOperationException("The Vividas writer has already been finished.");

    if (packet.StreamIndex == this._video.Index) {
      if (packet.Data.IsEmpty)
        throw new InvalidDataException("A Vividas entry needs a picture; the video packet is empty.");
      if (packet.PresentationTimestamp is { } pts && pts != this._pictures.Count)
        throw new InvalidDataException(
          $"Vividas stores no timestamps, so picture {this._pictures.Count} cannot be shown at {pts}; video timestamps must count up from zero.");
      this._pictures.Add(packet.Data);
      return;
    }

    if (this._audio == null || packet.StreamIndex != this._audio.Index)
      throw new InvalidDataException($"Packet stream {packet.StreamIndex} was not declared to the Vividas writer.");
    if (packet.Data.IsEmpty)
      throw new InvalidDataException("Vividas cannot carry an empty audio packet: its table would read it as the end of the list.");

    long samples;
    if (packet.Duration is { } duration && this._audio.TimeBase.IsKnown)
      samples = duration * this._audio.TimeBase.Numerator * this._audio.SampleRate / this._audio.TimeBase.Denominator;
    else
      samples = this._Clock(packet.Data.Span);

    this._sounds.Add((packet.Data, samples * 2 * this._audio.Channels, Math.Max(0, this._pictures.Count - 1)));
  }

  /// <summary>Samples of a Vorbis packet from the headers, which may arrive in the stream itself.</summary>
  private long _Clock(ReadOnlySpan<byte> packet) {
    if (this._clock == null) {
      if (packet[0] == 1)
        this._identification = packet.ToArray();
      else if (packet[0] == 5 && !this._identification.IsEmpty)
        this._clock = VorbisPacketClock.FromHeaders(this._identification.Span, packet);
      else if ((packet[0] & 1) == 0)
        throw new InvalidDataException("A Vorbis audio packet without a duration came before the Vorbis headers; its length cannot be stated.");
      return 0;
    }

    return this._clock.Samples(packet);
  }

  public byte[] Finish() {
    if (this._finished)
      throw new InvalidOperationException("The Vividas writer has already been finished.");
    this._finished = true;
    if (this._pictures.Count == 0)
      throw new InvalidDataException("A Vividas file needs at least one picture: audio travels inside picture entries.");

    var perEntry = this._DistributeSounds();

    // Sample blocks open at key frames, so FFmpeg's block-wise seek lands on a decodable picture.
    var blocks = new List<(byte[] Data, int Packets)>();
    var start = 0;
    for (var i = 1; i <= this._pictures.Count; ++i)
      if (i == this._pictures.Count || (this._pictures[i].Span[0] & 0x80) == 0 || i - start >= _MAX_BLOCK_ENTRIES) {
        blocks.Add((_SampleBlock(start, i, perEntry), i - start));
        start = i;
      }

    var trackHeader = this._TrackHeader();
    var trackIndex = _TrackIndex(blocks);
    var position = VividasCipher.Apply(trackHeader, DefaultKey, 0);
    VividasCipher.Apply(trackIndex, DefaultKey, position);

    var output = new MemoryStream();
    output.Write(VividasContainer.Magic);
    var name = Encoding.UTF8.GetBytes(this._metadata.Title ?? string.Empty);
    if (name.Length > 255)
      name = name[..255];

    byte[]? description = null;
    foreach (var entry in this._metadata.ContainerEntries)
      if (entry.Container == "Vividas" && entry.Name == "description" && !entry.Value.IsEmpty)
        description = entry.Value.ToArray();

    var headerBlocks = new MemoryStream();
    if (description != null) {
      var rest = 1 + VividasCipher.KeyBlockSize + 4;
      VividasCipher.WriteVarlen(headerBlocks, VividasCipher.SelfInclusive(rest));
      headerBlocks.WriteByte(22);
      headerBlocks.Write(_KeyBlock(_DESCRIPTION_KEY, 2));
      Span<byte> size = stackalloc byte[4];
      BinaryPrimitives.WriteUInt32LittleEndian(size, (uint)description.Length);
      headerBlocks.Write(size);
      VividasCipher.Apply(description, _DESCRIPTION_KEY, 0);
    }

    var headerRest = 2 + name.Length + VividasCipher.KeyBlockSize + 4 + (int)headerBlocks.Length;
    VividasCipher.WriteVarlen(output, VividasCipher.SelfInclusive(headerRest));
    output.WriteByte(1);
    output.WriteByte((byte)name.Length);
    output.Write(name);
    output.Write(_KeyBlock(DefaultKey, 1));
    Span<byte> extra = stackalloc byte[4];
    BinaryPrimitives.WriteUInt32LittleEndian(extra, (uint)(trackHeader.Length + trackIndex.Length));
    output.Write(extra);
    headerBlocks.WriteTo(output);
    if (description != null)
      output.Write(description);
    output.Write(trackHeader);
    output.Write(trackIndex);
    foreach (var (data, _) in blocks)
      output.Write(data);

    return output.ToArray();
  }

  /// <summary>Puts each sound into the entry it followed, at most <see cref="_MAX_SUBPACKETS"/> to an entry,
  /// moving the overflow to neighbouring entries without changing the order.</summary>
  private List<int>[] _DistributeSounds() {
    var count = this._pictures.Count;
    if (this._sounds.Count > (long)count * _MAX_SUBPACKETS)
      throw new InvalidDataException(
        $"{this._sounds.Count} audio packets do not fit into {count} picture entries of at most {_MAX_SUBPACKETS} packets each.");

    var targets = this._sounds.Select(static s => s.Entry).ToArray();
    for (var pass = 0; pass < 2; ++pass) {
      var load = new int[count];
      foreach (var t in targets)
        ++load[t];

      if (pass == 0) {
        // Forward: an entry over capacity hands its latest packets to the next entry.
        var carry = 0;
        var k = 0;
        for (var e = 0; e < count; ++e) {
          var mine = load[e] + carry;
          var keep = Math.Min(mine, _MAX_SUBPACKETS);
          for (var j = 0; j < keep; ++j)
            targets[k++] = e;
          carry = mine - keep;
        }

        for (; k < targets.Length; ++k)
          targets[k] = count - 1;
      } else {
        // Backward: what the last entry still cannot hold goes to the entries before it.
        var carry = 0;
        var k = targets.Length - 1;
        for (var e = count - 1; e >= 0; --e) {
          var mine = load[e] + carry;
          var keep = Math.Min(mine, _MAX_SUBPACKETS);
          for (var j = 0; j < keep; ++j)
            targets[k--] = e;
          carry = mine - keep;
        }
      }
    }

    var result = new List<int>[count];
    for (var e = 0; e < count; ++e)
      result[e] = [];
    for (var s = 0; s < targets.Length; ++s)
      result[targets[s]].Add(s);
    return result;
  }

  private byte[] _SampleBlock(int first, int end, List<int>[] perEntry) {
    var entries = new List<(byte[] Data, byte Flag)>();
    for (var i = first; i < end; ++i) {
      var picture = this._pictures[i];
      var entry = new MemoryStream();
      if (perEntry[i].Count == 0) {
        VividasCipher.WriteVarlen(entry, picture.Length);
        entry.Write(picture.Span);
        entries.Add((entry.ToArray(), 1));
        continue;
      }

      var audio = new MemoryStream();
      var table = new MemoryStream();
      foreach (var s in perEntry[i]) {
        VividasCipher.WriteVarlen(table, audio.Length);
        VividasCipher.WriteVarlen(table, this._sounds[s].PcmBytes);
        audio.Write(this._sounds[s].Data.Span);
      }

      VividasCipher.WriteVarlen(table, 0);
      VividasCipher.WriteVarlen(table, 0);
      VividasCipher.WriteVarlen(entry, picture.Length);
      VividasCipher.WriteVarlen(entry, table.Length + audio.Length);
      entry.Write(picture.Span);
      table.WriteTo(entry);
      audio.WriteTo(entry);
      entries.Add((entry.ToArray(), 0));
    }

    var body = new MemoryStream();
    VividasCipher.WriteVarlen(body, first);
    foreach (var (data, flag) in entries) {
      VividasCipher.WriteVarlen(body, data.Length);
      body.WriteByte(flag);
    }

    VividasCipher.WriteVarlen(body, 0);
    body.WriteByte(0);
    foreach (var (data, _) in entries)
      body.Write(data);

    // 'S', 'B', the block's own size, then a byte every known file sets to one.
    var size = VividasCipher.SelfInclusive(2 + 1 + body.Length);
    var block = new MemoryStream();
    block.WriteByte((byte)'S');
    block.WriteByte((byte)'B');
    VividasCipher.WriteVarlen(block, size);
    block.WriteByte(1);
    body.WriteTo(block);
    var bytes = block.ToArray();
    VividasCipher.Apply(bytes, DefaultKey, 0);
    return bytes;
  }

  private static byte[] _TrackIndex(List<(byte[] Data, int Packets)> blocks) {
    var body = new MemoryStream();
    VividasCipher.WriteVarlen(body, blocks.Count);
    foreach (var (data, packets) in blocks) {
      VividasCipher.WriteVarlen(body, data.Length);
      VividasCipher.WriteVarlen(body, packets);
    }

    var output = new MemoryStream();
    VividasCipher.WriteVarlen(output, VividasCipher.SelfInclusive(1 + body.Length));
    output.WriteByte(0x0C);
    body.WriteTo(output);
    return output.ToArray();
  }

  private byte[] _TrackHeader() {
    var tb = this._TimeBase;
    var body = new MemoryStream();
    body.WriteByte(1);
    // Two groups of byte pairs before the stream count, as in every known file.
    body.Write([0x02, 0x02, 0x00, 0x00, 0x01, 0x00, 0x01, 0x00, 0x00]);
    body.WriteByte((byte)(this._audio == null ? 1 : 2));
    body.Write([0x05, 0x02, 0x01, 0x00, 0x00]);

    Span<byte> video = stackalloc byte[24];
    video.Clear();
    video[0] = 24;
    video[1] = 3;
    video[2] = 4;
    BinaryPrimitives.WriteUInt32LittleEndian(video[3..], (uint)tb.Numerator);
    BinaryPrimitives.WriteUInt32LittleEndian(video[7..], (uint)tb.Denominator);
    BinaryPrimitives.WriteUInt32LittleEndian(video[11..], (uint)this._pictures.Count);
    BinaryPrimitives.WriteUInt16LittleEndian(video[15..], (ushort)this._video.Width);
    BinaryPrimitives.WriteUInt16LittleEndian(video[17..], (ushort)this._video.Height);
    body.Write(video);
    body.Write([0x05, 0x04, (byte)(this._audio == null ? 0 : 1), 0x00, 0x00]);

    if (this._audio is { } audio) {
      var fields = new MemoryStream();
      fields.WriteByte(5);
      fields.WriteByte(3);
      fields.Write([0x71, 0x67]);
      Span<byte> numbers = stackalloc byte[16];
      BinaryPrimitives.WriteUInt16LittleEndian(numbers, (ushort)audio.Channels);
      BinaryPrimitives.WriteUInt32LittleEndian(numbers[2..], (uint)audio.SampleRate);
      // Ten bytes of format: average bytes a second, then 1, 16 and 8 as in every known file.
      long totalBytes = 0, totalPcm = 0;
      foreach (var s in this._sounds) {
        totalBytes += s.Data.Length;
        totalPcm += s.PcmBytes;
      }
      var perSecond = totalPcm == 0 ? 0 : totalBytes * 2 * audio.Channels * audio.SampleRate / totalPcm;
      BinaryPrimitives.WriteUInt32LittleEndian(numbers[6..], (uint)Math.Min(uint.MaxValue, perSecond));
      BinaryPrimitives.WriteUInt16LittleEndian(numbers[10..], 1);
      BinaryPrimitives.WriteUInt16LittleEndian(numbers[12..], 16);
      BinaryPrimitives.WriteUInt16LittleEndian(numbers[14..], 8);
      fields.Write(numbers);
      fields.WriteByte(0);
      fields.WriteByte(1);

      if (!audio.CodecPrivateData.IsEmpty) {
        var laced = audio.CodecPrivateData.Span;
        var headers = VorbisPacketClock.SplitLaced(laced);
        var tail = new MemoryStream();
        tail.WriteByte((byte)headers.Count);
        foreach (var (_, length) in headers)
          VividasCipher.WriteVarlen(tail, length);
        foreach (var (offset, length) in headers)
          tail.Write(laced.Slice(offset, length));
        var block = VividasCipher.SelfInclusive(1 + tail.Length);
        VividasCipher.WriteVarlen(fields, 1300);
        fields.WriteByte(19);
        VividasCipher.WriteVarlen(fields, block);
        tail.WriteTo(fields);
      }

      VividasCipher.WriteVarlen(body, VividasCipher.SelfInclusive(fields.Length));
      fields.WriteTo(body);
    }

    var output = new MemoryStream();
    VividasCipher.WriteVarlen(output, VividasCipher.SelfInclusive(body.Length));
    body.WriteTo(output);
    return output.ToArray();
  }

  /// <summary>A key block: reproducible filler with the key's 32 bits planted where readers look for them.</summary>
  private static byte[] _KeyBlock(uint key, uint seed) {
    var block = new byte[VividasCipher.KeyBlockSize];
    var state = 0x2545F491u ^ seed;
    for (var i = 0; i < block.Length; ++i) {
      state ^= state << 13;
      state ^= state >> 17;
      state ^= state << 5;
      block[i] = (byte)state;
    }

    VividasCipher.EncodeKey(block, key);
    return block;
  }
}
