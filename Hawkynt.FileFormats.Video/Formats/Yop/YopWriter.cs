using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FileFormat.Codecs;
using FileFormat.Codecs.Yop;
using FileFormat.Core;
using static FileFormat.Yop.YopContainer;

namespace FileFormat.Yop;

/// <summary>Writes Psygnosis YOP films from coded pictures and, where there is one, their ADPCM sound.</summary>
/// <remarks>A silent film is written with silent sound blocks, of which the header says that none of their bytes is used.</remarks>
[VerifiedBy(ConformanceOracle.FFmpeg)]
public sealed class YopWriter : IVideoContainerWriter<YopWriter> {

  private const byte _PADDING = 0xFF;

  private readonly byte[] _header = new byte[SectorSize];
  private readonly int _paletteEnd;
  private readonly int _soundBlock;
  private readonly bool _hasSound;
  private readonly List<ReadOnlyMemory<byte>> _pictures = [];
  private readonly List<(ReadOnlyMemory<byte> Sound, ReadOnlyMemory<byte> Unplayed)> _sounds = [];
  private bool _isFinished;

  private YopWriter(IReadOnlyList<MediaStreamInfo> streams) {
    ArgumentNullException.ThrowIfNull(streams);
    if (streams.Count is < 1 or > 2 || streams[0].Index != 0 || !YopVideoDecoder.Accepts(streams[0]))
      throw new NotSupportedException("YOP needs one YOP picture stream at index 0 and carries at most one sound stream after it.");

    var video = streams[0];
    var (width, height) = YopBlocks.SizeOf(video);
    var given = video.ContainerPrivateData.Span;
    if (!given.IsEmpty) {
      if (given.Length != SectorSize || MatchesSignature(given) != true)
        throw new NotSupportedException("The header kept with the YOP stream is damaged.");
      given.CopyTo(this._header);
    } else {
      "YO"u8.CopyTo(this._header);
      this._header[2] = 1;
    }

    var configuration = video.CodecPrivateData.Span;
    this._paletteEnd = new YopPalette(configuration).PictureOffset;
    configuration[..Math.Min(configuration.Length, YopPalette.ConfigurationSize)].CopyTo(this._header.AsSpan(ConfigurationAt));
    this._soundBlock = BinaryPrimitives.ReadUInt16LittleEndian(this._header.AsSpan(SoundBlockAt));
    if (this._soundBlock < SoundBytes)
      this._U16(SoundBlockAt, this._soundBlock = 1024);

    this._U16(WidthAt, width);
    this._U16(HeightAt, height);
    this._header[RateAt] = _RateOf(video);
    this._hasSound = streams.Count == 2;
    this._U16(SoundUsedAt, this._hasSound ? SoundBytes : 0);
    if (!this._hasSound)
      return;

    var audio = streams[1];
    if (audio.Index != 1 || !YopAdpcmCodec.Accepts(audio) || audio.SampleRate != SampleRate || audio.Channels != 1)
      throw new NotSupportedException($"YOP sound is mono IMA ADPCM of {SampleRate} Hz at stream index 1.");
  }

  public static string PrimaryExtension => YopContainer.PrimaryExtension;
  public static string[] FileExtensions => YopContainer.FileExtensions;

  public static YopWriter Create(IReadOnlyList<MediaStreamInfo> streams, VideoMetadata metadata) => new(streams);

