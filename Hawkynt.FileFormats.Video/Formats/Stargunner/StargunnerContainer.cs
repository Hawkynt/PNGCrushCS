using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;
using FileFormat.FlicVideo;

namespace FileFormat.Stargunner;

/// <summary>Reads a Stargunner PGBP byte-pair envelope containing an Autodesk FLC stream.</summary>
/// <remarks>
/// Unpacking validates the envelope before passing the bytes to the FLIC reader; packet enumeration
/// and picture decoding are the existing FLIC implementation. PGBP resources that are not FLC
/// files are not video. Expanded files above 256 MiB are refused.
/// </remarks>
[FormatMimeType("video/x-stargunner-flc")]
[FormatMagicBytes([0x50, 0x47, 0x42, 0x50])]
public sealed class StargunnerContainer : IVideoContainerReader<StargunnerContainer> {

  private readonly FliContainer _flic;

  private StargunnerContainer(FliContainer flic) => this._flic = flic;

  /// <summary>Returns the original Autodesk file bytes after expansion.</summary>
  public ReadOnlyMemory<byte> FlicData => this._flic.Data;

  /// <summary>The original game uses the FLC extension for animations.</summary>
  public static string PrimaryExtension => ".flc";

  /// <summary>Recognised filename extensions.</summary>
  public static string[] FileExtensions => [".flc"];

  /// <summary>Recognises the envelope and the expanded FLC header, not other PGBP resources.</summary>
  public static bool? MatchesSignature(ReadOnlySpan<byte> header) => StargunnerPacking.IsFlic(header);

  /// <summary>Unpacks and opens an FLC animation.</summary>
  public static StargunnerContainer FromSpan(ReadOnlySpan<byte> data)
    => new(FliContainer.FromBytes(StargunnerPacking.Unpack(data)));

  /// <summary>Unpacks and opens an FLC animation.</summary>
  public static StargunnerContainer FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return FromSpan(data);
  }

  /// <summary>Unpacks and opens an FLC animation from a file.</summary>
  public static StargunnerContainer FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    return FromBytes(File.ReadAllBytes(file.FullName));
  }

  /// <summary>Returns the underlying FLIC stream description.</summary>
  public static IReadOnlyList<MediaStreamInfo> Streams(StargunnerContainer container)
    => FliContainer.Streams(container._flic);

  /// <summary>Enumerates the underlying FLIC packets in presentation order.</summary>
  public static IEnumerable<CodedPacket> ReadPackets(StargunnerContainer container)
    => FliContainer.ReadPackets(container._flic);

  /// <summary>Enumerates the packets of the requested stream.</summary>
  public static IEnumerable<CodedPacket> ReadPackets(StargunnerContainer container, int streamIndex)
    => FliContainer.ReadPackets(container._flic, streamIndex);

  /// <summary>Returns the underlying FLIC metadata.</summary>
  public static VideoMetadata Metadata(StargunnerContainer container)
    => FliContainer.Metadata(container._flic);
}
