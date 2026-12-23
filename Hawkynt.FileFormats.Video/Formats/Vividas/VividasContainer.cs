using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Text;
using FileFormat.Core;

namespace FileFormat.Vividas;

/// <summary>Demultiplexes Vividas VIV streaming files: VP6 video and Vorbis audio behind an XOR keystream.</summary>
/// <remarks>
/// Adapted from FFmpeg libavformat/vividas.c (LGPL-2.1-or-later): the file header carries a key block
/// from which the 32-bit key is read, the track header and track index follow as one obfuscated run,
/// and the samples come in "SB" blocks, each obfuscated afresh. A video entry may carry a table of
/// Vorbis packets after its picture; each such packet states its length in decoded PCM bytes, which
/// is the only clock the audio has. See SPEC.md and THIRD-PARTY-NOTICE.FFmpeg-Vividas.txt beside this file.
/// <para/>
/// Video is stamped with its frame number in the track's own time base, audio with the running sample
/// count in samples (FFmpeg rescales the same count to 1/90000).
/// </remarks>
[FormatMimeType("video/vnd.vivo-vividas")]
public sealed class VividasContainer : IVideoContainerReader<VividasContainer> {

  internal static readonly byte[] Magic = "vividas03"u8.ToArray();

  /// <summary>The code this package names Vividas video by: VP6 in FFmpeg's bottom-up (AVI) orientation.</summary>
  internal static readonly CodecTag VideoTag = CodecTag.FromCharacters("VP62");

  internal const string VorbisId = "vorbis";
  private const int _MAX_AUDIO_SUBPACKETS = 100;

  /// <summary>One sample block of the track index.</summary>
  public readonly record struct SampleBlock(long Size, int Packets, long ByteOffset, long FirstPacket);

  private readonly MediaStreamInfo[] _streams;
  private readonly int _audio;

  private VividasContainer(ReadOnlyMemory<byte> data) {
    this.Data = data;
    var span = data.Span;
    if (span.Length < Magic.Length || !span[..Magic.Length].SequenceEqual(Magic))
      throw new NotSupportedException("The file does not begin with the Vividas signature \"vividas03\".");

    var at = Magic.Length;
    if (!VividasCipher.TryReadVarlen(span, ref at, out var headerLength))
      throw new InvalidDataException("The Vividas file header length is cut off.");
    var headerEnd = Magic.Length + headerLength;
    if (headerEnd > span.Length)
      throw new InvalidDataException($"The Vividas file header claims {headerLength} bytes; the file has {span.Length}.");

    if (at + 2 > span.Length)
      throw new InvalidDataException("The Vividas file header is cut off before its track count.");
    var tracks = span[at++];
    if (tracks != 1)
      throw new NotSupportedException($"A Vividas file declares {tracks} tracks; only files of one track are defined.");

    var nameLength = span[at++];
    if (at + nameLength + VividasCipher.KeyBlockSize + 4 > span.Length)
      throw new InvalidDataException("The Vividas file header is cut off inside its name or key block.");
    this.Name = Encoding.UTF8.GetString(span.Slice(at, nameLength));
    at += nameLength;
    this.Key = VividasCipher.DecodeKey(span.Slice(at, VividasCipher.KeyBlockSize));
    at += VividasCipher.KeyBlockSize;
    at += 4;

    // Header blocks: each states its own length; type 22 carries a second key and the size of an
    // extra obfuscated block (an XML description) that precedes the track header.
    uint extraKey = 0;
    uint extraSize = 0;
    while (at < headerEnd) {
      var here = at;
      if (!VividasCipher.TryReadVarlen(span, ref at, out var blockLength) || blockLength <= 0 || here + blockLength > span.Length || at >= span.Length)
        throw new InvalidDataException($"The Vividas header block at byte {here} is malformed.");
      var type = span[at++];
      if (type == 22) {
        if (at + VividasCipher.KeyBlockSize + 4 > span.Length)
          throw new InvalidDataException("The Vividas type-22 header block is cut off.");
        extraKey = VividasCipher.DecodeKey(span.Slice(at, VividasCipher.KeyBlockSize));
        extraSize = BinaryPrimitives.ReadUInt32LittleEndian(span[(at + VividasCipher.KeyBlockSize)..]);
      }

      at = (int)(here + blockLength);
    }

    if (extraSize != 0) {
      var (description, _) = _ReadVariableBlock(span, ref at, extraKey, 0);
      this.Description = description;
    }

    var (trackHeader, position) = _ReadVariableBlock(span, ref at, this.Key, 0);
    var (trackIndex, _) = _ReadVariableBlock(span, ref at, this.Key, position);
    this.TrackHeader = trackHeader;
    this.SampleOffset = at;

    var streams = new List<MediaStreamInfo>();
    this._ParseTrackHeader(trackHeader, streams);
    this._audio = streams.Count > 1 ? 1 : -1;
    this._streams = [.. streams];
    this.Blocks = _ParseTrackIndex(trackIndex, span.Length);
  }

