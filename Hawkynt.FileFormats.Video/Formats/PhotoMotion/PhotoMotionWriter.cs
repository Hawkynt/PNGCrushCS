using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using FileFormat.Codecs;
using FileFormat.Codecs.PhotoMotion;
using FileFormat.Core;
using static FileFormat.PhotoMotion.PhotoMotionContainer;

namespace FileFormat.PhotoMotion;

/// <summary>Writes IBM PhotoMotion films from coded pictures and, where there is one, eight-bit sound, in the order the packets come.</summary>
/// <remarks>The header, and the chunks the reader has no meaning for, are written again where they were.</remarks>
[VerifiedBy(ConformanceOracle.FFmpeg)]
public sealed class PhotoMotionWriter : IVideoContainerWriter<PhotoMotionWriter> {

  /// <summary>The size of the sound chunks in every known film but for the last one.</summary>
  private const int _SOUND_CHUNK = 1024;
  private const int _TYPES_IN_USUAL_HEADER = 6;

  private readonly MemoryStream _film = new();
  private readonly byte[] _header;
  private readonly ReadOnlyMemory<byte> _tail;
  private readonly bool _keepsChunks;
  private readonly bool _statesCount;
  private readonly ushort _soundType;
  private long _pictures;
  private long _samples;
  private bool _isFinished;

  private PhotoMotionWriter(IReadOnlyList<MediaStreamInfo> streams) {
    ArgumentNullException.ThrowIfNull(streams);
    if (streams.Count is < 1 or > 2 || streams[0].Index != 0 || !PhotoMotionVideoDecoder.Accepts(streams[0]))
      throw new NotSupportedException("PhotoMotion needs one PhotoMotion picture stream at index 0 and carries at most one sound stream after it.");

    var video = streams[0];
    var (width, height) = PhotoMotionPicture.SizeOf(video);
    if (streams.Count == 2) {
      var audio = streams[1];
      if (audio.Index != 1 || audio.Kind != MediaStreamKind.Audio || audio.Codec != AudioCodec || audio.BitsPerSample != 8
          || audio.Channels != 1 || audio.SampleRate is not (8000 or 11025) || audio.TimeBase != new Rational(1, audio.SampleRate))
        throw new NotSupportedException("PhotoMotion sound is mono unsigned eight-bit PCM of 8000 or 11025 Hz at stream index 1, timed in samples.");
      this._soundType = audio.SampleRate == 8000 ? PhotoMotionChunk.Sound8000 : PhotoMotionChunk.Sound11025;
    }

    var given = video.ContainerPrivateData;
    this._keepsChunks = MatchesSignature(given.Span) == true;
    if (this._keepsChunks) {
      this._header = given[..HeaderLength(given.Span)].ToArray();
      this._tail = given[this._header.Length..];
      _CheckKept(this._tail.Span, mayHavePalette: true);
    }

    if (this._header is null || this._StatedSound() != this._soundType)
      this._header = _UsualHeader(this._soundType);
    // Later films state their pictures first, earlier ones the blocks the player reads for a second.
    this._statesCount = this._U16(TypesAt) == PhotoMotionChunk.Raw;
    this._U16(WidthAt, width);
    this._U16(HeightAt, height);
    this._U16(RateAt, _RateOf(video));
    this._film.Write(this._header);
  }

  public static string PrimaryExtension => PhotoMotionContainer.PrimaryExtension;
  public static string[] FileExtensions => PhotoMotionContainer.FileExtensions;

  public static PhotoMotionWriter Create(IReadOnlyList<MediaStreamInfo> streams, VideoMetadata metadata) => new(streams);

  public void WritePacket(CodedPacket packet) {
    if (this._isFinished)
      throw new InvalidOperationException("The PhotoMotion film is already finished.");

    var data = packet.Data;
    switch (packet.StreamIndex) {
      case 0:
        _CheckTiming(packet, this._pictures, 1);
        _CheckPicture(data.Span);
        this._WriteKept(packet);
        this._film.Write(data.Span);
        ++this._pictures;
        break;

      case 1 when this._soundType != 0:
        _CheckTiming(packet, this._samples, data.Length);
        this._WriteKept(packet);
        this._samples += data.Length;
        Span<byte> preamble = stackalloc byte[PhotoMotionChunk.PreambleSize];
        do {
          var block = data[..Math.Min(data.Length, _SOUND_CHUNK)];
          BinaryPrimitives.WriteUInt16LittleEndian(preamble, this._soundType);
          BinaryPrimitives.WriteUInt32LittleEndian(preamble[2..], (uint)block.Length);
          this._film.Write(preamble);
          this._film.Write(block.Span);
          data = data[block.Length..];
        } while (!data.IsEmpty);
        break;

      default:
        throw new NotSupportedException($"PhotoMotion cannot carry stream {packet.StreamIndex}.");
    }
  }

