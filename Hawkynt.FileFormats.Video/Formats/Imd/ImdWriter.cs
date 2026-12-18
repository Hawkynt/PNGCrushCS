using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Imd;

/// <summary>Writes silent Coktel Vision IMD version 4 files from coded picture packets.</summary>
/// <remarks>
/// Lays the file out as the IMDs of Lost in Time and Goblins Quest 3 do: an 800-byte header (version
/// 4, the stream's flags, origin, size and VGA palette, an optional standard rectangle, the frame
/// position table offset), the frames, then the frame position table. Picture packets are the ones
/// <see cref="ImdContainer"/> produces: the coded record (type byte first, empty for a repeat) and,
/// as packet-private data, the rectangle plus an optional complete palette. Rectangles of later
/// frames become a standard rectangle when they agree and a coordinate table when they do not.
/// Sound is not written. ScummVM's Coktel decoder read the output pixel-exactly.
/// </remarks>
[VerifiedBy(ConformanceOracle.ScummVm)]
public sealed class ImdWriter : IVideoContainerWriter<ImdWriter> {

  private const int _FIXED_HEADER = 786;
  private const int _HEADER_SIZE = 800;

  private readonly byte[] _template;
  private readonly List<(byte[] Picture, byte[]? Palette, int X, int Y, int Width, int Height)> _frames = [];
  private bool _finished;

  private ImdWriter(byte[] template) => this._template = template;

  public static string PrimaryExtension => ".imd";
  public static string[] FileExtensions => [".imd"];

  public static ImdWriter Create(IReadOnlyList<MediaStreamInfo> streams, VideoMetadata metadata) {
    ArgumentNullException.ThrowIfNull(streams);
    ArgumentNullException.ThrowIfNull(metadata);
    if (streams.Count != 1 || streams[0].Index != 0 || streams[0].Kind != MediaStreamKind.Video
        || !streams[0].Codec.EqualsIgnoringCase(CodecTag.FromCharacters("IMD ")))
      throw new NotSupportedException("The IMD writer takes one IMD video stream; sound is not written.");

    var header = streams[0].CodecPrivateData.Span;
    if (header.Length < _FIXED_HEADER || BinaryPrimitives.ReadUInt16LittleEndian(header) != 0 || header[2] < 2)
      throw new InvalidDataException("IMD video needs its original header as codec private data.");
    var width = BinaryPrimitives.ReadInt16LittleEndian(header[10..]);
    var height = BinaryPrimitives.ReadInt16LittleEndian(header[12..]);
    if (width <= 0 || height <= 0 || width != streams[0].Width || height != streams[0].Height)
      throw new InvalidDataException("IMD header geometry does not agree with the stream.");
    foreach (var component in header.Slice(18, 768))
      if (component > 63)
        throw new InvalidDataException("IMD palette components are six-bit VGA values.");
    return new(header[.._FIXED_HEADER].ToArray());
  }

  public void WritePacket(CodedPacket packet) {
    if (this._finished)
      throw new InvalidOperationException("The IMD writer has already been finished.");
    if (packet.StreamIndex != 0)
      throw new NotSupportedException("The IMD writer takes video packets only.");
    if (this._frames.Count == ushort.MaxValue)
      throw new InvalidDataException("IMD counts frames in 16 bits.");

    var metadata = packet.ContainerPrivateData.Span;
    if (metadata.Length is not (16 or 784))
      throw new InvalidDataException("IMD picture packets carry their rectangle and an optional complete palette.");
    var x = BinaryPrimitives.ReadInt32LittleEndian(metadata);
    var y = BinaryPrimitives.ReadInt32LittleEndian(metadata[4..]);
    var width = BinaryPrimitives.ReadInt32LittleEndian(metadata[8..]);
    var height = BinaryPrimitives.ReadInt32LittleEndian(metadata[12..]);
    if (x is < short.MinValue or > short.MaxValue || y is < short.MinValue or > short.MaxValue
        || width is <= 0 or > short.MaxValue || height is <= 0 or > short.MaxValue
        || x + width - 1 > short.MaxValue || y + height - 1 > short.MaxValue)
      throw new InvalidDataException("IMD rectangles are stored as signed 16-bit coordinates.");
    if (packet.Data.Length == 1)
      throw new InvalidDataException("An IMD picture record holds its type byte and at least one more byte.");

    byte[]? palette = null;
    if (metadata.Length == 784) {
      palette = metadata[16..].ToArray();
      foreach (var component in palette)
        if (component > 63)
          throw new InvalidDataException("IMD palette components are six-bit VGA values.");
    }
    this._frames.Add((packet.Data.ToArray(), palette, x, y, width, height));
  }

