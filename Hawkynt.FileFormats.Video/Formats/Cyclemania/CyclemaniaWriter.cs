using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Cyclemania;

/// <summary>Copies an indexed Cyclemania movie's coded packets into its original four-file layout.</summary>
public sealed class CyclemaniaWriter : IVideoContainerWriter<CyclemaniaWriter> {
  private readonly MediaStreamInfo _stream;
  private readonly List<byte[]> _frames = [];
  private uint _firstSize;
  private bool _finished;

  private CyclemaniaWriter(MediaStreamInfo stream) => this._stream = stream;

  public static string PrimaryExtension => ".hed";
  public static string[] FileExtensions => [".hed"];

  public static CyclemaniaWriter Create(IReadOnlyList<MediaStreamInfo> streams, VideoMetadata metadata) {
    ArgumentNullException.ThrowIfNull(streams);
    if (streams.Count != 1 || streams[0].Kind != MediaStreamKind.Video || streams[0].CodecId != "cyclemania")
      throw new NotSupportedException("Cyclemania packet-copy mux requires exactly one cyclemania video stream.");
    var stream = streams[0];
    if (stream.CodecPrivateData.Length != CyclemaniaContainer.PaletteSize || stream.ContainerPrivateData.Length != CyclemaniaContainer.HeaderSize)
      throw new NotSupportedException("Cyclemania packet-copy mux requires the original COL and HED configuration.");
    if (stream.Width != BinaryPrimitives.ReadUInt16LittleEndian(stream.ContainerPrivateData.Span[4..])
        || stream.Height != BinaryPrimitives.ReadUInt16LittleEndian(stream.ContainerPrivateData.Span[6..]))
      throw new InvalidDataException("Cyclemania stream dimensions differ from its HED configuration.");
    return new(stream);
  }

  public void WritePacket(CodedPacket packet) {
    if (this._finished)
      throw new InvalidOperationException("Cyclemania writer is finished.");
    if (packet.StreamIndex != this._stream.Index)
      throw new NotSupportedException($"Cyclemania has no stream {packet.StreamIndex}.");
    if (packet.Data.IsEmpty || packet.Fragments.Count != 1 || packet.Fragments[0] != 0
        || packet.PresentationTimestamp != null || packet.DecodeTimestamp != null || packet.Duration != null)
      throw new NotSupportedException("Cyclemania cannot represent empty, fragmented or explicitly timed packets.");
    if (this._frames.Count == 0) {
      if (!packet.IsKeyFrame || packet.ContainerPrivateData.Length != 4)
        throw new NotSupportedException("Cyclemania requires the original first frame and its FRM size field.");
      this._firstSize = BinaryPrimitives.ReadUInt32LittleEndian(packet.ContainerPrivateData.Span);
      if (this._firstSize != packet.Data.Length && this._firstSize != (long)packet.Data.Length + 4)
        throw new InvalidDataException("Cyclemania FRM size does not match the first packet.");
    } else if (packet.IsKeyFrame || !packet.ContainerPrivateData.IsEmpty)
      throw new NotSupportedException("Cyclemania subsequent packets do not carry key-frame flags or private framing.");
    this._frames.Add(packet.Data.ToArray());
  }

  private byte[][] _Parts() {
    if (this._frames.Count == 0)
      throw new InvalidOperationException("Cyclemania requires a first frame.");
    var declared = BinaryPrimitives.ReadUInt32LittleEndian(this._stream.ContainerPrivateData.Span);
    if (declared != this._frames.Count && declared != this._frames.Count - 1)
      throw new NotSupportedException("Cyclemania packet-copy mux requires the original number of frames.");
    var hed = new byte[checked(CyclemaniaContainer.HeaderSize + 4 * (this._frames.Count - 1))];
    this._stream.ContainerPrivateData.Span.CopyTo(hed);
    var frm = new byte[checked(4 + this._frames[0].Length)];
    BinaryPrimitives.WriteUInt32LittleEndian(frm, this._firstSize);
    this._frames[0].CopyTo(frm, 4);
    using var vid = new MemoryStream();
    for (var i = 1; i < this._frames.Count; ++i) {
      BinaryPrimitives.WriteInt32LittleEndian(hed.AsSpan(CyclemaniaContainer.HeaderSize + 4 * (i - 1)), this._frames[i].Length);
      vid.Write(this._frames[i]);
    }
    this._finished = true;
    return [hed, this._stream.CodecPrivateData.ToArray(), frm, vid.ToArray()];
  }

  /// <summary>Returns the private self-contained transport; use FinishFiles for native files.</summary>
  public byte[] Finish() => CyclemaniaContainer.Pack(this._Parts());

  public IReadOnlyList<ContainerFile> FinishFiles(string fileName) {
    var parts = this._Parts();
    var stem = Path.GetFileNameWithoutExtension(fileName);
    return [new(fileName, parts[0]), new(stem + ".col", parts[1]), new(stem + ".frm", parts[2]), new(stem + ".vid", parts[3])];
  }
}

/// <summary>Applies the documented Cyclemania literal, repeat and skip commands to palette indices.</summary>
public static class CyclemaniaRle {
  public static void Apply(ReadOnlySpan<byte> commands, Span<byte> raster) {
    var input = 0;
    var output = 0;
    while (input < commands.Length) {
      var command = commands[input++];
      var skip = (command & 0x80) != 0;
      var count = command & (skip ? 0x7F : 0x3F);
      if (count > raster.Length - output)
        throw new InvalidDataException("Cyclemania RLE command exceeds the raster.");
      if (!skip) {
        if ((command & 0x40) != 0) {
          if (input == commands.Length)
            throw new InvalidDataException("Cyclemania RLE repeat is missing its index.");
          raster.Slice(output, count).Fill(commands[input++]);
        } else {
          if (count > commands.Length - input)
            throw new InvalidDataException("Cyclemania RLE literal is truncated.");
          commands.Slice(input, count).CopyTo(raster[output..]);
          input += count;
        }
      }
      output += count;
    }
  }
}
