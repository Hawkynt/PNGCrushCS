using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>
/// Writes video as the Giga Link capture program stores it: the coded frames go into an external
/// media file, and the stream carries a reference per frame.
/// </summary>
/// <remarks>
/// This is a writer for the reference layer, not a picture encoder: the frames are coded by
/// whichever encoder produced the inner packets, and only a reader that can resolve
/// the media file and decode that codec gets pictures back. The vendor's capture program fills the
/// media file with DV and marks every reference a key frame; this writer keeps the inner packets'
/// own key-frame flags, so references to temporally coded video seek correctly. The media file's
/// GUID, its file name and a catalog listing it are the caller's to place: see
/// <see cref="GlccMediaLibrary.FormatCatalogLine"/>.
/// </remarks>
public static class GlccReferenceWriter {

  /// <summary>A written reference stream: the AVI-side stream and packets, and the media file's bytes.</summary>
  public sealed record Result(MediaStreamInfo Stream, IReadOnlyList<CodedPacket> References, byte[] MediaFile);

  /// <summary>Moves <paramref name="innerPackets"/> into a media file and references them.</summary>
  /// <param name="inner">The coded video's stream; its <c>CodecPrivateData</c> must start with a <c>BITMAPINFOHEADER</c>.</param>
  /// <param name="innerPackets">The coded frames, in decode order.</param>
  /// <param name="mediaFile">The GUID the references and the catalog name the media file by.</param>
  public static Result Write(MediaStreamInfo inner, IEnumerable<CodedPacket> innerPackets, Guid mediaFile) {
    ArgumentNullException.ThrowIfNull(inner);
    ArgumentNullException.ThrowIfNull(innerPackets);
    if (inner.CodecPrivateData.Length < GlccStreamFormat.BitmapInfoHeaderSize)
      throw new NotSupportedException(
        "GLCC references need the referenced video's BITMAPINFOHEADER; the inner stream carries none.");

    using var media = new MemoryStream();
    var references = new List<CodedPacket>();
    var temporal = false;
    uint shortest = uint.MaxValue;
    foreach (var packet in innerPackets) {
      var reference = new GlccReference(mediaFile, (ulong)media.Length, (uint)packet.Data.Length);
      media.Write(packet.Data.Span);
      references.Add(packet with { StreamIndex = inner.Index, Data = reference.ToArray() });
      temporal |= !packet.IsKeyFrame;
      shortest = Math.Min(shortest, (uint)packet.Data.Length);
    }

    // The vendor's decoder refuses a frame shorter than the referenced header's biSizeImage, so a
    // size larger than the shortest frame is dropped to nought, which a compressed format allows.
    var innerFormat = inner.CodecPrivateData.ToArray();
    if (BinaryPrimitives.ReadUInt32LittleEndian(innerFormat.AsSpan(20)) > shortest)
      BinaryPrimitives.WriteUInt32LittleEndian(innerFormat.AsSpan(20), 0);

    var rate = inner.FrameRate;
    var timePerFrame = rate.IsKnown ? (long)Math.Round(10_000_000.0 / rate.ToDouble()) : 0;
    var format = GlccStreamFormat.Build(innerFormat, temporal, timePerFrame);

    var stream = new MediaStreamInfo {
      Index = inner.Index,
      Kind = MediaStreamKind.Video,
      Codec = GlccStreamFormat.Tag,
      Handler = GlccStreamFormat.Tag,
      Width = inner.Width,
      Height = inner.Height,
      BitsPerPixel = inner.BitsPerPixel,
      TimeBase = inner.TimeBase,
      FrameRate = inner.FrameRate,
      DeclaredFrameCount = inner.DeclaredFrameCount,
      CodecPrivateData = format,
      Language = inner.Language,
      Name = inner.Name,
    };
    return new(stream, references, media.ToArray());
  }
}
