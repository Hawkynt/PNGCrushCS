using System;
using System.IO;
using FileFormat.Core;
using Hawkynt.FileFormats.Video;

namespace FileFormat.Codecs;

/// <summary>
/// Decodes Giga Link Video Codec (<c>glcc</c>) streams: every packet is a reference to one frame
/// in an external media file, and the frame is decoded by the codec of the video it refers to.
/// </summary>
/// <remarks>
/// <b>What the codec is.</b> Giga Link AV Capture recorded DV over IEEE 1394 into media files of its
/// own (<c>*.glm</c>, listed with GUIDs in catalog files) and wrote an AVI whose video stream holds a
/// twenty-eight-byte <see cref="GlccReference"/> per frame, so that the AVI stays small while the
/// capture outgrows the 2 and 4 GB AVI limits. The stream format carries the referenced video's
/// media type (<see cref="GlccStreamFormat"/>). The vendor's driver resolves a reference through the
/// catalogs, reads the bytes and hands them to whichever decoder takes that media type; this
/// decoder does the same with the codecs this package registers.
/// <para/>
/// <b>What refuses, by name.</b> A stream format that does not hold the referenced media type; a
/// referenced video no registered codec decodes; a packet shorter than a reference; and, when the
/// decoder was built without a <see cref="GlccMediaLibrary"/> (as the registry builds it), every
/// packet — the pictures are not in the AVI, and without the media files there is nothing to decode.
/// A reference to a media file the library does not list, or past the end of one, refuses as well.
/// An empty packet is a dropped frame and yields no picture.
/// </remarks>
public sealed class GlccVideoDecoder : IVideoCodecDecoder<GlccVideoDecoder> {

  private readonly MediaStreamInfo _stream;
  private readonly GlccMediaLibrary? _media;
  private readonly IVideoFrameDecoder _inner;

  private GlccVideoDecoder(MediaStreamInfo stream, GlccMediaLibrary? media, IVideoFrameDecoder inner, GlccStreamFormat format) {
    this._stream = stream;
    this._media = media;
    this._inner = inner;
    this.Format = format;
  }

  public static string CodecName => "Giga Link Video Codec (GLCC)";

  /// <summary>The referenced video's media type, as the stream format states it.</summary>
  public GlccStreamFormat Format { get; }

  public static bool Accepts(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    return stream.Kind == MediaStreamKind.Video && stream.Codec.EqualsIgnoringCase(GlccStreamFormat.Tag);
  }

  /// <summary>Builds a decoder with no media files: it reads the stream format, and refuses every packet.</summary>
  public static GlccVideoDecoder Create(MediaStreamInfo stream) => Create(stream, null);

  /// <summary>Builds a decoder that resolves references through <paramref name="media"/>.</summary>
  public static GlccVideoDecoder Create(MediaStreamInfo stream, GlccMediaLibrary? media) {
    ArgumentNullException.ThrowIfNull(stream);
    if (stream.Kind != MediaStreamKind.Video)
      throw new NotSupportedException("The Giga Link Video Codec can only decode a video stream.");

    var format = GlccStreamFormat.Parse(stream.CodecPrivateData.Span);
    var inner = format.DescribeInner(stream);
    IVideoFrameDecoder decoder;
    try {
      decoder = VideoFormatRegistry.CreateDecoder(inner);
    } catch (NotSupportedException e) {
      throw new NotSupportedException(
        $"GLCC stream {stream.Index} refers to video coded as '{inner.Codec}', which no registered codec decodes.", e);
    }

    return new(stream, media, decoder, format);
  }

  public bool TryDecode(CodedPacket packet, out RawImage frame) {
    if (packet.Data.IsEmpty) {
      frame = null!;
      return false;
    }

    var reference = GlccReference.Parse(packet.Data.Span);
    if (this._media == null)
      throw new NotSupportedException(
        $"GLCC stream {this._stream.Index}'s packets are references into external media file {reference.MediaFile:B}; "
        + "the pictures are not in the container, and no GLCC media library was given to resolve them.");

    var bytes = this._media.Read(reference);
    return this._inner.TryDecode(packet with { Data = bytes }, out frame);
  }

  public System.Collections.Generic.IEnumerable<RawImage> Flush() => this._inner.Flush();
}
