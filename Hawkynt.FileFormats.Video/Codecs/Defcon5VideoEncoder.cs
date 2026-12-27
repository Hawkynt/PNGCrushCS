using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;
using FileFormat.Defcon5;

namespace FileFormat.Codecs;

/// <summary>Encodes Defcon 5 square-painted pictures, lossless over a VGA palette.</summary>
/// <remarks>
/// Every picture is painted from scratch, as the format requires: single-colour squares of the
/// header's sizes (32, 16, 8, 4 and 2 pixels, as the game's files use) cover what they can, and the
/// remaining pixels follow as literal indices. Colour zero cannot be painted and is always literal.
/// A palette block goes with the first picture and with any picture whose palette changed. The packet
/// syntax is the one the decoder beside this file reads; NihAV Game Tool 0.6.0 decoded the muxed
/// output pixel-exactly (see Formats/Defcon5/DEFCON5-VID.md).
/// </remarks>
[VerifiedBy(ConformanceOracle.NaGameTool)]
public sealed class Defcon5VideoEncoder : IVideoCodecEncoder<Defcon5VideoEncoder> {

  /// <summary>The square sizes the encoder declares, largest first.</summary>
  internal static readonly byte[] SquareSizes = [32, 16, 8, 4, 2];

  // A square offset is stored in pixel pairs and its high byte must not be the FF terminator.
  private const int _MAX_OFFSET = 0xFEFF * 2;

  private readonly MediaStreamInfo _stream;
  private readonly byte[] _sizes;
  private readonly VgaPaletteMapper _mapper = new(256, replicate: true);
  private byte[] _palette;
  private bool _sent;

  private Defcon5VideoEncoder(MediaStreamInfo requested, byte[] palette, byte[] sizes) {
    this._sizes = sizes;
    this._palette = palette;
    this._stream = new() {
      Index = requested.Index, Kind = MediaStreamKind.Video, CodecId = "defcon5",
      Width = requested.Width, Height = requested.Height, BitsPerPixel = 8,
      DeclaredFrameCount = requested.DeclaredFrameCount,
      CodecPrivateData = (byte[])[.. palette, (byte)sizes.Length, .. sizes],
    };
  }

  /// <inheritdoc />
  public static string CodecName => Defcon5VideoDecoder.CodecName;

  /// <summary>Defcon 5 has no four-character code; it is named by the codec ID <c>defcon5</c>.</summary>
  public static CodecTag Codec => CodecTag.None;

  /// <inheritdoc />
  public static string? CodecId => "defcon5";

  /// <inheritdoc />
  public static bool Accepts(MediaStreamInfo stream) => Defcon5VideoDecoder.Accepts(stream);

  /// <summary>Creates an encoder; optional codec private data is a 768-byte initial VGA palette.</summary>
  public static Defcon5VideoEncoder Create(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    if (!Accepts(stream) || stream.BitsPerPixel is not (0 or 8))
      throw new NotSupportedException("Defcon 5 encodes 8-bit indexed video named by the codec ID 'defcon5'.");
    if (stream.Width is <= 0 or > 255 * 8 || stream.Height is <= 0 or > 255 * 8 || stream.Width % 8 != 0 || stream.Height % 8 != 0)
      throw new NotSupportedException("Defcon 5 stores width and height as multiples of eight below 2048.");
    if (stream.CodecPrivateData.Length is not (0 or Defcon5Container.PaletteSize))
      throw new InvalidDataException("Defcon 5 initial palette must hold 768 VGA components.");

    var palette = stream.CodecPrivateData.IsEmpty ? new byte[Defcon5Container.PaletteSize] : stream.CodecPrivateData.ToArray();
    foreach (var component in palette)
      if (component > 63)
        throw new InvalidDataException("Defcon 5 palette components are six-bit VGA values.");

    var limit = Math.Min(stream.Width, stream.Height);
    var sizes = Array.FindAll(SquareSizes, size => size <= limit);
    return new(stream, palette, sizes);
  }

  /// <inheritdoc />
  public MediaStreamInfo DescribeStream() => this._stream;

