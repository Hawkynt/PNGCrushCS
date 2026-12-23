using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Vas;

/// <summary>Muxes Lords of the Realm VAS frames behind the header, offset table and palette the engine reads.</summary>
/// <remarks>
/// The stream's container header (as the demuxer and the encoder supply it) selects the mode. Mode 1
/// embeds the palette after the offset table and holds raw planes; mode 0 holds plane records, and its
/// palette goes into the same-stem .256 file the engine loads beside it — <see cref="FinishFiles"/>
/// writes both, <see cref="Finish"/> the movie alone. The undocumented header words are kept from the
/// source header and written as zero otherwise. VAS has no clock; timestamps are not stored.
/// </remarks>
public sealed class VasWriter : IVideoContainerWriter<VasWriter> {

  private readonly MediaStreamInfo _stream;
  private readonly byte[] _header = new byte[VasContainer.HeaderSize];
  private readonly byte[]? _palette;
  private readonly bool _raw;
  private readonly int _planeSize;
  private readonly List<byte[]> _frames = [];
  private bool _finished;

  private VasWriter(IReadOnlyList<MediaStreamInfo> streams) {
    ArgumentNullException.ThrowIfNull(streams);
    if (streams.Count != 1 || streams[0].Kind != MediaStreamKind.Video)
      throw new NotSupportedException("VAS carries exactly one video stream.");
    this._stream = streams[0];
    if (!this._stream.Codec.EqualsIgnoringCase(VasContainer.Codec))
      throw new NotSupportedException($"VAS cannot mux codec '{this._stream.Codec}'.");
    if (this._stream.Width is <= 0 or > ushort.MaxValue || this._stream.Height is <= 0 or > ushort.MaxValue
        || this._stream.Width % 4 != 0 || (long)this._stream.Width / 4 * this._stream.Height > ushort.MaxValue
        || this._stream.BitsPerPixel is not (0 or 8))
      throw new NotSupportedException("VAS needs four equal VGA planes of eight-bit indices with 16-bit lengths.");

    var source = this._stream.ContainerPrivateData.Span;
    if (source.Length == VasContainer.HeaderSize) {
      source.CopyTo(this._header);
      if (BinaryPrimitives.ReadUInt16LittleEndian(source) is not (0 or 1)
          || VasContainer.Geometry(source) != (this._stream.Width, this._stream.Height))
        throw new InvalidDataException("VAS source header does not match the stream declaration.");
    } else if (source.IsEmpty) {
      var screen = this._stream.Width == VasContainer.ScreenWidth && this._stream.Height == VasContainer.ScreenHeight;
      BinaryPrimitives.WriteUInt16LittleEndian(this._header.AsSpan(8), (ushort)(screen ? 0 : this._stream.Width));
      BinaryPrimitives.WriteUInt16LittleEndian(this._header.AsSpan(10), (ushort)(screen ? 0 : this._stream.Height));
    } else
      throw new InvalidDataException("VAS stream header data must contain sixteen bytes.");
    this._raw = BinaryPrimitives.ReadUInt16LittleEndian(this._header) == 1;
    this._planeSize = this._stream.Width / 4 * this._stream.Height;

    var palette = this._stream.CodecPrivateData.Span;
    if (!palette.IsEmpty) {
      if (palette.Length != VasContainer.PaletteSize)
        throw new InvalidDataException("VAS palette must contain 768 bytes.");
      foreach (var component in palette)
        if (component > 63)
          throw new InvalidDataException("VAS palette components are six-bit VGA DAC values.");
      this._palette = palette.ToArray();
    } else if (this._raw)
      throw new NotSupportedException("A VAS with raw frames embeds its palette; the stream has none.");
  }

  public static string PrimaryExtension => ".vas";
  public static string[] FileExtensions => [".vas"];

  public static VasWriter Create(IReadOnlyList<MediaStreamInfo> streams, VideoMetadata metadata) {
    ArgumentNullException.ThrowIfNull(metadata);
    return new(streams);
  }

  public void WritePacket(CodedPacket packet) {
    if (this._finished)
      throw new InvalidOperationException("The VAS writer has already been finished.");
    if (packet.StreamIndex != this._stream.Index)
      throw new NotSupportedException($"VAS has no stream {packet.StreamIndex}.");
    if (this._frames.Count == ushort.MaxValue)
      throw new InvalidDataException("VAS frame count is exhausted.");

    var data = packet.Data.Span;
    if (this._raw) {
      if (data.Length != this._planeSize * 4)
        throw new InvalidDataException("VAS raw frames hold exactly four picture planes.");
    } else {
      var offset = 0;
      for (var p = 0; p < 4; ++p) {
        var plane = VasFrameLayout.ReadPlane(data, ref offset);
        if (plane.DecodedSize != this._planeSize || plane.Method is not (0 or 1)
            || plane.Method == 1 && this._frames.Count == 0)
          throw new InvalidDataException("VAS plane record does not fit the stream, or the first frame is not intra-coded.");
      }
      if (offset != data.Length)
        throw new InvalidDataException("VAS frame has bytes after its four plane records.");
    }

    this._frames.Add(data.ToArray());
  }

  public byte[] Finish() {
    if (this._finished)
      throw new InvalidOperationException("The VAS writer has already been finished.");
    this._finished = true;

    var tableEnd = VasContainer.HeaderSize + this._frames.Count * sizeof(uint);
    long length = tableEnd + (this._raw ? VasContainer.PaletteSize : 0);
    foreach (var frame in this._frames)
      length += frame.Length;
    if (length > uint.MaxValue || length > Array.MaxLength)
      throw new InvalidDataException("VAS exceeds its 32-bit frame offsets.");

    var result = new byte[length];
    this._header.CopyTo(result, 0);
    BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan(2), (ushort)this._frames.Count);
    var at = tableEnd;
    if (this._raw) {
      this._palette!.CopyTo(result, at);
      at += VasContainer.PaletteSize;
    }
    for (var i = 0; i < this._frames.Count; ++i) {
      BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(VasContainer.HeaderSize + i * sizeof(uint)), (uint)at);
      this._frames[i].CopyTo(result, at);
      at += this._frames[i].Length;
    }
    return result;
  }

  /// <summary>Writes the movie and, for plane-record movies with a palette, its same-stem .256 file.</summary>
  public IReadOnlyList<ContainerFile> FinishFiles(string fileName) {
    var movie = this.Finish();
    if (this._raw || this._palette == null)
      return [new(fileName, movie)];
    return [new(fileName, movie), new(Path.ChangeExtension(fileName, ".256"), (byte[])this._palette.Clone())];
  }
}
