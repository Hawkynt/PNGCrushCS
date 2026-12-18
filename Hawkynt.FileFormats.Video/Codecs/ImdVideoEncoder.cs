using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using FileFormat.Codecs.Vmd;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>Encodes Coktel Vision IMD pictures, lossless over a VGA palette.</summary>
/// <remarks>
/// Every picture covers the whole canvas. The first is a whole picture (raw, or quarter-width where
/// every run of four pixels agrees), as the games' own files start; later pictures may instead be
/// sparse records that leave unchanged pixels as holes, and an unchanged picture is a repeat. Each
/// candidate is also tried LZ-compressed (the extended variant with the <c>34 12 78 56</c> marker that
/// the games' files use) and the shortest record wins. Palette changes travel as a 16-entry partial
/// update inside the record where they fit one window, otherwise as a complete palette command. The
/// two-row modes are not written: ScummVM draws sparse two-row records over the wrong rows. ScummVM's
/// Coktel decoder read the output pixel-exactly (see Formats/Imd/FORMAT.md).
/// </remarks>
[VerifiedBy(ConformanceOracle.ScummVm)]
public sealed class ImdVideoEncoder : IVideoCodecEncoder<ImdVideoEncoder> {

  /// <summary>The flags word of every IMD in the Lost in Time and Goblins Quest 3 demos.</summary>
  internal const ushort GameFlags = 0x49;

  /// <summary>Silent IMDs play at a fixed 12 frames per second.</summary>
  internal const int FramesPerSecond = 12;

  private const int _HEADER_SIZE = 800;
  private const int _MAX_PIXELS = 16 * 1024 * 1024;

  private readonly MediaStreamInfo _stream;
  private readonly VgaPaletteMapper _mapper = new(256, replicate: false);
  private readonly byte[] _rectangle;
  private byte[] _palette;
  private byte[]? _previous;

