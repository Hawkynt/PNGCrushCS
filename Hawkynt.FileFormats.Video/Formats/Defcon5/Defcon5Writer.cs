using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Defcon5;

/// <summary>Reassembles Defcon 5 VID from its original coded picture and opaque audio packets.</summary>
/// <remarks>No external tool has verified this provisional packet-copy writer.</remarks>
[VerifiedBy()]
public sealed class Defcon5Writer : IVideoContainerWriter<Defcon5Writer> {

  private readonly byte[] _prefix;
  private readonly int _audioBytes;
  private readonly List<byte[]> _records = [];
  private byte[]? _pendingAudio;
  private long _totalLength;
  private bool _finished;

  private Defcon5Writer(byte[] prefix, int audioBytes) {
    this._prefix = prefix;
    this._audioBytes = audioBytes;
    this._totalLength = prefix.Length;
  }

  public static string PrimaryExtension => ".vid";
  public static string[] FileExtensions => [".vid"];

  public static Defcon5Writer Create(IReadOnlyList<MediaStreamInfo> streams, VideoMetadata metadata) {
    ArgumentNullException.ThrowIfNull(streams);
    ArgumentNullException.ThrowIfNull(metadata);
    if (streams.Count is < 1 or > 2 || streams[0].Index != 0 || streams[0].Kind != MediaStreamKind.Video
        || streams[0].CodecId != "defcon5" || streams[0].Codec.Value != 0)
      throw new NotSupportedException("Defcon 5 VID only accepts its original coded video and optional audio stream.");

    if (!metadata.IsEmpty)
      throw new NotSupportedException("Defcon 5 VID does not carry independent descriptive metadata.");

    var video = streams[0];
    _CheckCommon(video);
    if (video.SampleRate != 0 || video.Channels != 0 || video.BitsPerSample != 0 || video.BitsPerPixel != 8)
      throw new NotSupportedException("Defcon 5 VID requires indexed eight-bit video.");

    var prefix = video.ContainerPrivateData.ToArray();
    var (length, _, width, height, audioBytes) = Defcon5Container.ReadPrefix(prefix);
    if (length != prefix.Length || width != video.Width || height != video.Height
        || !video.CodecPrivateData.Span.SequenceEqual(prefix.AsSpan(12)))
      throw new InvalidDataException("Defcon 5 VID stream geometry or original header does not agree.");

    if (streams.Count != (audioBytes == 0 ? 1 : 2))
      throw new NotSupportedException("Defcon 5 VID audio presence must agree with the original header.");
    if (audioBytes != 0) {
      var audio = streams[1];
      _CheckCommon(audio);
      if (audio.Index != 1 || audio.Kind != MediaStreamKind.Audio || audio.CodecId != "defcon5-audio"
          || audio.Codec.Value != 0 || audio.Channels != 2 || audio.SampleRate != 0 || audio.BitsPerSample != 0
          || audio.Width != 0 || audio.Height != 0 || audio.BitsPerPixel != 0 || !audio.CodecPrivateData.IsEmpty
          || !audio.ContainerPrivateData.IsEmpty || audio.DeclaredFrameCount != null)
        throw new NotSupportedException("Defcon 5 VID requires its original opaque stereo audio packets.");
    }

    return new(prefix, audioBytes);
  }

  private static void _CheckCommon(MediaStreamInfo stream) {
    if (stream.TimeBase.IsKnown || stream.FrameRate.IsKnown || stream.Language != null || stream.Name != null
        || stream.Handler.Value != 0)
      throw new NotSupportedException("Defcon 5 VID cannot represent the additional stream fields.");
  }

  public void WritePacket(CodedPacket packet) {
    if (this._finished)
      throw new InvalidOperationException("Defcon 5 VID writer is already finished.");
    if (packet.PresentationTimestamp != null || packet.DecodeTimestamp != null || packet.Duration != null
        || packet.FragmentOffsets != null || !packet.ContainerPrivateData.IsEmpty)
      throw new NotSupportedException("Defcon 5 VID accepts only unsplit, untimed packets.");

    if (packet.StreamIndex == 1) {
      if (this._audioBytes == 0 || packet.Data.Length != this._audioBytes || this._pendingAudio != null)
        throw new InvalidDataException("Defcon 5 VID requires exactly one fixed-size audio packet per frame.");
      this._pendingAudio = packet.Data.ToArray();
      return;
    }

    if (packet.StreamIndex != 0)
      throw new NotSupportedException("Defcon 5 VID cannot represent the additional packet stream.");

    var recordLength = (long)packet.Data.Length + this._audioBytes;
    if (recordLength is < 5 or > ushort.MaxValue || this._records.Count == ushort.MaxValue)
      throw new InvalidDataException("Defcon 5 VID frame count and record lengths must fit in 16 bits.");
    if (this._audioBytes != 0 && this._pendingAudio == null)
      throw new InvalidDataException("Defcon 5 VID video packet is missing its preceding audio packet.");

    var paletteLength = Defcon5Picture.ReadPaletteLength(packet.Data.Span);
    if (paletteLength == packet.Data.Length)
      throw new InvalidDataException("Defcon 5 VID video packet is missing its picture payload.");

    var newLength = this._totalLength + 2 + recordLength;
    if (newLength > Array.MaxLength)
      throw new InvalidDataException("Defcon 5 VID output is too large for a managed byte array.");

    var record = new byte[(int)recordLength];
    packet.Data.Span[..paletteLength].CopyTo(record);
    if (this._pendingAudio != null)
      this._pendingAudio.CopyTo(record, paletteLength);
    packet.Data.Span[paletteLength..].CopyTo(record.AsSpan(paletteLength + this._audioBytes));
    this._records.Add(record);
    this._pendingAudio = null;
    this._totalLength = newLength;
  }

  public byte[] Finish() {
    if (this._finished)
      throw new InvalidOperationException("Defcon 5 VID writer is already finished.");
    if (this._records.Count == 0 || this._pendingAudio != null)
      throw new InvalidDataException("Defcon 5 VID requires complete frames with no orphan audio packet.");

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
