using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;
using FileFormat.FlicVideo;

namespace FileFormat.AlienVirusAni;

/// <summary>Reads the Alien Virus variant of FLI, with alternate magic and bounded subchunk size recovery.</summary>
[FormatMimeType("video/x-alien-virus-ani")]
public sealed class AlienVirusAniContainer : IVideoContainerReader<AlienVirusAniContainer> {

  private readonly FliContainer _flic;

  private AlienVirusAniContainer(FliContainer flic) => this._flic = flic;

  /// <summary>The game's animation extension.</summary>
  public static string PrimaryExtension => ".ani";

  /// <summary>Recognised filename extensions.</summary>
  public static string[] FileExtensions => [".ani"];

  /// <summary>Recognises the altered FLI tag and plausible standard header fields.</summary>
  public static bool? MatchesSignature(ReadOnlySpan<byte> header)
    => header.Length >= 128
      && BinaryPrimitives.ReadUInt16LittleEndian(header[4..]) == 0x3333
      && BinaryPrimitives.ReadUInt16LittleEndian(header[8..]) != 0
      && BinaryPrimitives.ReadUInt16LittleEndian(header[10..]) != 0
      && BinaryPrimitives.ReadUInt16LittleEndian(header[12..]) is 0 or 8;

  /// <summary>Opens the animation with an owned copy of its bytes.</summary>
  public static AlienVirusAniContainer FromSpan(ReadOnlySpan<byte> data) => FromBytes(data.ToArray());

  /// <summary>Opens the animation without copying its input.</summary>
  public static AlienVirusAniContainer FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    if (MatchesSignature(data) != true)
      throw new InvalidDataException("Alien Virus ANI header is invalid.");
    return new(FliReader.Open(data, alienVirus: true));
  }

  /// <summary>Opens an animation file.</summary>
  public static AlienVirusAniContainer FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    return FromBytes(File.ReadAllBytes(file.FullName));
  }

  /// <summary>Returns the underlying FLI stream metadata.</summary>
  public static IReadOnlyList<MediaStreamInfo> Streams(AlienVirusAniContainer container)
    => FliContainer.Streams(container._flic);

  /// <summary>Walks standard FLIC packets, normalizing uniquely recoverable subchunk lengths.</summary>
  public static IEnumerable<CodedPacket> ReadPackets(AlienVirusAniContainer container)
    => FliReader.Split(container._flic, AlienVirusChunkSizes.Normalize);

  /// <summary>Walks the selected stream's packets.</summary>
  public static IEnumerable<CodedPacket> ReadPackets(AlienVirusAniContainer container, int streamIndex)
    => streamIndex == 0 ? ReadPackets(container) : [];

  /// <summary>Returns the underlying FLI metadata.</summary>
  public static VideoMetadata Metadata(AlienVirusAniContainer container)
    => FliContainer.Metadata(container._flic);
}