  private ImdVideoEncoder(MediaStreamInfo requested, byte[] palette) {
    this._palette = palette;
    var header = new byte[_HEADER_SIZE];
    header[2] = 4;
    BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(4), (ushort)Math.Clamp(requested.DeclaredFrameCount ?? 1, 1, ushort.MaxValue));
    BinaryPrimitives.WriteInt16LittleEndian(header.AsSpan(10), (short)requested.Width);
    BinaryPrimitives.WriteInt16LittleEndian(header.AsSpan(12), (short)requested.Height);
    BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(14), GameFlags);
    BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(16), _HEADER_SIZE);
    palette.CopyTo(header, 18);
    this._rectangle = new byte[16];
    BinaryPrimitives.WriteInt32LittleEndian(this._rectangle.AsSpan(8), requested.Width);
    BinaryPrimitives.WriteInt32LittleEndian(this._rectangle.AsSpan(12), requested.Height);
    this._stream = new() {
      Index = requested.Index, Kind = MediaStreamKind.Video, Codec = Codec,
      Width = requested.Width, Height = requested.Height, BitsPerPixel = 8,
      TimeBase = new(1, FramesPerSecond), FrameRate = new(FramesPerSecond, 1),
      DeclaredFrameCount = requested.DeclaredFrameCount, CodecPrivateData = header,
    };
  }

  /// <inheritdoc />
  public static string CodecName => ImdVideoDecoder.CodecName;

  /// <summary>The tag the IMD demuxer gives its video.</summary>
  public static CodecTag Codec => CodecTag.FromCharacters("IMD ");

  /// <inheritdoc />
  public static bool Accepts(MediaStreamInfo stream) => ImdVideoDecoder.Accepts(stream);

  /// <summary>Creates an encoder; optional codec private data is a 768-byte initial VGA palette.</summary>
  public static ImdVideoEncoder Create(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    if (!Accepts(stream) || stream.BitsPerPixel is not (0 or 8))
      throw new NotSupportedException("IMD encodes 8-bit indexed video.");
    if (stream.Width is <= 0 or > short.MaxValue || stream.Height is <= 0 or > short.MaxValue
        || (long)stream.Width * stream.Height > _MAX_PIXELS)
      throw new NotSupportedException("IMD stores width and height as signed 16-bit values.");
    if (stream.CodecPrivateData.Length is not (0 or 768))
      throw new InvalidDataException("IMD initial palette must hold 768 VGA components.");
    var palette = stream.CodecPrivateData.IsEmpty ? new byte[768] : stream.CodecPrivateData.ToArray();
    foreach (var component in palette)
      if (component > 63)
        throw new InvalidDataException("IMD palette components are six-bit VGA values.");
    return new(stream, palette);
  }

  /// <inheritdoc />
  public MediaStreamInfo DescribeStream() => this._stream;

  /// <inheritdoc />
  public bool TryEncode(RawImage frame, long? presentationTimestamp, out CodedPacket packet) {
    int width = this._stream.Width, height = this._stream.Height;
    var (indices, palette) = this._mapper.Map(frame, width, height);
    var previous = this._previous;

    int first = 256, last = -1;
    for (var i = 0; i < 256; ++i)
      if (!palette.AsSpan(i * 3, 3).SequenceEqual(this._palette.AsSpan(i * 3, 3))) {
        first = Math.Min(first, i);
        last = i;
      }

    var unchanged = previous != null && indices.AsSpan().SequenceEqual(previous);
    // ScummVM updates min(255 - index, 16) entries, so a window must start at entry 239 or below.
    var partial = last >= 0 && !unchanged && last - first < 16 && Math.Min(first, 239) + 15 >= last;
    byte[] record = [];
    if (!unchanged) {
      record = this._Picture(indices, previous);
      if (partial) {
        var start = Math.Min(first, 239);
        byte[] update = [(byte)(record[0] | 0x10), (byte)start, .. palette.AsSpan(start * 3, 48)];
        record = [.. update, .. record.AsSpan(1)];
      }
    }

    byte[] metadata = last >= 0 && !partial ? [.. this._rectangle, .. palette] : this._rectangle;
    this._palette = palette;
    this._previous = indices;
    packet = new(this._stream.Index, record, presentationTimestamp, presentationTimestamp, 1, IsKeyFrame: previous == null,
      ContainerPrivateData: metadata);
    return true;
  }

  // The shortest of the record forms available for this picture, type byte first.
  private byte[] _Picture(byte[] indices, byte[]? previous) {
    int width = this._stream.Width, height = this._stream.Height;
    var candidates = new List<(byte Type, byte[] Data)> { (2, indices) };
    if (width % 4 == 0 && _QuarterWidth(indices, width) is { } quarter)
      candidates.Add((0x42, quarter));
    if (previous != null)
      candidates.Add((1, _Sparse(indices, previous, width, height)));

    // LZ output must fit the decoders' buffers: ScummVM's holds width * height + 1000 bytes.
    var limit = (long)width * height + 1000;
    var count = candidates.Count;
    for (var i = 0; i < count; ++i)
      if (candidates[i].Data.Length <= limit)
        candidates.Add(((byte)(candidates[i].Type | 0x80), VmdLzEncoder.Encode(candidates[i].Data)));

    var best = candidates[0];
    foreach (var candidate in candidates)
      if (candidate.Data.Length < best.Data.Length)
        best = candidate;
    return [best.Type, .. best.Data];
  }

  private static byte[]? _QuarterWidth(byte[] indices, int width) {
    var result = new byte[indices.Length / 4];
    for (var i = 0; i < result.Length; ++i) {
      var value = indices[i * 4];
      if (indices[i * 4 + 1] != value || indices[i * 4 + 2] != value || indices[i * 4 + 3] != value)
        return null;
      result[i] = value;
    }
    return result;
  }

  // Per row: holes of 1-128 unchanged pixels (count - 1) and runs of 1-128 literals (0x80 | count - 1).
  private static byte[] _Sparse(byte[] indices, byte[] previous, int width, int height) {
    var output = new List<byte>(indices.Length / 4);
    for (var y = 0; y < height; ++y) {
      var row = y * width;
      var x = 0;
      while (x < width) {
        var same = indices[row + x] == previous[row + x];
        var run = 1;
        while (run < 128 && x + run < width && (indices[row + x + run] == previous[row + x + run]) == same)
          ++run;
        if (same)
          output.Add((byte)(run - 1));
        else {
          output.Add((byte)(0x80 | (run - 1)));
          for (var i = 0; i < run; ++i)
            output.Add(indices[row + x + i]);
        }
        x += run;
      }
    }
    return [.. output];
  }
}