  public byte[] Finish() {
    if (this._finished)
      throw new InvalidOperationException("The IMD writer has already been finished.");
    if (this._frames.Count == 0)
      throw new InvalidDataException("An IMD file needs at least one frame.");
    this._finished = true;

    var canvas = (
      X: (int)BinaryPrimitives.ReadInt16LittleEndian(this._template.AsSpan(6)),
      Y: (int)BinaryPrimitives.ReadInt16LittleEndian(this._template.AsSpan(8)),
      Width: (int)BinaryPrimitives.ReadInt16LittleEndian(this._template.AsSpan(10)),
      Height: (int)BinaryPrimitives.ReadInt16LittleEndian(this._template.AsSpan(12)));

    // The first frame always uses the canvas. Later pictures share one standard rectangle if they can.
    (int X, int Y, int Width, int Height)? standard = null;
    var uniform = true;
    for (var i = 1; i < this._frames.Count; ++i) {
      var frame = this._frames[i];
      if (frame.Picture.Length == 0)
        continue;
      var rectangle = (frame.X, frame.Y, frame.Width, frame.Height);
      standard ??= rectangle;
      uniform &= standard == rectangle;
    }
    if (standard == canvas)
      standard = null;
    var coordinates = !uniform;
    if (coordinates)
      standard = null;

    using var output = new MemoryStream();
    var header = new byte[_HEADER_SIZE];
    this._template.CopyTo(header, 0);
    header[2] = 4;
    header[3] = coordinates ? (byte)0x80 : (byte)0;
    BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(4), (ushort)this._frames.Count);
    var at = _FIXED_HEADER;
    BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(at), standard == null ? (ushort)0 : (ushort)1);
    at += 2;
    if (standard is { } rect) {
      BinaryPrimitives.WriteInt16LittleEndian(header.AsSpan(at), (short)rect.X);
      BinaryPrimitives.WriteInt16LittleEndian(header.AsSpan(at + 2), (short)rect.Y);
      BinaryPrimitives.WriteInt16LittleEndian(header.AsSpan(at + 4), (short)rect.Width);
      BinaryPrimitives.WriteInt16LittleEndian(header.AsSpan(at + 6), (short)rect.Height);
      at += 8;
    }
    var positionTableField = at;
    at += 4;
    var coordinateTableField = at;
    if (coordinates)
      at += 4;
    BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(16), _HEADER_SIZE);
    output.Write(header);

    var positions = new uint[this._frames.Count];
    Span<byte> word = stackalloc byte[4];
    for (var i = 0; i < this._frames.Count; ++i) {
      positions[i] = checked((uint)output.Position);
      var (picture, palette, _, _, _, _) = this._frames[i];
      if (palette != null) {
        output.Write([0xF4, 0xFF, 0, 0]);
        output.Write(palette);
      }

      // A record of n + 2 bytes is announced by n, unless n collides with a command or with the
      // repeat code zero; then the 32-bit form says it.
      var length = picture.Length - 2;
      if (picture.Length == 0) {
        output.Write([0, 0]);
      } else if (length is >= 1 and < 0xFF00) {
        BinaryPrimitives.WriteUInt16LittleEndian(word, (ushort)length);
        output.Write(word[..2]);
      } else {
        output.Write([0xFC, 0xFF]);
        BinaryPrimitives.WriteUInt32LittleEndian(word, (uint)length);
        output.Write(word);
      }
      output.Write(picture);
    }

    var positionTable = checked((uint)output.Position);
    foreach (var position in positions) {
      BinaryPrimitives.WriteUInt32LittleEndian(word, position);
      output.Write(word);
    }

    var coordinateTable = checked((uint)output.Position);
    if (coordinates)
      foreach (var frame in this._frames) {
        var (x, y, width, height) = frame.Picture.Length == 0 ? canvas : (frame.X, frame.Y, frame.Width, frame.Height);
        BinaryPrimitives.WriteInt16LittleEndian(word, (short)x);
        BinaryPrimitives.WriteInt16LittleEndian(word[2..], (short)y);
        output.Write(word);
        BinaryPrimitives.WriteInt16LittleEndian(word, (short)(x + width - 1));
        BinaryPrimitives.WriteInt16LittleEndian(word[2..], (short)(y + height - 1));
        output.Write(word);
      }

    var file = output.ToArray();
    BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(positionTableField), positionTable);
    if (coordinates)
      BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(coordinateTableField), coordinateTable);
    return file;
  }
}