  public ReadOnlyMemory<byte> Data { get; }

  /// <summary>The name the file header carries (a title or a catalogue code).</summary>
  public string Name { get; }

  /// <summary>The key the track header, index and sample blocks are obfuscated with.</summary>
  public uint Key { get; }

  /// <summary>The de-obfuscated optional description block (XML), or empty.</summary>
  public ReadOnlyMemory<byte> Description { get; } = ReadOnlyMemory<byte>.Empty;

  /// <summary>The de-obfuscated track header, verbatim.</summary>
  public ReadOnlyMemory<byte> TrackHeader { get; }

  /// <summary>Where the first sample block begins.</summary>
  public int SampleOffset { get; }

  /// <summary>The sample blocks of the track index.</summary>
  public IReadOnlyList<SampleBlock> Blocks { get; }

  public int Width { get; private set; }
  public int Height { get; private set; }
  public int Channels { get; private set; }
  public int SampleRate { get; private set; }

  public static string PrimaryExtension => ".viv";
  public static string[] FileExtensions => [".viv"];

  public static bool? MatchesSignature(ReadOnlySpan<byte> header)
    => header.Length >= Magic.Length && header[..Magic.Length].SequenceEqual(Magic) ? true : null;

  public static VividasContainer FromSpan(ReadOnlySpan<byte> data) => new(data.ToArray());

