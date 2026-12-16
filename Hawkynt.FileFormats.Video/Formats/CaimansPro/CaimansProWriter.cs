using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FileFormat.Codecs;
using FileFormat.Core;

namespace FileFormat.CaimansPro;

/// <summary>Writes Caimans Pro packets into a caller-supplied, fixed-layout cartridge.</summary>
/// <remarks>Preserves the original seek table, terminal record and executable prefix.
/// Replacement pictures must occupy their original extents; resizing Pro chunks is unsupported.</remarks>
public sealed class CaimansProWriter : IVideoContainerWriter<CaimansProWriter> {

  private readonly byte[] _rom;
  private readonly int _videoIndex;
  private readonly int _audioIndex;
  private readonly int _width;
  private readonly int _height;
  private readonly IEnumerator<CodedPacket> _original;
  private readonly CaimansProVideoDecoder _syntax;
  private bool _hasOriginal;
  private int _audioPosition = CaimansProContainer.AudioOffset;

  private CaimansProWriter(IReadOnlyList<MediaStreamInfo> streams) {
    ArgumentNullException.ThrowIfNull(streams);
    if (streams.Count != 2)
      throw new NotSupportedException("Caimans Pro mux requires the original video and audio streams.");
    var video = streams.SingleOrDefault(s => s.Kind == MediaStreamKind.Video);
    var audio = streams.SingleOrDefault(s => s.Kind == MediaStreamKind.Audio);
    if (video == null || audio == null || video.Index == audio.Index
      || !CaimansProVideoDecoder.Accepts(video) || audio.CodecId != "caimans22_audio"
      || audio.SampleRate != 7884 || audio.Channels != 1 || audio.BitsPerSample != 4
      || audio.TimeBase != new Rational(2128, 16777216)
      || video.TimeBase != new Rational(256 * 0x1555, 16777216))
      throw new NotSupportedException("Caimans Pro mux requires the original stream identities and timing.");

    var template = CaimansProContainer.FromBytes(CaimansProContainer.Template(video));
    var originalStream = CaimansProContainer.Streams(template)[0];
    if (video.Width != originalStream.Width || video.Height != originalStream.Height)
      throw new NotSupportedException("Caimans Pro mux cannot change the template geometry.");

    this._rom = CaimansProContainer.Template(video);
    this._videoIndex = video.Index;
    this._audioIndex = audio.Index;
    this._width = video.Width;
    this._height = video.Height;
    this._syntax = CaimansProVideoDecoder.Create(originalStream);
    this._original = CaimansProContainer.ReadPackets(template, 0).GetEnumerator();
    this._hasOriginal = this._original.MoveNext();
  }

  public static string PrimaryExtension => ".gba";
  public static string[] FileExtensions => [".gba"];

  public static CaimansProWriter Create(IReadOnlyList<MediaStreamInfo> streams, VideoMetadata metadata)
    => new(streams);

  public void WritePacket(CodedPacket packet) {
    if (packet.StreamIndex == this._audioIndex) {
      if (packet.Data.Length > this._rom.Length - this._audioPosition)
        throw new InvalidDataException("Caimans Pro audio exceeds the template capacity.");
      packet.Data.Span.CopyTo(this._rom.AsSpan(this._audioPosition));
      this._audioPosition += packet.Data.Length;
      return;
    }
    if (packet.StreamIndex != this._videoIndex || !this._hasOriginal)
      throw new InvalidDataException("Unexpected Caimans Pro picture or stream.");
    var original = this._original.Current;
    if (packet.Data.Length != original.Data.Length)
      throw new NotSupportedException("Caimans Pro cannot resize a template picture or video chunk.");
    var position = BinaryPrimitives.ReadInt32LittleEndian(original.ContainerPrivateData.Span);
    if (!packet.ContainerPrivateData.IsEmpty && !packet.ContainerPrivateData.Span.SequenceEqual(original.ContainerPrivateData.Span))
      throw new InvalidDataException("Caimans Pro picture belongs to a different template position.");

    var picture = this._syntax.MeasurePicture(packet.Data.Span);
    if (picture.Length != original.Data.Length || picture.IsKeyFrame != original.IsKeyFrame
      || (!packet.Data.Span.SequenceEqual(original.Data.Span) && (picture.Width != this._width || picture.Height != this._height)))
      throw new NotSupportedException("Caimans Pro replacement must preserve picture extent, key status and geometry.");
    packet.Data.Span.CopyTo(this._rom.AsSpan(position));
    this._hasOriginal = this._original.MoveNext();
  }

  public byte[] Finish() {
    if (this._hasOriginal || this._audioPosition != this._rom.Length)
      throw new InvalidDataException("Caimans Pro mux requires every original picture and audio byte.");
    return (byte[])this._rom.Clone();
  }
}
