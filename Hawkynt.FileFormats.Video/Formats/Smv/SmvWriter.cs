using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using FileFormat.Codecs;
using FileFormat.Core;

namespace FileFormat.Smv;

/// <summary>Writes a WAVE prefix and fixed-size SigmaTel JPEG blocks.</summary>
// No VerifiedBy claim until the external oracle test has run successfully.
public sealed class SmvWriter : IVideoContainerWriter<SmvWriter> {

  private readonly MediaStreamInfo _video;
  private readonly MediaStreamInfo? _audio;
  private readonly int _group;
  private readonly int _fps;
  private readonly List<ReadOnlyMemory<byte>> _blocks = [];
  private readonly MemoryStream _audioData = new();
  private int _count;
  private int _blockSize;
  private bool _finished;

  private SmvWriter(IReadOnlyList<MediaStreamInfo> streams, VideoMetadata metadata) {
    ArgumentNullException.ThrowIfNull(streams);
    MediaStreamInfo? video = null;
    foreach (var stream in streams) {
      if (SmvVideoDecoder.Accepts(stream) && video == null)
        video = stream;
      else if (stream.Kind == MediaStreamKind.Audio && this._audio == null)
        this._audio = stream;
      else
        throw new NotSupportedException("SMV requires one SMV JPEG video stream and at most one WAVE audio stream.");
    }
    this._video = video ?? throw new NotSupportedException("SMV requires a SMV JPEG video stream.");
    if (this._audio != null && (this._audio.Index == this._video.Index || this._audio.CodecPrivateData.Length < 16))
      throw new NotSupportedException("SMV audio requires a distinct stream index and WAVEFORMATEX bytes.");
    this._group = SmvJpegLayout.GroupSize(this._video);
    var rate = this._video.FrameRate;
    if (rate.Numerator <= 0 || rate.Denominator <= 0 || rate.Numerator % rate.Denominator != 0
        || rate.Numerator / rate.Denominator > SmvJpegLayout.MaxU24)
      throw new NotSupportedException("SMV requires a positive integer frame rate.");
    this._fps = (int)(rate.Numerator / rate.Denominator);
    if (metadata.TextEntries.Count != 0)
      throw new NotSupportedException("SMV does not define video text metadata.");
  }

  public static string PrimaryExtension => ".smv";
  public static string[] FileExtensions => [".smv"];
  public static SmvWriter Create(IReadOnlyList<MediaStreamInfo> streams, VideoMetadata metadata) => new(streams, metadata);

  public void WritePacket(CodedPacket packet) {
    if (this._finished)
      throw new InvalidOperationException("SMV writer has already finished.");
    if (this._audio != null && packet.StreamIndex == this._audio.Index) {
      this._audioData.Write(packet.Data.Span);
      return;
    }
    if (packet.StreamIndex != this._video.Index || packet.Data.IsEmpty
        || packet.PresentationTimestamp is { } pts && pts != this._count || this._count == SmvJpegLayout.MaxU24)
      throw new InvalidDataException("Invalid SMV video packet stream, timestamp or frame count.");

    if (this._count % this._group == 0) {
      if (packet.Data.Length > SmvJpegLayout.MaxU24 - 3)
        throw new InvalidDataException("SMV JPEG exceeds the 24-bit block size.");
      this._blocks.Add(packet.Data);
      this._blockSize = Math.Max(this._blockSize, packet.Data.Length + 3);
    } else if (!this._blocks[^1].Equals(packet.Data) && !this._blocks[^1].Span.SequenceEqual(packet.Data.Span))
      throw new InvalidDataException("SMV logical packets within a group must reference the same JPEG.");
    ++this._count;
  }

  public byte[] Finish() {
    if (this._finished)
      throw new InvalidOperationException("SMV writer has already finished.");
    this._finished = true;
    if (this._count == 0)
      throw new InvalidDataException("SMV needs at least one video frame.");
    var wave = this._BuildWave();
    var length = wave.LongLength + 51 + (long)this._blocks.Count * this._blockSize;
    if (length > Array.MaxLength)
      throw new InvalidDataException("SMV output exceeds the managed buffer limit.");
    var output = new byte[(int)length];
    wave.CopyTo(output, 0);
    var header = output.AsSpan(wave.Length, 51);
    "SMV002000"u8.CopyTo(header);
    int[] fields = [this._video.Width, this._video.Height, 16, 1, this._blockSize, this._fps, this._count, 1, 0, this._group];
    for (var i = 0; i < fields.Length; ++i)
      _WriteU24(header[(9 + i * 3)..], fields[i]);
    header[39..].Fill(1);
    var offset = wave.Length + 51;
    for (var i = 0; i < this._blocks.Count; ++i) {
      var jpeg = this._blocks[i].Span;
      var visible = Math.Min(this._group, this._count - i * this._group);
      SmvJpegLayout.ValidateJpeg(jpeg, this._video.Width, this._video.Height, this._group, visible);
      _WriteU24(output.AsSpan(offset), jpeg.Length);
      jpeg.CopyTo(output.AsSpan(offset + 3));
      offset += this._blockSize;
    }
    return output;
  }

  private byte[] _BuildWave() {
    if (this._audio == null) {
      // A nonempty PCM data chunk is required for FFmpeg to look for the trailing SMV header.
      byte[] fmt = [1, 0, 1, 0, 0x40, 0x1f, 0, 0, 0x40, 0x1f, 0, 0, 1, 0, 8, 0];
      return _Wave(fmt, [128, 128]);
    }

    var data = this._audioData.ToArray();
    var prefix = this._audio.ContainerPrivateData.Span;
    var format = this._audio.CodecPrivateData.Span;
    if (SmvContainer.TryReadWave(prefix, out var layout, prefixOnly: true)
        && prefix.Slice(layout.AudioOffset, layout.AudioLength).SequenceEqual(data)
        && prefix.Slice(layout.FormatOffset, layout.FormatLength).SequenceEqual(format))
      return prefix.ToArray();

    if (BinaryPrimitives.ReadUInt16LittleEndian(format) != 1)
      throw new NotSupportedException("SMV can copy non-PCM WAVE audio only with its original RIFF prefix.");
    if (data.Length == 0)
      throw new InvalidDataException("SMV requires a nonempty audio data chunk.");
    return _Wave(format, data);
  }

  private static byte[] _Wave(ReadOnlySpan<byte> format, ReadOnlySpan<byte> data) {
    var dataOffset = checked(20 + format.Length + (format.Length & 1));
    var wave = new byte[checked(dataOffset + 8 + data.Length + (data.Length & 1))];
    "RIFF"u8.CopyTo(wave);
    BinaryPrimitives.WriteInt32LittleEndian(wave.AsSpan(4), wave.Length - 8);
    "WAVEfmt "u8.CopyTo(wave.AsSpan(8));
    BinaryPrimitives.WriteInt32LittleEndian(wave.AsSpan(16), format.Length);
    format.CopyTo(wave.AsSpan(20));
    "data"u8.CopyTo(wave.AsSpan(dataOffset));
    BinaryPrimitives.WriteInt32LittleEndian(wave.AsSpan(dataOffset + 4), data.Length);
    data.CopyTo(wave.AsSpan(dataOffset + 8));
    return wave;
  }

  private static void _WriteU24(Span<byte> bytes, int value) {
    bytes[0] = (byte)value;
    bytes[1] = (byte)(value >> 8);
    bytes[2] = (byte)(value >> 16);
  }
}
