using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Haf;

/// <summary>Packet-copy muxer for Death Rally HAF. It does not encode compressed pictures.</summary>
/// <remarks>No external oracle has yet verified its output.</remarks>
public sealed class HafWriter : IVideoContainerWriter<HafWriter> {

  private readonly List<byte> _triggers = [];
  private readonly List<byte> _durations = [];
  private readonly MemoryStream _frames = new();
  private long _timestamp;
  private bool _finished;

  private HafWriter() { }

  public static string PrimaryExtension => ".haf";
  public static string[] FileExtensions => [".haf"];

  public static HafWriter Create(IReadOnlyList<MediaStreamInfo> streams, VideoMetadata metadata) {
    ArgumentNullException.ThrowIfNull(streams);
    ArgumentNullException.ThrowIfNull(metadata);
    if (streams.Count != 1)
      throw new NotSupportedException("HAF carries exactly one video stream; audio is external to HAF.");

    var stream = streams[0];
    if (stream.Index != 0 || stream.Kind != MediaStreamKind.Video
        || !stream.Codec.EqualsIgnoringCase(HafContainer.Codec)
        || stream.Width != HafContainer.Width || stream.Height != HafContainer.Height
        || stream.BitsPerPixel is not (0 or 8)
        || stream.TimeBase != new Rational(1, 70))
      throw new NotSupportedException("HAF needs stream zero with haf coding, 320x120 indexed video and a 1/70 time base.");

    if (!stream.ContainerPrivateData.IsEmpty || !stream.CodecPrivateData.IsEmpty)
      throw new NotSupportedException("HAF has no stream-private data fields.");

    return new();
  }

  public void WritePacket(CodedPacket packet) {
    if (this._finished)
      throw new InvalidOperationException("The HAF writer has already been finished.");
    if (this._durations.Count == ushort.MaxValue)
      throw new InvalidDataException("The HAF frame count exceeds 65535.");
    if (packet.StreamIndex != 0 || !packet.IsKeyFrame)
      throw new InvalidDataException("HAF accepts only independent frames of video stream zero.");
    if (packet.PresentationTimestamp != this._timestamp
        || (packet.DecodeTimestamp is { } dts && dts != this._timestamp)
        || packet.Duration is not { } duration || duration is < 0 or > byte.MaxValue)
      throw new InvalidDataException("HAF requires contiguous 1/70-second timestamps and unsigned byte durations.");
    if (packet.ContainerPrivateData.Length > 1)
      throw new InvalidDataException("An HAF packet's private data is at most one sound-trigger byte.");
    if (!HafContainer.IsFrameBody(packet.Data.Span))
      throw new InvalidDataException("Invalid HAF frame body or frame length.");

    Span<byte> size = stackalloc byte[2];
    BinaryPrimitives.WriteUInt16LittleEndian(size, (ushort)packet.Data.Length);
    this._frames.Write(size);
    this._frames.Write(packet.Data.Span);
    this._triggers.Add(packet.ContainerPrivateData.IsEmpty ? (byte)0 : packet.ContainerPrivateData.Span[0]);
    this._durations.Add((byte)duration);
    this._timestamp += duration;
  }

  public byte[] Finish() {
    if (this._finished)
      throw new InvalidOperationException("The HAF writer has already been finished.");
    if (this._durations.Count == 0)
      throw new InvalidDataException("HAF needs at least one frame.");

    this._finished = true;
    var count = this._durations.Count;
    var file = new byte[checked(2 + 2 * count + (int)this._frames.Length)];
    BinaryPrimitives.WriteUInt16LittleEndian(file, (ushort)count);
    this._triggers.CopyTo(file, 2);
    this._durations.CopyTo(file, 2 + count);
    this._frames.GetBuffer().AsSpan(0, (int)this._frames.Length).CopyTo(file.AsSpan(2 + 2 * count));
    this._frames.Dispose();
    return file;
  }
}