  /// <inheritdoc />
  public bool TryEncode(RawImage frame, long? presentationTimestamp, out CodedPacket packet) {
    var width = this._stream.Width;
    var height = this._stream.Height;
    var (indices, palette) = this._mapper.Map(frame, width, height);
    var picture = EncodePicture(indices, width, height, this._sizes);
    if (picture.Length > ushort.MaxValue)
      throw new NotSupportedException($"The picture needs {picture.Length} bytes; a Defcon 5 record holds at most 65535.");

    // Send the smallest range covering every changed entry; the first picture sends the whole palette.
    int first, last;
    if (!this._sent) {
      first = 0;
      last = 255;
    } else {
      first = 256;
      last = -1;
      for (var i = 0; i < 256; ++i) {
        if (palette.AsSpan(i * 3, 3).SequenceEqual(this._palette.AsSpan(i * 3, 3)))
          continue;
        first = Math.Min(first, i);
        last = i;
      }
    }

    var count = last < first ? 0 : last - first + 1;
    if (count == 0)
      first = 0;
    var data = new byte[4 + count * 3 + picture.Length];
    BinaryPrimitives.WriteUInt16LittleEndian(data, (ushort)first);
    BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(2), (ushort)count);
    palette.AsSpan(first * 3, count * 3).CopyTo(data.AsSpan(4));
    picture.CopyTo(data, 4 + count * 3);
    this._palette = palette;
    this._sent = true;
    packet = new(this._stream.Index, data, presentationTimestamp, presentationTimestamp, IsKeyFrame: count == 256);
    return true;
  }

  /// <summary>Paints <paramref name="indices"/> with squares of the given sizes and literal leftovers.</summary>
  internal static byte[] EncodePicture(ReadOnlySpan<byte> indices, int width, int height, ReadOnlySpan<byte> sizes) {
    var covered = new bool[indices.Length];
    // Length of the run of equal indices starting at each pixel and going right.
    var run = new int[indices.Length];
    for (var y = 0; y < height; ++y) {
      var row = y * width;
      run[row + width - 1] = 1;
      for (var x = width - 2; x >= 0; --x)
        run[row + x] = indices[row + x] == indices[row + x + 1] ? run[row + x + 1] + 1 : 1;
    }

    var output = new List<byte>(indices.Length + 64);
    var groups = new Dictionary<byte, List<int>>();
    var order = new List<byte>();
    foreach (var size in sizes) {
      groups.Clear();
      order.Clear();
      // A grid of whole squares first, then one at half the square size for what it left.
      for (var pass = 0; pass < 2; ++pass)
      for (var y = 0; y + size <= height; y += pass == 0 ? size : Math.Max(1, size / 2))
        for (var x = 0; x + size <= width; x += pass == 0 ? size : Math.Max(2, size / 2)) {
          var offset = y * width + x;
          if (offset > _MAX_OFFSET)
            break;
          var colour = indices[offset];
          if (colour == 0 || !_Uniform(indices, run, width, offset, size, colour))
            continue;

          var fresh = 0;
          for (var row = 0; row < size; ++row)
            foreach (var done in covered.AsSpan(offset + row * width, size))
              if (!done)
                ++fresh;
          // Two offset bytes must buy more than the literals they replace, and a square off the grid
          // must cover at least half new ground.
          if (fresh < 3 || (pass == 1 && fresh * 2 < size * size))
            continue;

          for (var row = 0; row < size; ++row)
            covered.AsSpan(offset + row * width, size).Fill(true);
          if (!groups.TryGetValue(colour, out var list)) {
            groups.Add(colour, list = []);
            order.Add(colour);
          }
          list.Add(offset / 2);
        }

      foreach (var colour in order) {
        output.Add(colour);
        foreach (var pair in groups[colour]) {
          output.Add((byte)(pair >> 8));
          output.Add((byte)pair);
        }
        output.Add(0xFF);
      }
      output.Add(0);
    }

    for (var i = 0; i < indices.Length; ++i)
      if (!covered[i])
        output.Add(indices[i]);
    return [.. output];
  }

  private static bool _Uniform(ReadOnlySpan<byte> indices, int[] run, int width, int offset, int size, byte colour) {
    for (var row = 0; row < size; ++row) {
      var at = offset + row * width;
      if (indices[at] != colour || run[at] < size)
        return false;
    }
    return true;
  }
}
