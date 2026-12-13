using System;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;
using FileFormat.Mpeg4Video;

namespace FileFormat.Rt4;

/// <summary>Read-only, explicitly selected MPEG-4 Visual recovery for Panasonic WJ-RT416 DVR recordings.</summary>
/// <remarks>
/// MultimediaWiki identifies the video as MPEG-4; the vendor wrapper is not documented.
/// This reader only recovers a contiguous elementary stream following an opaque prefix.
/// It cannot identify RT4 by signature or interpret vendor metadata, audio, indexes, or recording
/// timestamps. Real device interoperability is unverified. See SPEC.md for the recovery contract.
/// </remarks>
public sealed class Rt4Container : IVideoContainerReader<Rt4Container> {

  private static ReadOnlySpan<byte> _StartCode => [0, 0, 1];
  private static ReadOnlySpan<byte> _VopStart => [0, 0, 1, 0xB6];

  private readonly Mpeg4VideoContainer _elementary;

  private Rt4Container(ReadOnlyMemory<byte> prefix, Mpeg4VideoContainer elementary) {
    this.OpaquePrefix = prefix;
    this._elementary = elementary;
  }

  /// <summary>Bytes preceding the recovered Visual stream; no vendor layout is assumed.</summary>
  public ReadOnlyMemory<byte> OpaquePrefix { get; }

  public static string PrimaryExtension => ".rt4";
  public static string[] FileExtensions => [".rt4"];

  /// <summary>No known native signature. An MPEG-4 start code is not an RT4 identifier.</summary>
  public static bool? MatchesSignature(ReadOnlySpan<byte> header) => false;

  public static Rt4Container FromSpan(ReadOnlySpan<byte> data) => _Open(data.ToArray());

  /// <summary>Recovers over the supplied array without copying it.</summary>
  public static Rt4Container FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return _Open(data);
  }

  public static Rt4Container FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    return FromBytes(File.ReadAllBytes(file.FullName));
  }

  public static IReadOnlyList<MediaStreamInfo> Streams(Rt4Container container) {
    ArgumentNullException.ThrowIfNull(container);
    return Mpeg4VideoContainer.Streams(container._elementary);
  }

  /// <summary>Walks recovered VOPs in coded order; the last packet may be incomplete.</summary>
  /// <exception cref="InvalidDataException">A VOP start code has fewer than two following bytes.</exception>
  public static IEnumerable<CodedPacket> ReadPackets(Rt4Container container) {
    ArgumentNullException.ThrowIfNull(container);
    foreach (var packet in Mpeg4VideoContainer.ReadPackets(container._elementary)) {
      if (!_HasVopHeader(packet.Data.Span))
        throw new InvalidDataException("RT4 recovery encountered a truncated MPEG-4 VOP header.");

      yield return packet;
    }
  }

  public static IEnumerable<CodedPacket> ReadPackets(Rt4Container container, int streamIndex)
    => streamIndex == 0 ? ReadPackets(container) : [];

  /// <summary>Only metadata recoverable from the MPEG-4 Visual stream, not DVR metadata.</summary>
  public static VideoMetadata Metadata(Rt4Container container) {
    ArgumentNullException.ThrowIfNull(container);
    return Mpeg4VideoContainer.Metadata(container._elementary);
  }

  private static Rt4Container _Open(ReadOnlyMemory<byte> data) {
    var span = data.Span;
    if (Mpeg4VideoReader.LooksLikeByteStream(span))
      throw new InvalidDataException("RT4 recovery requires an opaque prefix; this is a raw MPEG-4 stream.");

    // Keep preceding valid sequence/object configuration with the VOL. Never assume a vendor
    // header length or interpret a bare VOP as enough information to describe a stream.
    var candidate = -1;
    var position = 0;
    while (position <= span.Length - 4) {
      var relative = span[position..].IndexOf(_StartCode);
      if (relative < 0 || relative > span.Length - position - 4)
        break;

      var start = position + relative;
      var code = span[start + 3];
      position = start + 4;
      if (code is >= 0x20 and <= 0x2F) {
        if (!Mpeg4VideoReader.LooksLikeByteStream(span[start..])) {
          candidate = -1;
          continue;
        }

        var offset = candidate >= 0 ? candidate : start;
        if (offset == 0 || span[position..].IndexOf(_VopStart) < 0)
          break;

        var elementary = Mpeg4VideoReader.FromMemory(data[offset..]);
        var stream = Mpeg4VideoContainer.Streams(elementary)[0];
        if (stream.Width > 0 && stream.Height > 0)
          return new(data[..offset], elementary);

        candidate = -1;
      } else if (code is 0xB0 or 0xB5 or <= 0x1F) {
        if (candidate < 0 && Mpeg4VideoReader.LooksLikeByteStream(span[start..]))
          candidate = start;
      } else if (code is not (0xB2 or 0xB3)) {
        candidate = -1;
      }
    }

    throw new InvalidDataException("RT4 recovery found no configured rectangular MPEG-4 Visual stream after an opaque prefix.");
  }

  private static bool _HasVopHeader(ReadOnlySpan<byte> packet) {
    var start = packet.IndexOf(_VopStart);
    return start >= 0 && packet.Length - start >= 6;
  }
}
