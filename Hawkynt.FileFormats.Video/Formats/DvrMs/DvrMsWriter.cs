using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using FileFormat.Asf;
using FileFormat.Codecs;
using FileFormat.Core;

namespace FileFormat.DvrMs;

/// <summary>Writes MPEG-2 recordings using the ASF writer's native Stream Buffer Engine declarations.</summary>
/// <remarks>New recordings carry the native DVR video tag; an existing embedded audio declaration
/// is preserved. MPEG-2, MP2 and AC-3 packet bytes are not re-encoded.</remarks>
[VerifiedBy(ConformanceOracle.FFmpeg)]
public sealed class DvrMsWriter : IVideoContainerWriter<DvrMsWriter> {

  private readonly AsfWriter _asf;

  private DvrMsWriter(AsfWriter asf) => this._asf = asf;

  public static string PrimaryExtension => ".dvr-ms";
  public static string[] FileExtensions => [".dvr-ms"];

  public static DvrMsWriter Create(IReadOnlyList<MediaStreamInfo> streams, VideoMetadata metadata) {
    ArgumentNullException.ThrowIfNull(streams);
    var normalized = new MediaStreamInfo[streams.Count];
    var native = false;
    for (var i = 0; i < streams.Count; ++i) {
      var stream = streams[i];
      switch (stream.Kind) {
        case MediaStreamKind.Video:
          if (!Mpeg2VideoDecoder.Accepts(stream))
            throw new NotSupportedException($"DVR-MS cannot carry video codec {stream.Codec} ({stream.CodecId}).");
          normalized[i] = _NativeVideo(stream);
          native = true;
          break;
        case MediaStreamKind.Audio:
          if (stream.Codec.Value is not (0x0050 or 0x2000))
            throw new NotSupportedException($"DVR-MS cannot carry audio codec {stream.Codec} ({stream.CodecId}).");
          normalized[i] = stream;
          native |= DvrMsAttributes.IsEmbeddedAudio(stream);
          break;
        default:
          normalized[i] = stream;
          break;
      }
    }

    if (!native)
      throw new NotSupportedException("DVR-MS audio-only authoring requires an existing SBE embedded audio declaration.");

    return new(AsfWriter.Create(normalized, metadata));
  }

  private static MediaStreamInfo _NativeVideo(MediaStreamInfo stream) {
    var tag = CodecTag.FromCharacters("DVR ");
    if (stream.Codec == tag)
      return stream;

    var format = stream.CodecPrivateData;
    // A BITMAPINFOHEADER's compression is the wire codec tag; update it as well as the
    // public description. Other codec-private layouts are left to ASF's existing validation.
    if (format.Length >= 40) {
      var size = BinaryPrimitives.ReadUInt32LittleEndian(format.Span);
      if (size >= 40 && size <= (uint)format.Length) {
        var bitmap = format.ToArray();
        BinaryPrimitives.WriteUInt32LittleEndian(bitmap.AsSpan(16), tag.Value);
        format = bitmap;
      }
    }

    return new() {
      Index = stream.Index, Kind = stream.Kind, Codec = tag, Handler = tag, CodecId = stream.CodecId,
      TimeBase = stream.TimeBase, FrameRate = stream.FrameRate, DeclaredFrameCount = stream.DeclaredFrameCount,
      Width = stream.Width, Height = stream.Height, BitsPerPixel = stream.BitsPerPixel,
      SampleRate = stream.SampleRate, Channels = stream.Channels, BitsPerSample = stream.BitsPerSample,
      CodecPrivateData = format, ContainerPrivateData = stream.ContainerPrivateData,
      Language = stream.Language, Name = stream.Name,
    };
  }

  public void WritePacket(CodedPacket packet) => this._asf.WritePacket(packet);
  public byte[] Finish() => this._asf.Finish();
}
