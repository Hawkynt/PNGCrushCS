using System;
using System.Collections.Generic;
using System.IO;
using FileFormat.Codecs;
using FileFormat.Codecs.JpegXs;
using FileFormat.Core;
using Hawkynt.FileFormats.Video;

namespace FileFormat.JpegXsVideo;

/// <summary>Writes JPEG XS codestreams one after the other, as they come in packets.</summary>
/// <remarks>
/// Frame rate, colours and the order of fields have no place in such a file. Interlaced pictures are refused, for their
/// fields would come back as pictures of half the height; so is a single picture, which would come back as an image.
/// </remarks>
public sealed class JpegXsVideoWriter : IVideoContainerWriter<JpegXsVideoWriter> {

  private readonly ElementaryStreamMuxer _muxer;
  private int _pictures;

  private JpegXsVideoWriter(IReadOnlyList<MediaStreamInfo> streams, VideoMetadata metadata)
    => this._muxer = new(streams, metadata, "Raw JPEG XS video", JpegXsVideoDecoder.Accepts);

  public static string PrimaryExtension => ".jxs";
  public static string[] FileExtensions => [".jxs", ".jxsc"];

  public static JpegXsVideoWriter Create(IReadOnlyList<MediaStreamInfo> streams, VideoMetadata metadata) => new(streams, metadata);

  public void WritePacket(CodedPacket packet) {
    if (!packet.Data.IsEmpty) {
      var codestreams = JpegXsPicture.Split(packet.Data);
      if (codestreams.Length == 2)
        throw new NotSupportedException("Raw JPEG XS video cannot say that two codestreams are the fields of one picture; MPEG-TS and MXF can.");
      packet = packet with { Data = codestreams[0].Data };
      ++this._pictures;
    }

    this._muxer.WritePacket(packet);
  }

  public byte[] Finish()
    => this._pictures == 1 ? throw new InvalidDataException("Raw JPEG XS video of one picture is an image file; it needs two pictures at least.") : this._muxer.Finish();
}
