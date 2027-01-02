using System;
using System.IO;
using System.Numerics;
using FileFormat.Core;

namespace FileFormat.Codecs.TiertexSeq;

/// <summary>The 8x8 block methods of Tiertex SEQ pictures, as <c>SPEC.md</c> describes them.</summary>
/// <remarks>Converted from FFmpeg <c>libavcodec/tiertexseqv.c</c> (Gregory Montoir, 2006; LGPL-2.1-or-later).</remarks>
internal static class TiertexSeqBlocks {

  internal const int Width = 256, Height = 128, Pixels = Width * Height;
  internal const int BlockSize = 8, BlockPixels = BlockSize * BlockSize, Blocks = Pixels / BlockPixels;
  internal const int MethodBytes = Blocks / 4;

  internal const int Unchanged = 0, Packed = 1, Raw = 2, SinglePixels = 3;
  internal const byte RunsByRows = 129, RunsByColumns = 130, LastPixel = 0x80;

  /// <summary>Refuses a stream that states another picture size than the only one there is.</summary>
  internal static void CheckSize(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    if ((stream.Width, stream.Height) is not ((0, 0) or (Width, Height)))
      throw new NotSupportedException($"Tiertex SEQ pictures are always {Width}x{Height}, not {stream.Width}x{stream.Height}.");
  }

  /// <summary>Where pixel <paramref name="at"/> of a block, counted by rows, lies in the picture.</summary>
  internal static int PixelOf(int block, int at)
    => (block / (Width / BlockSize) * BlockSize + at / BlockSize) * Width + block % (Width / BlockSize) * BlockSize + at % BlockSize;

  /// <summary>How many bits an index into a table of <paramref name="colors"/> takes.</summary>
  internal static int IndexBits(int colors) => colors <= 2 ? 1 : BitOperations.Log2((uint)(colors - 1)) + 1;

  internal static int MethodOf(ReadOnlySpan<byte> data, int block) => data[block / 4] >> (2 * (block % 4)) & 3;

  /// <summary>Whether a picture draws every block anew, so that it needs none before it.</summary>
  internal static bool StandsAlone(ReadOnlySpan<byte> data) {
    for (var block = 0; block < Blocks; ++block)
      if (MethodOf(data, block) is Unchanged or SinglePixels)
        return false;

    return true;
  }

  /// <summary>Draws a picture over the one before it, which <paramref name="picture"/> holds.</summary>
  internal static void Decode(ReadOnlySpan<byte> data, Span<byte> picture) {
    if (data.Length < MethodBytes)
      throw new InvalidDataException("A Tiertex SEQ picture ends within its block methods.");

    Span<byte> pixels = stackalloc byte[BlockPixels];
    var rest = data[MethodBytes..];
    for (var block = 0; block < Blocks; ++block)
      switch (MethodOf(data, block)) {
        case Packed:
          var kind = _Take(ref rest, 1)[0];
          switch (kind) {
            case RunsByRows or RunsByColumns: _DecodeRuns(ref rest, pixels); break;
            case > 0 and < 128: _DecodeTable(ref rest, kind, pixels); break;
            default: throw new InvalidDataException($"A Tiertex SEQ block has the unknown kind {kind}.");
          }

          for (var i = 0; i < BlockPixels; ++i)
            picture[PixelOf(block, kind == RunsByColumns ? Transposed(i) : i)] = pixels[i];
          break;

        case Raw:
          var raw = _Take(ref rest, BlockPixels);
          for (var i = 0; i < BlockPixels; ++i)
            picture[PixelOf(block, i)] = raw[i];
          break;

        case SinglePixels:
          byte position;
          do {
            var pair = _Take(ref rest, 2);
            position = pair[0];
            picture[PixelOf(block, position % BlockPixels)] = pair[1];
          } while (position < LastPixel);
          break;
      }
  }

  /// <summary>The place by rows of the pixel that is number <paramref name="at"/> by columns, and the other way round.</summary>
  internal static int Transposed(int at) => at % BlockSize * BlockSize + at / BlockSize;

  private static void _DecodeTable(ref ReadOnlySpan<byte> rest, int count, scoped Span<byte> pixels) {
    var bits = IndexBits(count);
    var colors = _Take(ref rest, count);
    var indices = _Take(ref rest, BlockSize * bits);
    for (int i = 0, at = 0; i < BlockPixels; ++i, at += bits) {
      var word = indices[at / 8] | (at / 8 + 1 < indices.Length ? indices[at / 8 + 1] << 8 : 0);
      var index = word >> (at % 8) & ((1 << bits) - 1);
      pixels[i] = index < count ? colors[index] : throw new InvalidDataException("A Tiertex SEQ block uses a color its table does not have.");
    }
  }

  private static void _DecodeRuns(ref ReadOnlySpan<byte> rest, scoped Span<byte> pixels) {
    Span<sbyte> runs = stackalloc sbyte[BlockPixels];
    var count = 0;
    for (var covered = 0; covered < BlockPixels; ++count) {
      if (count == BlockPixels || count / 2 >= rest.Length)
        throw new InvalidDataException("The runs of a Tiertex SEQ block do not fill it.");

      runs[count] = (sbyte)((sbyte)(rest[count / 2] << (4 - 4 * (count % 2))) >> 4);
      covered += Math.Abs((int)runs[count]);
    }

    _Take(ref rest, (count + 1) / 2);
    foreach (var run in runs[..count]) {
      var length = Math.Min(Math.Abs((int)run), pixels.Length);
      if (run < 0)
        pixels[..length].Fill(_Take(ref rest, 1)[0]);
      else
        _Take(ref rest, run)[..length].CopyTo(pixels);

      pixels = pixels[length..];
    }
  }

  private static ReadOnlySpan<byte> _Take(ref ReadOnlySpan<byte> rest, int count) {
    if (rest.Length < count)
      throw new InvalidDataException("A Tiertex SEQ picture ends within a block.");

    var taken = rest[..count];
    rest = rest[count..];
    return taken;
  }
}