  public byte[] Finish() {
    if (this._isFinished)
      throw new InvalidOperationException("The PhotoMotion film is already finished.");

    this._isFinished = true;
    this._film.Write(this._tail.Span);
    var file = this._film.ToArray();
    if (!this._statesCount)
      return file;
    if (this._pictures > ushort.MaxValue)
      throw new NotSupportedException($"PhotoMotion counts at most {ushort.MaxValue} pictures.");
    BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(CountAt), (ushort)this._pictures);
    return file;
  }

  private void _WriteKept(CodedPacket packet) {
    // What another container keeps beside its packets means nothing here.
    if (!this._keepsChunks)
      return;
    _CheckKept(packet.ContainerPrivateData.Span, mayHavePalette: false);
    this._film.Write(packet.ContainerPrivateData.Span);
  }

  private static byte[] _UsualHeader(ushort soundType) {
    ReadOnlySpan<ushort> types = [
      PhotoMotionChunk.Raw, PhotoMotionChunk.Strips, PhotoMotionChunk.RunsHalfWidth,
      PhotoMotionChunk.StripsHalfWidth, PhotoMotionChunk.RunsHalfSize, PhotoMotionChunk.StripsHalfSize, soundType,
    ];
    if (soundType == 0)
      types = types[.._TYPES_IN_USUAL_HEADER];
    var header = new byte[TypesAt + 2 * types.Length];
    BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(2), (uint)(header.Length - PhotoMotionChunk.PreambleSize));
    BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(ModeAt), VgaMode);
    for (var i = 0; i < types.Length; ++i)
      BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(TypesAt + 2 * i), types[i]);
    return header;
  }

  /// <summary>The type of sound the header lists among the chunks of the film, or 0.</summary>
  private ushort _StatedSound() {
    for (var at = TypesAt; at < this._header.Length; at += 2)
      if (this._U16(at) is PhotoMotionChunk.Sound8000 or PhotoMotionChunk.Sound11025)
        return this._U16(at);
    return 0;
  }

  private static void _CheckPicture(ReadOnlySpan<byte> packet) {
    while (!packet.IsEmpty) {
      var type = _TakeChunk(ref packet);
      if (PhotoMotionChunk.IsPicture(type) && packet.IsEmpty)
        return;
      if (!PhotoMotionChunk.IsPalette(type))
        break;
    }

    throw new InvalidDataException("A PhotoMotion packet holds palettes and then one picture.");
  }

  private static void _CheckKept(ReadOnlySpan<byte> chunks, bool mayHavePalette) {
    while (!chunks.IsEmpty) {
      var type = _TakeChunk(ref chunks);
      if (PhotoMotionChunk.IsPicture(type) || (PhotoMotionChunk.IsPalette(type) && !mayHavePalette))
        throw new InvalidDataException("A picture or palette is among the chunks kept beside the PhotoMotion packets.");
    }
  }

  private static ushort _TakeChunk(ref ReadOnlySpan<byte> chunks) {
    if (chunks.Length < PhotoMotionChunk.PreambleSize || BinaryPrimitives.ReadUInt32LittleEndian(chunks[2..]) > chunks.Length - PhotoMotionChunk.PreambleSize)
      throw new InvalidDataException("A PhotoMotion packet ends within a chunk.");
    var type = BinaryPrimitives.ReadUInt16LittleEndian(chunks);
    chunks = chunks[HeaderLength(chunks)..];
    return type;
  }

  private static ushort _RateOf(MediaStreamInfo video) {
    var (rate, scale) = video.TimeBase.IsKnown
      ? (video.TimeBase.Denominator, video.TimeBase.Numerator)
      : (video.FrameRate.Numerator, video.FrameRate.Denominator);
    return rate > 0 && scale > 0 && rate % scale == 0 && rate / scale <= FastestRate
      ? (ushort)(rate / scale)
      : throw new NotSupportedException($"PhotoMotion states whole pictures per second, 1 to {FastestRate}, not {rate}/{scale}.");
  }

  private static void _CheckTiming(CodedPacket packet, long timestamp, long duration) {
    if ((packet.PresentationTimestamp is { } pts && pts != timestamp)
        || (packet.DecodeTimestamp is { } dts && dts != timestamp)
        || (packet.Duration is { } stated && stated != duration))
      throw new NotSupportedException("PhotoMotion has no timestamps: pictures and sound follow each other without gaps.");
  }

  private ushort _U16(int at) => BinaryPrimitives.ReadUInt16LittleEndian(this._header.AsSpan(at));
  private void _U16(int at, int value) => BinaryPrimitives.WriteUInt16LittleEndian(this._header.AsSpan(at), (ushort)value);
}