  public static VividasContainer FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return new(data);
  }

  public static VividasContainer FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    if (!file.Exists)
      throw new FileNotFoundException("Vividas file not found.", file.FullName);
    return new(File.ReadAllBytes(file.FullName));
  }

  public static IReadOnlyList<MediaStreamInfo> Streams(VividasContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    return container._streams;
  }

  public static VideoMetadata Metadata(VividasContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    var streams = new List<MediaStreamMetadata>();
    foreach (var stream in container._streams)
      streams.Add(new(stream.Index, stream.Kind, stream.Codec));

    return new() {
      Title = container.Name.Length == 0 ? null : container.Name,
      Streams = streams,
      ContainerEntries = container.Description.IsEmpty ? [] : [new("Vividas", "description", 0, container.Description)],
    };
  }

  public static IEnumerable<CodedPacket> ReadPackets(VividasContainer container) {
    ArgumentNullException.ThrowIfNull(container);
    return container._Walk(0);
  }

  /// <summary>Walks the packets from the sample block that holds video frame <paramref name="frame"/>, the way FFmpeg seeks.</summary>
  /// <remarks>Audio timestamps restart from FFmpeg's estimate (the block's first frame time plus one second), as no
  /// sample count before the block is stored.</remarks>
  public static IEnumerable<CodedPacket> ReadPacketsFrom(VividasContainer container, long frame) {
    ArgumentNullException.ThrowIfNull(container);
    for (var i = 0; i < container.Blocks.Count; ++i)
      if (frame >= container.Blocks[i].FirstPacket && frame < container.Blocks[i].FirstPacket + container.Blocks[i].Packets)
        return container._Walk(i);
    return [];
  }

  private IEnumerable<CodedPacket> _Walk(int firstBlock) {
    var data = this.Data;
    var at = (long)this.SampleOffset;
    long audioSample = 0;
    if (firstBlock > 0) {
      at += this.Blocks[firstBlock].ByteOffset;
      if (this._audio >= 0) {
        var video = this._streams[0];
        audioSample = this.Blocks[firstBlock].FirstPacket * video.TimeBase.Numerator * this.SampleRate / video.TimeBase.Denominator + this.SampleRate;
      }
    }

    var key = this.Key;
    for (var b = firstBlock; b < this.Blocks.Count; ++b) {
      var block = this._LoadBlock(data.Span, ref at, ref key, b == 0 ? this.Blocks[0].Size : 0, out var error);
      if (block == null)
        throw new InvalidDataException($"Vividas sample block {b} cannot be read: {error}.");

      var packets = this._ParseBlock(block, b, ref audioSample, out error);
      foreach (var packet in packets)
        yield return packet;
      if (error != null)
        throw new InvalidDataException($"Vividas sample block {b} is malformed: {error}.");
    }
  }

  /// <summary>Reads and de-obfuscates one sample block. FFmpeg retries the first with a key recovered from the
  /// index's stated size when the file key does not turn its first bytes into "SB".</summary>
  private byte[]? _LoadBlock(ReadOnlySpan<byte> span, ref long at, ref uint key, long expected, out string? error) {
    error = null;
    if (at + 8 > span.Length) {
      error = $"its header at byte {at} runs past the end of the {span.Length}-byte file";
      return null;
    }

    Span<byte> head = stackalloc byte[8];
    span.Slice((int)at, 8).CopyTo(head);
    VividasCipher.Apply(head, key, 0);
    var p = 2;
    VividasCipher.TryReadVarlen(head[..8], ref p, out var size);
    if (head[0] != (byte)'S' || head[1] != (byte)'B' || (expected > 0 && size != expected)) {
      var recovered = _RecoverKey(span.Slice((int)at, 4), expected);
      span.Slice((int)at, 8).CopyTo(head);
      VividasCipher.Apply(head, recovered, 0);
      p = 2;
      VividasCipher.TryReadVarlen(head[..8], ref p, out size);
      if (head[0] != (byte)'S' || head[1] != (byte)'B' || size != expected || expected == 0) {
        error = "it does not begin with \"SB\" under the file's key";
        return null;
      }

      key = recovered;
    }

    if (size < 8) {
      error = $"it declares {size} bytes, fewer than its own header";
      return null;
    }

    if (at + size > span.Length) {
      error = $"it declares {size} bytes but only {span.Length - at} remain";
      return null;
    }

    var block = span.Slice((int)at, (int)size).ToArray();
    VividasCipher.Apply(block, key, 0);
    at += size;
    return block;
  }

  private static uint _RecoverKey(ReadOnlySpan<byte> sample, long expected) {
    Span<byte> plain = stackalloc byte[8];
    plain.Clear();
    plain[0] = (byte)'S';
    plain[1] = (byte)'B';
    var v = (uint)expected;
    var p = 2;
    if ((v >> 28) != 0)
      plain[p++] = (byte)(((v >> 28) & 0x7F) | 0x80);
    if ((v >> 21) != 0)
      plain[p++] = (byte)(((v >> 21) & 0x7F) | 0x80);
    if ((v >> 14) != 0)
      plain[p++] = (byte)(((v >> 14) & 0x7F) | 0x80);
    if ((v >> 7) != 0)
      plain[p] = (byte)(((v >> 7) & 0x7F) | 0x80);
    return BinaryPrimitives.ReadUInt32LittleEndian(sample) ^ BinaryPrimitives.ReadUInt32LittleEndian(plain);
  }

  private List<CodedPacket> _ParseBlock(byte[] block, int index, ref long audioSample, out string? error) {
    error = null;
    var packets = new List<CodedPacket>();
    var info = this.Blocks[index];
    ReadOnlySpan<byte> span = block;
    var at = 2;
    if (!VividasCipher.TryReadVarlen(span, ref at, out _) || at >= span.Length) {
      error = "its header is cut off";
      return packets;
    }

    ++at;
    if (!VividasCipher.TryReadVarlen(span, ref at, out _)) {
      error = "its header is cut off";
      return packets;
    }

    var count = info.Packets;
    if (count > block.Length / 2)
      count = 0;

    var entries = new (long Size, byte Flag)[count];
    for (var i = 0; i < count; ++i) {
      if (!VividasCipher.TryReadVarlen(span, ref at, out entries[i].Size) || at >= span.Length) {
        error = $"its entry table is cut off at entry {i}";
        return packets;
      }
      entries[i].Flag = span[at++];
    }

    if (!VividasCipher.TryReadVarlen(span, ref at, out _) || at >= span.Length) {
      error = "its entry table is not terminated";
      return packets;
    }
    ++at;

    var memory = new ReadOnlyMemory<byte>(block);
    var starts = new int[_MAX_AUDIO_SUBPACKETS];
    var pcm = new long[_MAX_AUDIO_SUBPACKETS];
    for (var i = 0; i < count; ++i) {
      var end = (long)at + entries[i].Size;
      if (!VividasCipher.TryReadVarlen(span, ref at, out var videoSize) || videoSize <= 0 || videoSize > int.MaxValue) {
        error = $"entry {i} has no picture";
        return packets;
      }

      if (entries[i].Flag == 0 && !VividasCipher.TryReadVarlen(span, ref at, out _)) {
        error = $"entry {i} is cut off";
        return packets;
      }

      if (videoSize > span.Length - at) {
        error = $"entry {i}'s {videoSize}-byte picture runs past the block";
        return packets;
      }

      var picture = memory.Slice(at, (int)videoSize);
      var frame = info.FirstPacket + i;
      packets.Add(new(0, picture, frame, frame, IsKeyFrame: (picture.Span[0] & 0x80) == 0));
      at += (int)videoSize;

      if (entries[i].Flag != 0)
        continue;

      if (this._audio < 0) {
        error = $"entry {i} carries audio but the file declares no audio track";
        return packets;
      }

      var subpackets = 0;
      var last = 0L;
      for (var k = 0; k < _MAX_AUDIO_SUBPACKETS - 1; ++k) {
        if (!VividasCipher.TryReadVarlen(span, ref at, out var start) || !VividasCipher.TryReadVarlen(span, ref at, out var bytes)) {
          error = $"entry {i}'s audio table is cut off";
          return packets;
        }

        if (k > 0 && start == 0)
          break;
        if (start < last || start > int.MaxValue) {
          error = $"entry {i}'s audio table runs backwards";
          return packets;
        }

        subpackets = k + 1;
        starts[k] = (int)start;
        last = start;
        pcm[k] = bytes;
      }

      var audioLength = end - at;
      if (audioLength < last || end > span.Length) {
        error = $"entry {i}'s audio data is shorter than its table";
        return packets;
      }

      starts[subpackets] = (int)audioLength;
      for (var k = 0; k < subpackets; ++k) {
        var length = starts[k + 1] - starts[k];
        var duration = pcm[k] / 2 / this.Channels;
        packets.Add(new(this._audio, memory.Slice(at + starts[k], length), audioSample, audioSample, duration, IsKeyFrame: true));
        audioSample += duration;
      }

      at = (int)end;
    }

    return packets;
  }

  private static (ReadOnlyMemory<byte> Block, long Position) _ReadVariableBlock(ReadOnlySpan<byte> span, ref int at, uint key, long position) {
    if (at + 4 > span.Length)
      throw new InvalidDataException($"An obfuscated Vividas header block at byte {at} is cut off.");

    Span<byte> head = stackalloc byte[4];
    span.Slice(at, 4).CopyTo(head);
    var start = position;
    VividasCipher.Apply(head, key, start);
    var p = 0;
    if (!VividasCipher.TryReadVarlen(head, ref p, out var size))
      throw new InvalidDataException($"The obfuscated Vividas header block at byte {at} has no length.");
    if (size < 4 || size > span.Length - at)
      throw new InvalidDataException($"The obfuscated Vividas header block at byte {at} declares {size} bytes; {span.Length - at} remain.");

    var block = span.Slice(at, (int)size).ToArray();
    var after = VividasCipher.Apply(block, key, start);
    at += (int)size;
    return (block, after);
  }

  private void _ParseTrackHeader(ReadOnlyMemory<byte> header, List<MediaStreamInfo> streams) {
    var r = new _Reader(header.Span);
    r.Varlen();
    r.Byte();
    var groups = r.Varlen();
    for (var i = 0; i < groups; ++i) {
      var c = r.Byte();
      if (r.Eof)
        throw new InvalidDataException("The Vividas track header ends inside its leading groups.");
      for (var j = 0; j < c; ++j) {
        if (r.Eof)
          throw new InvalidDataException("The Vividas track header ends inside its leading groups.");
        r.Byte();
        r.Byte();
      }
    }

    r.Byte();
    long off = r.Position;
    off += r.Varlen();
    r.Byte();
    var videoTracks = r.Byte();
    r.Seek(off);
    if (videoTracks != 1)
      throw new NotSupportedException($"A Vividas track header declares {videoTracks} video tracks; exactly one is defined.");

    off = r.Position;
    off += r.Varlen();
    r.Byte();
    r.Byte();
    var frameTime = r.UInt32();
    var timeBase = r.UInt32();
    var frames = r.UInt32();
    this.Width = r.UInt16();
    this.Height = r.UInt16();
    r.Seek(off);
    if (frameTime == 0 || timeBase == 0)
      throw new InvalidDataException($"The Vividas video track states a frame time of {frameTime}/{timeBase}.");

    var tb = _Reduce(frameTime, timeBase);
    streams.Add(new() {
      Index = 0, Kind = MediaStreamKind.Video, Codec = VideoTag, Handler = VideoTag, CodecId = "vp6",
      Width = this.Width, Height = this.Height, TimeBase = tb, FrameRate = new(tb.Denominator, tb.Numerator),
      DeclaredFrameCount = frames,
    });

    off = r.Position;
    off += r.Varlen();
    r.Byte();
    var audioTracks = r.Byte();
    r.Seek(off);
    if (audioTracks > 1)
      throw new NotSupportedException($"A Vividas track header declares {audioTracks} audio tracks; FFmpeg and this reader take one.");

    for (var i = 0; i < audioTracks; ++i) {
      off = r.Position;
      off += r.Varlen();
      r.Byte();
      r.Byte();
      r.UInt16();
      this.Channels = r.UInt16();
      this.SampleRate = (int)r.UInt32();
      if (this.SampleRate <= 0 || this.Channels <= 0)
        throw new InvalidDataException($"The Vividas audio track states {this.Channels} channel(s) at {this.SampleRate} Hz.");
      r.Skip(10);
      var nameLength = r.Byte();
      r.Skip(nameLength);
      r.Byte();

      ReadOnlyMemory<byte> extradata = ReadOnlyMemory<byte>.Empty;
      if (r.Position < off) {
        r.Varlen();
        r.Byte();
        r.Varlen();
        var count = r.Byte();
        var lengths = new long[count];
        for (var j = 0; j < count; ++j)
          lengths[j] = r.Varlen();

        var packets = new List<ReadOnlyMemory<byte>>();
        foreach (var length in lengths) {
          if (r.Eof || length > r.Remaining) {
            packets.Clear();
            break;
          }
          packets.Add(header.Slice(r.Position, (int)length));
          r.Skip((int)length);
        }

        if (packets.Count > 0)
          extradata = VorbisPacketClock.Lace(packets);
      }

      streams.Add(new() {
        Index = 1, Kind = MediaStreamKind.Audio, CodecId = VorbisId,
        Channels = this.Channels, SampleRate = this.SampleRate, BitsPerSample = 16,
        TimeBase = new(1, this.SampleRate), CodecPrivateData = extradata,
      });
    }
  }

  private static List<SampleBlock> _ParseTrackIndex(ReadOnlyMemory<byte> index, long fileSize) {
    var r = new _Reader(index.Span);
    r.Varlen();
    r.Byte();
    var count = r.Varlen();
    if (count > index.Length / 2)
      throw new InvalidDataException($"The Vividas track index declares {count} sample blocks in {index.Length} bytes.");

    var blocks = new List<SampleBlock>((int)count);
    long offset = 0, packets = 0;
    for (var i = 0; i < count; ++i) {
      var size = r.Varlen();
      var n = r.Varlen();
      if (r.Eof || size > int.MaxValue || n > int.MaxValue)
        throw new InvalidDataException($"The Vividas track index entry {i} is malformed.");
      blocks.Add(new(size, (int)n, offset, packets));
      offset += size;
      packets += n;
    }

    if (packets > fileSize)
      throw new InvalidDataException($"The Vividas track index counts {packets} packets in a {fileSize}-byte file.");
    return blocks;
  }

  private static Rational _Reduce(long numerator, long denominator) {
    long a = numerator, b = denominator;
    while (b != 0)
      (a, b) = (b, a % b);
    return new(numerator / a, denominator / a);
  }

  /// <summary>Reads like FFmpeg's in-memory I/O context: past the end every read yields zero and sets <see cref="Eof"/>.</summary>
  private ref struct _Reader(ReadOnlySpan<byte> data) {
    private readonly ReadOnlySpan<byte> _data = data;
    public int Position { get; private set; }
    public bool Eof { get; private set; }
    public readonly int Remaining => Math.Max(0, this._data.Length - this.Position);

    public byte Byte() {
      if (this.Position >= this._data.Length) {
        this.Eof = true;
        return 0;
      }
      return this._data[this.Position++];
    }

    public long Varlen() {
      long value = 0;
      for (var i = 0; i < 9; ++i) {
        var b = this.Byte();
        value = (value << 7) | (uint)(b & 0x7F);
        if ((b & 0x80) == 0)
          return value;
      }
      throw new InvalidDataException("A Vividas variable-length number runs longer than 63 bits.");
    }

    public ushort UInt16() => (ushort)(this.Byte() | (this.Byte() << 8));
    public uint UInt32() => (uint)(this.UInt16() | (this.UInt16() << 16));
    public void Skip(int count) => this.Seek((long)this.Position + count);

    public void Seek(long position) {
      if (position < 0 || position > this._data.Length) {
        this.Eof = true;
        this.Position = this._data.Length;
        return;
      }
      this.Position = (int)position;
    }
  }
}
