using System;
using System.Buffers.Binary;
using System.IO;
using FileFormat.Codecs.Hap;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>Decodes RivaTuner Video's bottom-up BC1, solid, repeat and raw texture blocks.</summary>
/// <remarks>Packet framing adapted from FFmpeg's LGPL-2.1-or-later RTV1 decoder by Paul B Mahol (2023).
/// See RTV1.md and THIRD-PARTY-NOTICE.Rtv1.txt. The unused BGR0 byte is not exposed as alpha.</remarks>
public sealed class Rtv1VideoDecoder : IVideoCodecDecoder<Rtv1VideoDecoder> {
  internal const int MaximumImageBytes = 256 * 1024 * 1024;
  private static readonly CodecTag _Tag = CodecTag.FromCharacters("RTV1");

  public static string CodecName => "RivaTuner Video (RTV1)";

  public static bool Accepts(MediaStreamInfo stream) => stream.Kind == MediaStreamKind.Video && stream.Codec.EqualsIgnoringCase(_Tag);

  public static Rtv1VideoDecoder Create(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    return new();
  }

  internal static bool ValidSize(int width, int height)
    => width > 0 && height > 0 && (long)width * height <= MaximumImageBytes / 3;

  public bool TryDecode(CodedPacket packet, out RawImage frame) {
    var data = packet.Data.Span;
    if (data.IsEmpty) {
      frame = null!;
      return false;
    }

    if (data.Length < 22 || !data[..4].SequenceEqual("DXT1"u8))
      throw new InvalidDataException("RTV1 requires a DXT1 frame header and at least 22 bytes.");

    var flags = BinaryPrimitives.ReadUInt32LittleEndian(data[4..]);
    var width = BinaryPrimitives.ReadInt32LittleEndian(data[8..]);
    var height = BinaryPrimitives.ReadInt32LittleEndian(data[12..]);
    if (!ValidSize(width, height))
      throw new InvalidDataException($"RTV1 picture size {width}x{height} is invalid or exceeds the image limit.");

    var blocksX = (width + 3) / 4;
    var blocksY = (height + 3) / 4;
    var blockCount = blocksX * blocksY;
    // Even a maximal repeat consumes four bytes per 65535 blocks.
    if ((long)(data.Length - 16) / 4 * ushort.MaxValue < blockCount)
      throw new InvalidDataException("RTV1 packet is too short for the declared picture.");

    var pixels = new byte[width * height * 3];
    Span<byte> stored = stackalloc byte[8];
    stored.Clear();
    Span<byte> tile = stackalloc byte[48];
    var remaining = data[16..];
    var run = 0;
    for (var index = 0; index < blockCount; ++index) {
      if (run == 0) {
        if (remaining.Length < 4)
          throw new InvalidDataException("RTV1 block command is truncated.");
        var a = BinaryPrimitives.ReadUInt16LittleEndian(remaining);
        var b = BinaryPrimitives.ReadUInt16LittleEndian(remaining[2..]);
        var endpoints = remaining[..4];
        remaining = remaining[4..];

        if (a == b && flags != 0) {
          endpoints.CopyTo(stored);
          stored[4..].Clear();
        } else if (a == 1 && b == ushort.MaxValue) {
          if (remaining.Length < 48)
            throw new InvalidDataException("RTV1 raw tile is truncated.");
          _CopyTile(remaining[..48], pixels, width, height, blocksX, blocksY, index);
          remaining = remaining[48..];
          continue;
        } else if (a == 0 && b != 0) {
          if (b > blockCount - index)
            throw new InvalidDataException("RTV1 repeat exceeds the picture.");
          run = b;
        } else {
          if (remaining.Length < 4)
            throw new InvalidDataException("RTV1 BC1 selectors are truncated.");
          endpoints.CopyTo(stored);
          remaining[..4].CopyTo(stored[4..]);
          remaining = remaining[4..];
        }
        _DecodeBlock(stored, tile);
      }

      _CopyTile(tile, pixels, width, height, blocksX, blocksY, index);
      if (run != 0)
        --run;
    }

    frame = new() { Width = width, Height = height, Format = PixelFormat.Bgr24, PixelData = pixels };
    return true;
  }

  internal static void DecodeBlock(ReadOnlySpan<byte> block, Span<byte> tile) => _DecodeBlock(block, tile);

  private static void _DecodeBlock(ReadOnlySpan<byte> block, Span<byte> tile) {
    Span<byte> b = stackalloc byte[4];
    Span<byte> g = stackalloc byte[4];
    Span<byte> r = stackalloc byte[4];
    // FFmpeg writes texture RGB bytes directly into its BGR0 output.
    HapBlockDecoding.BuildPalette(block, b, g, r);
    var selectors = BinaryPrimitives.ReadUInt32LittleEndian(block[4..]);
    for (var i = 0; i < 16; ++i) {
      var index = (int)(selectors & 3);
      selectors >>= 2;
      tile[i * 3] = b[index];
      tile[i * 3 + 1] = g[index];
      tile[i * 3 + 2] = r[index];
    }
  }

  private static void _CopyTile(ReadOnlySpan<byte> tile, Span<byte> pixels, int width, int height, int blocksX, int blocksY, int index) {
    var x = index % blocksX * 4;
    var bottom = blocksY * 4 - 1 - index / blocksX * 4;
    var count = Math.Min(4, width - x) * 3;
    for (var row = 0; row < 4; ++row) {
      var y = bottom - row;
      if (y >= height)
        continue;
      tile.Slice(row * 12, count).CopyTo(pixels.Slice((y * width + x) * 3, count));
    }
  }
}