  public void WritePacket(CodedPacket packet) {
    if (this._isFinished)
      throw new InvalidOperationException("The YOP film is already finished.");

    switch (packet.StreamIndex) {
      case 0:
        _CheckTiming(packet, this._pictures.Count, 1);
        if (this._pictures.Count == ushort.MaxValue)
          throw new NotSupportedException($"YOP counts at most {ushort.MaxValue} pictures.");
        if (packet.Data.Length <= this._paletteEnd)
          throw new InvalidDataException("A YOP picture packet is empty or ends within its palette.");
        if (packet.Data.Span[0] != (this._pictures.Count & 1))
          throw new NotSupportedException("YOP pictures alternate between even and odd, and a film starts with an even one.");
        this._pictures.Add(packet.Data);
        break;

      case 1 when this._hasSound:
        _CheckTiming(packet, (long)this._sounds.Count * SamplesPerBlock, SamplesPerBlock);
        if (packet.Data.Length != SoundBytes || packet.ContainerPrivateData.Length > this._soundBlock - SoundBytes)
          throw new NotSupportedException($"YOP carries {SoundBytes} bytes of sound with each picture, not {packet.Data.Length}.");
        this._sounds.Add((packet.Data, packet.ContainerPrivateData));
        break;

      default:
        throw new NotSupportedException($"YOP cannot carry stream {packet.StreamIndex}.");
    }
  }

  public byte[] Finish() {
    if (this._isFinished)
      throw new InvalidOperationException("The YOP film is already finished.");

    this._isFinished = true;
    if (this._hasSound && this._sounds.Count != this._pictures.Count)
      throw new InvalidDataException($"YOP needs a sound block for each picture; there are {this._sounds.Count} for {this._pictures.Count}.");

    // One size holds for all pictures of the film. One byte more than palette and sound is the least a reader accepts.
    var longest = this._pictures.Select(static p => p.Length).DefaultIfEmpty(0).Max();
    var needed = Math.Max(longest, this._paletteEnd + 1) + this._soundBlock;
    var sectors = Math.Max(this._header[SectorsAt], (needed + SectorSize - 1) / SectorSize);
    if (sectors > byte.MaxValue)
      throw new NotSupportedException($"A YOP picture with its palette and sound has {byte.MaxValue * SectorSize} bytes at most; one needs {needed}.");

    var size = sectors * SectorSize;
    var length = SectorSize + (long)this._pictures.Count * size;
    if (length > Array.MaxLength)
      throw new NotSupportedException("The YOP film exceeds the size of a managed array.");

    this._header[SectorsAt] = (byte)sectors;
    this._U16(FrameCountAt, this._pictures.Count);
    var file = new byte[length];
    this._header.CopyTo(file, 0);
    for (var i = 0; i < this._pictures.Count; ++i) {
      var frame = file.AsSpan(SectorSize + i * size, size);
      var picture = this._pictures[i].Span;
      var coded = picture[this._paletteEnd..];
      picture[..this._paletteEnd].CopyTo(frame);
      BinaryPrimitives.WriteUInt32LittleEndian(frame, (uint)coded.Length);
      if (this._hasSound) {
        this._sounds[i].Sound.Span.CopyTo(frame[this._paletteEnd..]);
        this._sounds[i].Unplayed.Span.CopyTo(frame[(this._paletteEnd + SoundBytes)..]);
      }

      frame = frame[(this._paletteEnd + this._soundBlock)..];
      coded.CopyTo(frame);
      frame[coded.Length..].Fill(_PADDING);
    }

    return file;
  }

  private static byte _RateOf(MediaStreamInfo video) {
    var (rate, scale) = video.TimeBase.IsKnown
      ? (video.TimeBase.Denominator, video.TimeBase.Numerator)
      : (video.FrameRate.Numerator, video.FrameRate.Denominator);
    return rate > 0 && scale > 0 && rate % scale == 0 && rate / scale <= byte.MaxValue
      ? (byte)(rate / scale)
      : throw new NotSupportedException($"YOP states whole pictures per second, 1 to 255, not {rate}/{scale}.");
  }

  private static void _CheckTiming(CodedPacket packet, long timestamp, long duration) {
    if ((packet.PresentationTimestamp is { } pts && pts != timestamp)
        || (packet.DecodeTimestamp is { } dts && dts != timestamp)
        || (packet.Duration is { } stated && stated != duration))
      throw new NotSupportedException("YOP has no timestamps: pictures and sound follow each other without gaps.");
  }

  private void _U16(int at, int value) => BinaryPrimitives.WriteUInt16LittleEndian(this._header.AsSpan(at), (ushort)value);
}
