using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Hnm;

/// <summary>Copies existing coded HNM0 or HNM1 packets into their original record layout.</summary>
/// <remarks>No external tool has yet verified this writer. It does not encode new pictures or audio.</remarks>
[VerifiedBy(ConformanceOracle.None)]
public sealed class HnmWriter : IVideoContainerWriter<HnmWriter> {

  private readonly MediaStreamInfo _video;
  private readonly bool _versionOne;
  private readonly bool _hasSound;
  private readonly bool _terminal;
  private readonly int _headerSize;
  private readonly MemoryStream _records = new();
  private readonly List<uint> _offsets = [0];
  private readonly List<byte[]> _pendingSound = [];
  private int _pendingSoundSize;
  private bool _finished;

  private HnmWriter(IReadOnlyList<MediaStreamInfo> streams) {
    ArgumentNullException.ThrowIfNull(streams);
    if (streams.Count is < 1 or > 2 || streams[0].Index != 0 || streams[0].Kind != MediaStreamKind.Video)
      throw new NotSupportedException("Cryo HNM requires video stream zero and at most one VOC audio stream.");

    this._video = streams[0];
    this._versionOne = this._video.Codec == HnmContainer.Hnm1;
    if (!this._versionOne && this._video.Codec != HnmContainer.Hnm0)
      throw new NotSupportedException($"Cryo HNM cannot store video codec {this._video.Codec}.");
    if (this._video.Width != 320 || this._video.Height != 200 || this._video.BitsPerPixel != 8)
      throw new NotSupportedException("Early Cryo HNM uses an indexed 320x200 viewport.");

    this._hasSound = streams.Count == 2;
    if (this._hasSound && (!this._versionOne || streams[1].Index != 1
        || streams[1].Kind != MediaStreamKind.Audio || streams[1].Codec != HnmContainer.Voc))
      throw new NotSupportedException("Only HNM1 carries VOC sound fragments.");

    var palette = this._video.CodecPrivateData.Span;
    var paletteLength = HnmContainer.PaletteLength(palette, this._versionOne);
    var privateData = this._video.ContainerPrivateData.Span;
    if (this._versionOne) {
      if (privateData.Length != 2 || paletteLength != palette.Length)
        throw new NotSupportedException("HNM1 packet copy needs the original header size and initial palette.");
      this._headerSize = BinaryPrimitives.ReadUInt16LittleEndian(privateData);
      if (this._headerSize < 12 || palette.Length > this._headerSize - 10)
        throw new NotSupportedException("The HNM1 header cannot hold its palette and index.");
    } else {
      this._headerSize = checked(palette.Length + 2);
      if (this._headerSize > ushort.MaxValue)
        throw new NotSupportedException("The HNM0 initial palette record exceeds sixteen bits.");
      if (!privateData.IsEmpty && (privateData.Length != 2 || BinaryPrimitives.ReadUInt16LittleEndian(privateData) != 0))
        throw new NotSupportedException("HNM0 has no stream-private data except its optional zero terminator.");
      this._terminal = !privateData.IsEmpty;
    }
  }

  public static string PrimaryExtension => ".hnm";
  public static string[] FileExtensions => [".hnm"];

  public static HnmWriter Create(IReadOnlyList<MediaStreamInfo> streams, VideoMetadata metadata) {
    ArgumentNullException.ThrowIfNull(metadata);
    return new(streams);
  }

