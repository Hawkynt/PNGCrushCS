using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using FileFormat.Codecs;
using FileFormat.Core;

namespace FileFormat.CaimansPro;

/// <summary>Reads the recovered Caimans Pro Pooh HQ GBA cartridge layout.</summary>
/// <remarks>Framing follows mobipeg's libavformat/caimanspro.c and doc/caimans_handoff.md,
/// LGPL-2.1-or-later. Only this fixed-address player revision is known.</remarks>
public sealed class CaimansProContainer : IVideoContainerReader<CaimansProContainer> {

  private const int _TABLE_A = 0xc4b0;
  private const int _TABLE_B = 0xc610;
  private const int _DATA = 0xc768;
  private const int _CHUNKS = 86;
  private const int _RESIDENT = 0x4f6c;
  internal const int TerminalOffset = 0x147354;
  internal const int AudioOffset = 0x1473e1;
  internal const int ProbeLength = _DATA + 19;
  private const int _AUDIO_RATE = 7884;
  private static readonly Rational _VIDEO_TIME = new(256 * 0x1555, 16777216);
  private static readonly Rational _AUDIO_TIME = new(2128, 16777216);

  private readonly byte[] _rom;
  private readonly int[] _offsets = new int[_CHUNKS + 2];
  private readonly long[] _ticks = new long[_CHUNKS + 1];
  private readonly MediaStreamInfo[] _streams;

  private CaimansProContainer(byte[] rom) {
    this._rom = rom;
    if (rom.Length <= AudioOffset || rom.Length > CaimansProSyntax.MaxRomSize || MatchesSignature(rom) != true)
      throw new InvalidDataException("Not the recovered Caimans Pro Pooh HQ cartridge layout.");

    for (var i = 0; i <= _CHUNKS; ++i) {
      var relative = BinaryPrimitives.ReadUInt32LittleEndian(rom.AsSpan(_TABLE_A + i * 4));
      if (relative >= TerminalOffset - _DATA || (relative & 3) != 0)
        throw new InvalidDataException("Invalid Caimans Pro video chunk offset.");
      this._offsets[i] = _DATA + (int)relative;
      if (i > 0 && this._offsets[i] <= this._offsets[i - 1])
        throw new InvalidDataException("Caimans Pro video chunk offsets must increase.");
      if (i == 0)
        continue;
      this._ticks[i] = BinaryPrimitives.ReadUInt32LittleEndian(rom.AsSpan(_TABLE_B + (i - 1) * 4));
      if (this._ticks[i] < this._ticks[i - 1])
        throw new InvalidDataException("Caimans Pro presentation ticks must not decrease.");
    }
    this._offsets[^1] = TerminalOffset;

    var config = new byte[CaimansProSyntax.ResidentSize + rom.Length];
    rom.AsSpan(_RESIDENT, CaimansProSyntax.ResidentSize).CopyTo(config);
    rom.CopyTo(config, CaimansProSyntax.ResidentSize);
    var initial = new MediaStreamInfo {
      Index = 0, Kind = MediaStreamKind.Video, CodecId = CaimansProSyntax.Id,
      Width = 240, Height = 160, CodecPrivateData = config,
    };
    var syntax = CaimansProVideoDecoder.Create(initial);
    var first = syntax.MeasurePicture(rom.AsSpan(this._offsets[0], this._offsets[1] - this._offsets[0]));
    if (!first.IsKeyFrame)
      throw new InvalidDataException("Caimans Pro cartridge must begin with an intra picture.");

    this._streams = [
      new() {
        Index = 0, Kind = MediaStreamKind.Video, CodecId = CaimansProSyntax.Id,
        Width = first.Width, Height = first.Height, CodecPrivateData = config,
        TimeBase = _VIDEO_TIME, FrameRate = new(_VIDEO_TIME.Denominator, _VIDEO_TIME.Numerator),
      },
      new() {
        Index = 1, Kind = MediaStreamKind.Audio, CodecId = "caimans22_audio",
        SampleRate = _AUDIO_RATE, Channels = 1, BitsPerSample = 4, TimeBase = _AUDIO_TIME,
      },
    ];
  }

