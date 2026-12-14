using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using FileFormat.Codecs;
using FileFormat.Core;

namespace FileFormat.Smv;

/// <summary>A RIFF/WAVE audio stream followed by SigmaTel stacked JPEG video blocks.</summary>
[FormatMimeType("video/x-smv")]
public sealed class SmvContainer : IVideoContainerReader<SmvContainer> {

  internal readonly record struct WaveLayout(int Header, int FormatOffset, int FormatLength, int AudioOffset, int AudioLength);
  private readonly ReadOnlyMemory<byte> _data;
  private readonly WaveLayout _wave;
  private readonly MediaStreamInfo[] _streams;
  private readonly int _firstBlock;
  private readonly int _blockSize;
  private readonly int _group;
  private readonly int _count;
  private readonly int _blocks;

  private SmvContainer(ReadOnlyMemory<byte> data) {
    this._data = data;
    if (!TryReadWave(data.Span, out this._wave))
      throw new InvalidDataException("No SMV header after the RIFF/WAVE audio.");
    var header = data.Span[this._wave.Header..];
    if (header.Length < 39)
      throw new InvalidDataException("Truncated SMV header.");
    if (!header.Slice(4, 4).SequenceEqual("0200"u8))
      throw new NotSupportedException("Unsupported SMV header version; expected 0200.");

    var headerWidth = ReadU24(header[9..]);
    var headerHeight = ReadU24(header[12..]);
    var headerUnits = ReadU24(header[15..]);
    this._blockSize = ReadU24(header[21..]);
    var fps = ReadU24(header[24..]);
    var declared = ReadU24(header[27..]);
    this._group = ReadU24(header[36..]);
    var firstBlock = (long)this._wave.Header + 3L * headerUnits + 3;
    if (headerUnits < 12 || firstBlock > data.Length || this._blockSize < 7 || fps == 0 || this._group is 0 or > 65536)
      throw new InvalidDataException("Invalid SMV header size, frame rate, block size or frames per JPEG.");
    this._firstBlock = (int)firstBlock;

    // Blocks run until the file ends or a block's length cannot be right, as in FFmpeg's WAV
    // demuxer: the header's frame count is not reliable (apple.smv declares 1104 pictures and
    // carries 65 full blocks of 23, its audio lasting 66 s; Pencil Test@200K.smv declares 199
    // blocks' worth and carries 186).
    var blocks = 0;
    for (var offset = firstBlock; offset <= data.Length - 3L; offset += this._blockSize) {
      var size = ReadU24(data.Span[(int)offset..]);
      if (size < 4 || size > this._blockSize - 3 || size > data.Length - offset - 3)
        break;
      ++blocks;
    }
    if (blocks == 0)
      throw new InvalidDataException("SMV file holds no complete JPEG block.");
    this._blocks = blocks;

    // The header's width and height are the visible picture; the JPEG stacks pictures of its own
    // height divided by the frames per JPEG, which FFmpeg reports as the picture size (bear3.smv:
    // 215x176 in both; TerryTate60.smv: 220x150 declared, 220x3840 JPEG of 24, so 220x160).
    var (width, codedHeight) = SmvJpegLayout.FrameSize(data.Span.Slice(this._firstBlock + 3, ReadU24(data.Span[this._firstBlock..])));
    var height = codedHeight / this._group;
    SmvJpegLayout.ValidateGeometry(width, height, this._group);
    _ = headerWidth;
    _ = headerHeight;

    // The declared count only trims padding from the final block when it is consistent with the
    // blocks present; otherwise every picture of every block is a picture, as FFmpeg decodes them.
    var available = (long)blocks * this._group;
    this._count = declared > available - this._group && declared <= available ? declared : (int)Math.Min(available, int.MaxValue);
    var fmt = data.Slice(this._wave.FormatOffset, this._wave.FormatLength);
    var sampleRate = BinaryPrimitives.ReadInt32LittleEndian(fmt.Span[4..]);
    var channels = BinaryPrimitives.ReadUInt16LittleEndian(fmt.Span[2..]);
    var bits = BinaryPrimitives.ReadUInt16LittleEndian(fmt.Span[14..]);
    if (sampleRate <= 0 || channels == 0)
      throw new InvalidDataException("Invalid SMV WAVE audio format.");
    this._streams = [
      new() {
        Index = 0, Kind = MediaStreamKind.Video, Codec = SmvJpegLayout.Tag, CodecId = "smvjpeg",
        Width = width, Height = height, FrameRate = new(fps, 1), TimeBase = new(1, fps),
        DeclaredFrameCount = this._count, CodecPrivateData = SmvJpegLayout.Extra(this._group),
      },
      new() {
        Index = 1, Kind = MediaStreamKind.Audio, Codec = new(BinaryPrimitives.ReadUInt16LittleEndian(fmt.Span)),
        CodecPrivateData = fmt, ContainerPrivateData = data[..this._wave.Header],
        SampleRate = sampleRate, Channels = channels, BitsPerSample = bits, TimeBase = new(1, sampleRate),
      },
    ];
  }