  public void WritePacket(CodedPacket packet) {
    if (this._finished)
      throw new InvalidOperationException("The HNM writer has already been finished.");
    if (packet.StreamIndex == 1 && this._hasSound) {
      if (!packet.ContainerPrivateData.IsEmpty || packet.Data.Length > ushort.MaxValue - 4 - this._pendingSoundSize)
        throw new InvalidDataException("The pending HNM1 VOC fragments cannot fit in a superchunk.");
      this._pendingSound.Add(packet.Data.ToArray());
      this._pendingSoundSize += packet.Data.Length + 4;
      return;
    }
    if (packet.StreamIndex != 0)
      throw new InvalidDataException($"HNM cannot write packet stream {packet.StreamIndex}.");

    var prefix = packet.ContainerPrivateData.Span;
    var data = packet.Data.Span;
    var size = 2L + prefix.Length + data.Length;
    if ((data.Length < 4 && !(this._versionOne && data.IsEmpty)) || size > ushort.MaxValue)
      throw new InvalidDataException("An HNM frame record must have a complete header and fit in sixteen bits.");

    if (this._versionOne) {
      if (!data.IsEmpty && (BinaryPrimitives.ReadUInt16LittleEndian(data) & 0x7000) != 0)
        throw new InvalidDataException("An HNM1 video record must follow all typed chunks.");
      // Validate the typed prefix and match each sound fragment against the separate audio stream.
      var audio = 0;
      if (HnmContainer.IsRmPlaceholder(prefix) && !data.IsEmpty)
        throw new InvalidDataException("An HNM1 RM placeholder has no video record.");
      for (var at = 0; at < prefix.Length;) {
        if (prefix.Length - at < 4)
          throw new InvalidDataException("An HNM1 typed chunk header is truncated.");
        var tag = BinaryPrimitives.ReadUInt16LittleEndian(prefix[at..]);
        var chunkSize = HnmContainer.TypedChunkLength(prefix, at);
        if ((tag & 0x7000) == 0 || chunkSize < 4 || chunkSize > prefix.Length - at)
          throw new InvalidDataException("An HNM1 typed chunk is invalid.");
        var payload = prefix.Slice(at + 4, chunkSize - 4);
        if (tag == 0x6C70)
          HnmContainer.ValidatePaletteUpdate(payload);
        if (tag == HnmContainer.SoundTag) {
          if (audio == this._pendingSound.Count || !payload.SequenceEqual(this._pendingSound[audio]))
            throw new InvalidDataException("HNM1 audio packets must match the frame's stored VOC fragments.");
          ++audio;
        }
        at += chunkSize;
      }
      if (audio != this._pendingSound.Count)
        throw new InvalidDataException("HNM1 has audio without a matching sd chunk.");
      if (this._video.CodecPrivateData.Length + 2L + 4L * (this._offsets.Count + 1) > this._headerSize)
        throw new InvalidDataException("The HNM1 header cannot hold another frame offset.");
    } else if (!prefix.IsEmpty)
      throw new NotSupportedException("HNM0 frame records do not have a typed chunk prefix.");

    Span<byte> length = stackalloc byte[2];
    BinaryPrimitives.WriteUInt16LittleEndian(length, (ushort)size);
    this._records.Write(length);
    this._records.Write(prefix);
    this._records.Write(data);
    if (this._versionOne)
      this._offsets.Add(checked((uint)this._records.Length));
    this._pendingSound.Clear();
    this._pendingSoundSize = 0;
  }

  public byte[] Finish() {
    if (this._finished)
      throw new InvalidOperationException("The HNM writer has already been finished.");
    if (this._pendingSound.Count != 0)
      throw new InvalidDataException("HNM1 ends with audio not associated with a video record.");
    if (this._versionOne && this._offsets.Count < 2)
      throw new InvalidDataException("HNM1 needs at least one superchunk.");

    this._finished = true;
    var result = new byte[checked(this._headerSize + (int)this._records.Length + (this._terminal ? 2 : 0))];
    var header = result.AsSpan(0, this._headerSize);
    BinaryPrimitives.WriteUInt16LittleEndian(header, (ushort)this._headerSize);
    this._video.CodecPrivateData.Span.CopyTo(header[2..]);
    if (this._versionOne) {
      var indexAt = header.Length - this._offsets.Count * 4;
      header[(2 + this._video.CodecPrivateData.Length)..indexAt].Fill(0xFF);
      for (var i = 0; i < this._offsets.Count; ++i)
        BinaryPrimitives.WriteUInt32LittleEndian(header[(indexAt + i * 4)..], this._offsets[i]);
    }
    this._records.GetBuffer().AsSpan(0, (int)this._records.Length).CopyTo(result.AsSpan(this._headerSize));
    return result;
  }
}
