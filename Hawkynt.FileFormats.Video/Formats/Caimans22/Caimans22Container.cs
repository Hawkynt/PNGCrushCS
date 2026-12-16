using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Caimans22;

/// <summary>Reads the fixed-address Caimans 2.2 GBA cartridge layout.</summary>
/// <remarks>
/// Adapted from mobipeg libavformat/caimans22.c, copyright (c) 2026 the FFmpeg developers,
/// LGPL-2.1-or-later. This is the recovered Bad Boys 2 layout, not a generic GBA ROM reader.
/// The player's executable prefix, record spacers and unused tail are retained for template remux.
/// </remarks>
public sealed class Caimans22Container : IVideoContainerReader<Caimans22Container> {

  internal const int VideoOffset = 0x2710;
  internal const int AudioOffset = 0x707720;
  internal const int ProbeLength = VideoOffset + 22;
  internal const int MaxRomSize = 32 * 1024 * 1024; // the GBA cartridge address space
  internal const int FrameRate = 16;
  internal const int SampleRate = 10512;
  internal const int SamplesPerFrame = SampleRate / FrameRate;
  internal const int Gap = 8;
  internal const string AudioId = "caimans22_audio";

  private readonly byte[] _data;
  private readonly int _frames;
  private readonly int _audioSamples;
  private readonly MediaStreamInfo[] _streams;

  private Caimans22Container(byte[] data) {
    this._data = data;
    if (data.Length <= AudioOffset || data.Length > MaxRomSize || !HasPlayerPrefix(data) || MatchesSignature(data) != true)
      throw new InvalidDataException("Not the recovered Caimans 2.2 cartridge layout.");

    this._frames = CountRecords(data);
    this._audioSamples = checked(this._frames * SamplesPerFrame);
    var audioBytes = (this._audioSamples + 1) / 2;
    if (audioBytes > data.Length - AudioOffset)
      throw new InvalidDataException("Truncated Caimans 2.2 audio region.");

    this._streams = [
      new() {
        Index = 0, Kind = MediaStreamKind.Video, CodecId = "caimans22",
        Width = 240, Height = 160, BitsPerPixel = 15,
        TimeBase = new(1, FrameRate), FrameRate = new(FrameRate, 1),
        DeclaredFrameCount = this._frames,
        ContainerPrivateData = data.AsMemory(0, VideoOffset),
      },
      new() {
        Index = 1, Kind = MediaStreamKind.Audio, CodecId = AudioId,
        SampleRate = SampleRate, Channels = 1, BitsPerSample = 4,
        TimeBase = new(1, SampleRate),
        ContainerPrivateData = data.AsMemory(AudioOffset + audioBytes),
      },
    ];
  }

  public static string PrimaryExtension => ".gba";
  public static string[] FileExtensions => [".gba"];

  internal static bool HasPlayerPrefix(ReadOnlySpan<byte> data)
    => data.Length >= VideoOffset && data[0xb2] == 0x96
       && BinaryPrimitives.ReadUInt32LittleEndian(data[0x213c..]) == 0x08707720
       && BinaryPrimitives.ReadUInt32LittleEndian(data[0x2154..]) == 0x08002710;

  public static bool? MatchesSignature(ReadOnlySpan<byte> header)
    => header.Length >= ProbeLength && HasPlayerPrefix(header)
       && header[VideoOffset + 11] == 0x10
       && RecordLength(header[VideoOffset..]) is >= 22 and <= AudioOffset - VideoOffset - Gap
      ? true : null;

  /// <summary>The player's media pointers lie past the ordinary detection header.</summary>
  public static int ExtendedProbeLength => ProbeLength;

  public static bool MatchesExtendedProbe(ReadOnlySpan<byte> probe, long length)
    => length > AudioOffset && length <= MaxRomSize && MatchesSignature(probe) == true;

  public static Caimans22Container FromSpan(ReadOnlySpan<byte> data) => new(data.ToArray());

  public static Caimans22Container FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return new(data);
  }

  public static Caimans22Container FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    return FromBytes(File.ReadAllBytes(file.FullName));
  }

  public static IReadOnlyList<MediaStreamInfo> Streams(Caimans22Container container) => container._streams;

  public static VideoMetadata Metadata(Caimans22Container container) => new() {
    Duration = TimeSpan.FromSeconds((double)container._frames / FrameRate),
  };

  public static IEnumerable<CodedPacket> ReadPackets(Caimans22Container container) {
    foreach (var packet in ReadPackets(container, 0))
      yield return packet;
    foreach (var packet in ReadPackets(container, 1))
      yield return packet;
  }

  public static IEnumerable<CodedPacket> ReadPackets(Caimans22Container container, int streamIndex) {
    switch (streamIndex) {
      case 0:
        var pos = VideoOffset;
        for (var i = 0; i < container._frames; ++i) {
          var length = RecordLength(container._data.AsSpan(pos));
          yield return new(0, container._data.AsMemory(pos, length),
            PresentationTimestamp: i, DecodeTimestamp: i, Duration: 1,
            IsKeyFrame: container._data[pos + 11] == 0x10,
            ContainerPrivateData: container._data.AsMemory(pos + length, Gap));
          pos += length + Gap;
        }
        break;

      case 1:
        for (var sample = 0; sample < container._audioSamples;) {
          var count = Math.Min(32, container._audioSamples - sample);
          yield return new(1, container._data.AsMemory(AudioOffset + sample / 2, (count + 1) / 2),
            PresentationTimestamp: sample, DecodeTimestamp: sample, Duration: count, IsKeyFrame: sample == 0);
          sample += count;
        }
        break;
    }
  }

  internal static int RecordLength(ReadOnlySpan<byte> record)
    => (record[1] << 16) | (record[2] << 8) | record[3];

  private static int CountRecords(ReadOnlySpan<byte> data) {
    var count = 0;
    var pos = VideoOffset;
    while (pos < AudioOffset) {
      if (AudioOffset - pos < 22 + Gap)
        throw new InvalidDataException("Truncated Caimans 2.2 record or spacer.");
      var record = data[pos..AudioOffset];
      var length = RecordLength(record);
      if (record[11] is not (0x10 or 0x11) || length < 22 || length > record.Length - Gap)
        throw new InvalidDataException("Invalid Caimans 2.2 record boundary.");
      pos += length + Gap;
      ++count;
    }

    return count;
  }
}