  public static string PrimaryExtension => ".smv";
  public static string[] FileExtensions => [".smv"];

  public static bool? MatchesSignature(ReadOnlySpan<byte> header)
    => TryReadWave(header, out _) ? true : null;

  internal static bool MatchesFile(Stream stream) {
    Span<byte> riff = stackalloc byte[12];
    stream.Position = 0;
    if (stream.ReadAtLeast(riff, riff.Length, throwOnEndOfStream: false) != riff.Length || !_IsWave(riff))
      return false;
    Span<byte> chunk = stackalloc byte[8];
    var hasFormat = false;
    var hasAudio = false;
    while (stream.Position <= stream.Length - 8) {
      stream.ReadExactly(chunk);
      if (chunk[..4].SequenceEqual("SMV0"u8))
        return hasFormat && hasAudio;
      var size = BinaryPrimitives.ReadUInt32LittleEndian(chunk[4..]);
      var end = stream.Position + size + (size & 1);
      if (end > stream.Length)
        return false;
      hasFormat |= chunk[..4].SequenceEqual("fmt "u8) && size >= 16;
      hasAudio |= chunk[..4].SequenceEqual("data"u8);
      stream.Position = end;
    }
    return false;
  }

  private static bool _IsWave(ReadOnlySpan<byte> data)
    => data.Length >= 12 && data[..4].SequenceEqual("RIFF"u8) && data.Slice(8, 4).SequenceEqual("WAVE"u8);

  internal static bool TryReadWave(ReadOnlySpan<byte> data, out WaveLayout wave, bool prefixOnly = false) {
    wave = default;
    if (!_IsWave(data))
      return false;
    var pos = 12;
    var fmt = -1;
    var fmtLength = 0;
    var audio = -1;
    var audioLength = 0;
    while (pos <= data.Length - 8) {
      var tag = data.Slice(pos, 4);
      if (tag.SequenceEqual("SMV0"u8)) {
        if (fmt < 0 || audio < 0)
          return false;
        wave = new(pos, fmt, fmtLength, audio, audioLength);
        return true;
      }
      var size = BinaryPrimitives.ReadUInt32LittleEndian(data[(pos + 4)..]);
      var end = pos + 8L + size + (size & 1);
      if (end > data.Length)
        return false;
      if (tag.SequenceEqual("fmt "u8) && size >= 16) {
        fmt = pos + 8;
        fmtLength = (int)size;
      } else if (tag.SequenceEqual("data"u8)) {
        audio = pos + 8;
        audioLength = (int)size;
      }
      pos = (int)end;
    }
    if (prefixOnly && pos == data.Length && fmt >= 0 && audio >= 0) {
      wave = new(pos, fmt, fmtLength, audio, audioLength);
      return true;
    }
    return false;
  }

  internal static int ReadU24(ReadOnlySpan<byte> bytes) => bytes[0] | bytes[1] << 8 | bytes[2] << 16;

  public static SmvContainer FromSpan(ReadOnlySpan<byte> data) => new(data.ToArray());

  public static SmvContainer FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return new(data);
  }

  public static IReadOnlyList<MediaStreamInfo> Streams(SmvContainer container) => container._streams;

  public static IEnumerable<CodedPacket> ReadPackets(SmvContainer container) {
    foreach (var packet in ReadPackets(container, 1))
      yield return packet;
    foreach (var packet in ReadPackets(container, 0))
      yield return packet;
  }

  public static IEnumerable<CodedPacket> ReadPackets(SmvContainer container, int streamIndex) {
    if (streamIndex == 1) {
      if (container._wave.AudioLength > 0)
        yield return new(1, container._data.Slice(container._wave.AudioOffset, container._wave.AudioLength), 0, 0, IsKeyFrame: true);
      yield break;
    }
    if (streamIndex != 0)
      yield break;

    for (var ordinal = 0; ordinal < container._count;) {
      var offset = container._firstBlock + (long)(ordinal / container._group) * container._blockSize;
      var length = _ReadBlockLength(container._data, (int)offset);
      var jpeg = container._data.Slice((int)offset + 3, length);
      var visible = Math.Min(container._group, container._count - ordinal);
      for (var i = 0; i < visible; ++i, ++ordinal)
        yield return new(0, jpeg, ordinal, ordinal, 1, IsKeyFrame: true);
    }
  }

  private static int _ReadBlockLength(ReadOnlyMemory<byte> bytes, int offset) => ReadU24(bytes.Span[offset..]);

  public static VideoMetadata Metadata(SmvContainer container) => new() {
    Duration = container._streams[0].TimeBase.Scale(container._count),
    Streams = [new(0, MediaStreamKind.Video, container._streams[0].Codec), new(1, MediaStreamKind.Audio, container._streams[1].Codec)],
  };
}
