using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Defcon5;

/// <summary>Reassembles Defcon 5 VID compound records without interpreting their payloads.</summary>
/// <remarks>No external tool has verified this provisional framing writer.</remarks>
[VerifiedBy()]
public sealed class Defcon5Writer : IVideoContainerWriter<Defcon5Writer> {

  private readonly byte[] _prefix;
  private readonly List<byte[]> _records = [];
  private long _totalLength;
  private bool _finished;

  private Defcon5Writer(byte[] prefix) {
    this._prefix = prefix;
    this._totalLength = prefix.Length;
  }

  public static string PrimaryExtension => ".vid";
  public static string[] FileExtensions => [".vid"];

  public static Defcon5Writer Create(IReadOnlyList<MediaStreamInfo> streams, VideoMetadata metadata) {
    ArgumentNullException.ThrowIfNull(streams);
    ArgumentNullException.ThrowIfNull(metadata);
    if (streams.Count != 1 || streams[0].Index != 0 || streams[0].Kind != MediaStreamKind.Data
        || streams[0].CodecId != "defcon5-frame" || streams[0].Codec.Value != 0)
      throw new NotSupportedException("Defcon 5 VID only accepts its original compound frame stream.");

    if (!metadata.IsEmpty)
      throw new NotSupportedException("Defcon 5 VID does not carry independent descriptive metadata.");

    var stream = streams[0];
    if (stream.TimeBase.IsKnown || stream.FrameRate.IsKnown || stream.Language != null || stream.Name != null
        || !stream.CodecPrivateData.IsEmpty || stream.Handler.Value != 0 || stream.SampleRate != 0
        || stream.Channels != 0 || stream.BitsPerSample != 0 || stream.BitsPerPixel != 0)
      throw new NotSupportedException("Defcon 5 VID cannot represent the additional stream fields.");

    var prefix = stream.ContainerPrivateData.ToArray();
    var (length, _, width, height) = Defcon5Container.ReadPrefix(prefix);
    if (length != prefix.Length || width != stream.Width || height != stream.Height)
      throw new InvalidDataException("Defcon 5 VID stream geometry or original header does not agree.");

    return new(prefix);
  }

  public void WritePacket(CodedPacket packet) {
    if (this._finished)
      throw new InvalidOperationException("Defcon 5 VID writer is already finished.");
    if (packet.StreamIndex != 0 || packet.PresentationTimestamp != null || packet.DecodeTimestamp != null
        || packet.Duration != null || packet.IsKeyFrame || packet.FragmentOffsets != null || !packet.ContainerPrivateData.IsEmpty)
      throw new NotSupportedException("Defcon 5 VID accepts only unsplit, untimed compound frame records.");
    if (packet.Data.Length is < 1 or > ushort.MaxValue || this._records.Count == ushort.MaxValue)
      throw new InvalidDataException("Defcon 5 VID frame count and record lengths must fit in 16 bits.");

    var minimumAudioBytes = 2 * BinaryPrimitives.ReadUInt16LittleEndian(this._prefix.AsSpan(6));
    if (packet.Data.Length < minimumAudioBytes)
      throw new InvalidDataException("Defcon 5 VID frame record cannot hold its declared channel chunks.");

    var newLength = this._totalLength + 2 + packet.Data.Length;
    if (newLength > Array.MaxLength)
      throw new InvalidDataException("Defcon 5 VID output is too large for a managed byte array.");

    this._records.Add(packet.Data.ToArray());
    this._totalLength = newLength;
  }

  public byte[] Finish() {
    if (this._finished)
      throw new InvalidOperationException("Defcon 5 VID writer is already finished.");
    if (this._records.Count == 0)
      throw new InvalidDataException("Defcon 5 VID requires at least one frame record.");

    var output = new byte[(int)this._totalLength];
    this._prefix.CopyTo(output, 0);
    BinaryPrimitives.WriteUInt16LittleEndian(output, (ushort)this._records.Count);
    var tablePosition = this._prefix.Length;
    var recordPosition = tablePosition + this._records.Count * 2;
    foreach (var record in this._records) {
      BinaryPrimitives.WriteUInt16LittleEndian(output.AsSpan(tablePosition), (ushort)record.Length);
      tablePosition += 2;
      record.CopyTo(output, recordPosition);
      recordPosition += record.Length;
    }

    this._finished = true;
    return output;
  }
}
