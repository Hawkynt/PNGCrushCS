using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;
using Hawkynt.FileFormats.Video;

namespace FileFormat.FlicVideo;

/// <summary>Writes Autodesk FLC or DTA extended FLIC from already-coded FLIC frame sub-chunks.</summary>
public sealed class FliWriter : IVideoContainerWriter<FliWriter> {

  private const ushort _FRAME_MAGIC = 0xF1FA;
  private readonly MediaStreamInfo _stream;
  private readonly ushort _magic;
  private readonly ushort _depth;
  private readonly List<CodedPacket> _packets = [];
  private bool _finished;

  private FliWriter(IReadOnlyList<MediaStreamInfo> streams, VideoMetadata metadata, ushort autodeskMagic = 0) {
    ArgumentNullException.ThrowIfNull(streams);
    ArgumentNullException.ThrowIfNull(metadata);
    if (streams.Count != 1 || streams[0].Index != 0 || streams[0].Kind != MediaStreamKind.Video)
      throw new NotSupportedException("FLIC carries exactly one video stream at index 0.");
    if (!streams[0].Codec.EqualsIgnoringCase(CodecTag.FromCharacters("FLIC")))
      throw new NotSupportedException($"FLIC writer needs FLIC-coded packets, not '{streams[0].Codec}'.");
    if (streams[0].Width is <= 0 or > ushort.MaxValue || streams[0].Height is <= 0 or > ushort.MaxValue)
      throw new NotSupportedException("FLIC width and height must fit unsigned 16-bit header fields.");

    var depth = streams[0].BitsPerPixel == 0 ? 8 : streams[0].BitsPerPixel;
    if (depth is not (8 or 15 or 16 or 24))
      throw new NotSupportedException($"FLIC writer supports 8, 15, 16 and 24 bits per pixel; {depth} was requested.");

    if (autodeskMagic == FliReader.MAGIC_FLI && depth != 8)
      throw new NotSupportedException("Autodesk AF11 stores indexed pictures.");
    if (autodeskMagic == FliReader.MAGIC_FLC && depth is not (8 or 15))
      throw new NotSupportedException("Autodesk AF12 stores indexed or RGB555 pictures.");

    this._stream = streams[0];
    this._magic = autodeskMagic != 0 ? autodeskMagic : depth == 8 ? FliReader.MAGIC_FLC : FliReader.MAGIC_DTA;
    this._depth = autodeskMagic == FliReader.MAGIC_FLC && depth == 15 ? (ushort)16 : checked((ushort)depth);
  }

  public static string PrimaryExtension => ".flc";
  public static string[] FileExtensions => [".fli", ".flc", ".flx", ".flh", ".flt"];

  public static FliWriter Create(IReadOnlyList<MediaStreamInfo> streams, VideoMetadata metadata) => new(streams, metadata);

  internal static FliWriter CreateAutodesk(IReadOnlyList<MediaStreamInfo> streams, VideoMetadata metadata,
    bool originalFli = false) => new(streams, metadata, originalFli ? FliReader.MAGIC_FLI : FliReader.MAGIC_FLC);

  public void WritePacket(CodedPacket packet) {
    if (this._finished) throw new InvalidOperationException("FLIC writer has already been finished.");
    if (packet.StreamIndex != 0) throw new ArgumentOutOfRangeException(nameof(packet));
    _ValidateSubChunks(packet.Data.Span);
    this._packets.Add(packet);
  }

  public byte[] Finish() {
    if (this._finished) throw new InvalidOperationException("FLIC writer has already been finished.");
    this._finished = true;
    if (this._packets.Count > ushort.MaxValue)
      throw new NotSupportedException("FLIC frame count exceeds its 16-bit header field.");

    var originalFli = this._magic == FliReader.MAGIC_FLI;
    var ticks = originalFli ? 70 : 1000;
    var speed = this._stream.FrameRate.IsKnown
      ? Math.Max(1, (long)Math.Round(ticks / this._stream.FrameRate.ToDouble()))
      : this._packets.Count != 0 && this._packets[0].Duration is > 0
        ? ContainerWriterTools.Rescale(this._packets[0].Duration!.Value, this._stream.TimeBase, ticks)
        : originalFli ? 7 : 100;
    if (originalFli && speed is < 1 or > ushort.MaxValue)
      throw new NotSupportedException("Autodesk AF11 frame rate exceeds its unsigned 16-bit delay field.");

    using var output = new MemoryStream();
    output.Write(new byte[FliReader.HEADER_SIZE]);
    var firstFrame = checked((uint)output.Position);

    foreach (var packet in this._packets) {
      var payload = packet.Data.Span;
      var frameSize = checked((uint)(16 + payload.Length));
      ContainerWriterTools.WriteUInt32LittleEndian(output, frameSize);
      ContainerWriterTools.WriteUInt16LittleEndian(output, _FRAME_MAGIC);
      ContainerWriterTools.WriteUInt16LittleEndian(output, checked((ushort)_CountSubChunks(payload)));
      var delay = packet.Duration is > 0
        ? ContainerWriterTools.Rescale(packet.Duration.Value, this._stream.TimeBase, ticks)
        : 0;
      if (originalFli && delay > 0 && delay != speed)
        throw new NotSupportedException("Autodesk AF11 uses one fixed delay for all frames.");

      ContainerWriterTools.WriteUInt16LittleEndian(output, originalFli ? (ushort)0 : checked((ushort)Math.Clamp(delay, 0, ushort.MaxValue)));
      ContainerWriterTools.WriteUInt16LittleEndian(output, 0);
      ContainerWriterTools.WriteUInt16LittleEndian(output, 0);
      ContainerWriterTools.WriteUInt16LittleEndian(output, 0);
      output.Write(payload);
    }

    var result = output.ToArray();
    BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(0, 4), checked((uint)result.Length));
    BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan(4, 2), this._magic);
    BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan(6, 2), checked((ushort)this._packets.Count));
    BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan(8, 2), checked((ushort)this._stream.Width));
    BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan(10, 2), checked((ushort)this._stream.Height));
    BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan(12, 2), this._depth);
    BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan(14, 2), 3);
    if (originalFli)
      BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan(16, 2), checked((ushort)speed));
    else {
      BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(16, 4), checked((uint)Math.Clamp(speed, 1, uint.MaxValue)));
      BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(80, 4), firstFrame);
    }
    return result;
  }

  private static void _ValidateSubChunks(ReadOnlySpan<byte> data) {
    var at = 0;
    while (at < data.Length) {
      if (at + 6 > data.Length)
        throw new InvalidDataException("FLIC frame packet ends inside a sub-chunk header.");
      var size = BinaryPrimitives.ReadUInt32LittleEndian(data[at..]);
      if (size < 6 || size > data.Length - at)
        throw new InvalidDataException($"FLIC sub-chunk at {at} states invalid size {size}.");
      at += checked((int)size);
    }
  }

  private static int _CountSubChunks(ReadOnlySpan<byte> data) {
    var at = 0;
    var count = 0;
    while (at < data.Length) {
      at += checked((int)BinaryPrimitives.ReadUInt32LittleEndian(data[at..]));
      ++count;
    }
    return count;
  }
}