  public static string PrimaryExtension => ".gba";
  public static string[] FileExtensions => [".gba"];

  public static bool? MatchesSignature(ReadOnlySpan<byte> header)
    => header.Length >= ProbeLength
      && BinaryPrimitives.ReadUInt32LittleEndian(header[_TABLE_A..]) == 16
      && BinaryPrimitives.ReadUInt32LittleEndian(header[_TABLE_B..]) == 60
      && ((header[_DATA + 16] << 16 | header[_DATA + 17] << 8 | header[_DATA + 18]) >> 2) == 0x20
      ? true : null;

  /// <summary>The chunk tables and the first picture lie past the ordinary detection header.</summary>
  public static int ExtendedProbeLength => ProbeLength;

  public static bool MatchesExtendedProbe(ReadOnlySpan<byte> probe, long length)
    => length > AudioOffset && length <= CaimansProSyntax.MaxRomSize && MatchesSignature(probe) == true;

  public static CaimansProContainer FromSpan(ReadOnlySpan<byte> data) => new(data.ToArray());

  public static CaimansProContainer FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return new(data);
  }

  public static CaimansProContainer FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    return FromBytes(File.ReadAllBytes(file.FullName));
  }

  public static IReadOnlyList<MediaStreamInfo> Streams(CaimansProContainer container) => container._streams;

  public static VideoMetadata Metadata(CaimansProContainer container) => VideoMetadata.Empty;

  public static IEnumerable<CodedPacket> ReadPackets(CaimansProContainer container) {
    foreach (var packet in ReadPackets(container, 0))
      yield return packet;
    foreach (var packet in ReadPackets(container, 1))
      yield return packet;
  }

  public static IEnumerable<CodedPacket> ReadPackets(CaimansProContainer container, int streamIndex) {
    if (streamIndex == 0) {
      var syntax = CaimansProVideoDecoder.Create(container._streams[0]);
      for (var chunk = 0; chunk <= _CHUNKS; ++chunk) {
        var pos = container._offsets[chunk];
        var end = container._offsets[chunk + 1];
        var tick = container._ticks[chunk];
        while (pos < end) {
          var picture = syntax.MeasurePicture(container._rom.AsSpan(pos, end - pos));
          var offset = new byte[4];
          BinaryPrimitives.WriteInt32LittleEndian(offset, pos);
          yield return new(0, container._rom.AsMemory(pos, picture.Length),
            PresentationTimestamp: tick, DecodeTimestamp: tick, Duration: 1,
            IsKeyFrame: picture.IsKeyFrame, ContainerPrivateData: offset);
          pos += picture.Length;
          ++tick;
        }
      }
    } else if (streamIndex == 1) {
      for (var pos = AudioOffset; pos < container._rom.Length;) {
        var length = Math.Min(512, container._rom.Length - pos);
        var timestamp = (long)(pos - AudioOffset) * 2;
        yield return new(1, container._rom.AsMemory(pos, length),
          PresentationTimestamp: timestamp, DecodeTimestamp: timestamp,
          Duration: 2L * length, IsKeyFrame: pos == AudioOffset);
        pos += length;
      }
    }
  }

  internal static byte[] Template(MediaStreamInfo stream) {
    var config = stream.CodecPrivateData.Span;
    if (config.Length <= CaimansProSyntax.ResidentSize + AudioOffset
      || config.Length > CaimansProSyntax.ResidentSize + CaimansProSyntax.MaxRomSize
      || !config[..CaimansProSyntax.ResidentSize].SequenceEqual(config.Slice(CaimansProSyntax.ResidentSize + _RESIDENT, CaimansProSyntax.ResidentSize)))
      throw new NotSupportedException("Caimans Pro mux requires the original cartridge and its matching resident tables.");
    return config[CaimansProSyntax.ResidentSize..].ToArray();
  }
}
