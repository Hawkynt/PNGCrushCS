using System;
using System.IO;
using FileFormat.Core;

namespace FileFormat.CastlesM;

/// <summary>Reads and writes the documented 2x2 tile commands used by Castles II M.</summary>
/// <remarks>
/// Tile order is assumed to be raster order. The six-bit grayscale samples are expanded by bit
/// replication and inverted (zero is white). Both choices remain subject to real-sample verification.
/// </remarks>
internal static class CastlesMTileCodec {

  private static readonly byte[] _GrayToCode = _BuildGrayToCode();

  public static bool IsIndependentFrame(ReadOnlySpan<byte> payload, int width, int height) {
    if (width <= 0 || height <= 0 || (width & 1) != 0 || (height & 1) != 0)
      return false;

    var tileCount = (width / 2) * (height / 2);
    var tile = 0;
    var independent = true;

    for (var at = 0; at < payload.Length;) {
      var opcode = payload[at++];
      if (opcode >= 0x80) {
        var skip = opcode & 0x7f;
        if (skip > tileCount - tile)
          return false;

        tile += skip;
        independent &= skip == 0;
        continue;
      }

      if (tile == tileCount)
        return false;

      if (opcode < 0x40) {
        if (payload.Length - at < 3 || payload[at] >= 0x40 || payload[at + 1] >= 0x40 || payload[at + 2] >= 0x40)
          return false;
        at += 3;
      }

      ++tile;
    }

    return independent && tile == tileCount;
  }

  public static byte[] Decode(
    ReadOnlySpan<byte> payload,
    int width,
    int height,
    ReadOnlySpan<byte> previous,
    out bool isIndependent
  ) {
    if (width <= 0 || height <= 0 || (width & 1) != 0 || (height & 1) != 0)
      throw new InvalidDataException($"Castles II M needs positive even dimensions, not {width}x{height}.");

    if (payload.Length > ushort.MaxValue)
      throw new InvalidDataException("The Castles II M frame exceeds its 16-bit payload length.");

    var pixelCount = checked(width * height);
    // Without a previous picture, each tile needs at least one byte. Reject impossible
    // geometry before allocating a buffer controlled by the file header.
    if (previous.IsEmpty && pixelCount / 4 > payload.Length)
      throw new InvalidDataException("The first Castles II M frame cannot cover the declared tile grid.");
    if (!previous.IsEmpty && previous.Length != pixelCount)
      throw new ArgumentException("The previous Castles II M picture has the wrong size.", nameof(previous));

    var output = new byte[pixelCount];
    if (!previous.IsEmpty)
      previous.CopyTo(output);

    var tilesWide = width / 2;
    var tileCount = checked(tilesWide * (height / 2));
    var tile = 0;
    var independent = true;
    Span<byte> values = stackalloc byte[4];

    for (var at = 0; at < payload.Length;) {
      var opcode = payload[at++];
      if (opcode >= 0x80) {
        var skip = opcode & 0x7f;
        if (skip > tileCount - tile)
          throw new InvalidDataException($"Castles II M skip opcode exceeds the {tileCount}-tile picture.");

        if (skip != 0) {
          if (previous.IsEmpty)
            throw new InvalidDataException("The first Castles II M picture cannot skip tiles without a previous picture.");
          independent = false;
        }

        tile += skip;
        continue;
      }

      if (tile >= tileCount)
        throw new InvalidDataException($"Castles II M contains more than {tileCount} tiles.");

      if (opcode < 0x40) {
        if (payload.Length - at < 3)
          throw new InvalidDataException("A Castles II M literal tile is missing its final three pixels.");

        values[0] = opcode;
        values[1] = payload[at++];
        values[2] = payload[at++];
        values[3] = payload[at++];
        if (values[1] >= 0x40 || values[2] >= 0x40 || values[3] >= 0x40)
          throw new InvalidDataException("A Castles II M literal tile contains a sample outside the six-bit range.");
      } else {
        values.Fill((byte)(opcode & 0x3f));
      }

      _WriteTile(output, width, tilesWide, tile, values);
      ++tile;
    }

    if (tile != tileCount)
      throw new InvalidDataException($"Castles II M picture covers {tile} of {tileCount} tiles.");

    isIndependent = independent;
    return output;
  }

  public static byte[] EncodeIntra(RawImage frame) {
    ArgumentNullException.ThrowIfNull(frame);
    if (frame.Format != PixelFormat.Gray8)
      throw new NotSupportedException($"Castles II M fixture encoding accepts Gray8 pictures, not {frame.Format}.");
    if (!frame.HasEnoughPixelData)
      throw new InvalidDataException("The Castles II M source picture does not contain enough grayscale samples.");
    if ((frame.Width & 1) != 0 || (frame.Height & 1) != 0)
      throw new NotSupportedException("Castles II M fixture encoding requires even picture dimensions.");

    using var output = new MemoryStream();
    Span<byte> values = stackalloc byte[4];
    var tilesWide = frame.Width / 2;
    var pixels = frame.PixelData;

    for (var tile = 0; tile < tilesWide * (frame.Height / 2); ++tile) {
      var tileX = tile % tilesWide;
      var tileY = tile / tilesWide;
      var top = tileY * 2 * frame.Width + tileX * 2;
      values[0] = _EncodeGray(pixels[top]);
      values[1] = _EncodeGray(pixels[top + 1]);
      values[2] = _EncodeGray(pixels[top + frame.Width]);
      values[3] = _EncodeGray(pixels[top + frame.Width + 1]);

      if (values[0] == values[1] && values[0] == values[2] && values[0] == values[3]) {
        output.WriteByte((byte)(0x40 | values[0]));
      } else {
        output.WriteByte(values[0]);
        output.Write(values[1..]);
      }

      if (output.Length > ushort.MaxValue)
        throw new InvalidDataException("The Castles II M intra picture exceeds its 16-bit frame payload length.");
    }

    return output.ToArray();
  }

  private static byte _EncodeGray(byte gray) {
    var code = _GrayToCode[gray];
    if (code == byte.MaxValue)
      throw new InvalidDataException($"Gray8 sample {gray} is not one of Castles II M's 64 grayscale shades.");

    return code;
  }

  private static void _WriteTile(Span<byte> output, int width, int tilesWide, int tile, ReadOnlySpan<byte> values) {
    var tileX = tile % tilesWide;
    var tileY = tile / tilesWide;
    var top = checked(tileY * 2 * width + tileX * 2);
    output[top] = _ToGray(values[0]);
    output[top + 1] = _ToGray(values[1]);
    output[top + width] = _ToGray(values[2]);
    output[top + width + 1] = _ToGray(values[3]);
  }

  private static byte _ToGray(byte sample) => (byte)(255 - _Expand6(sample));

  private static byte _Expand6(byte sample) => (byte)((sample << 2) | (sample >> 4));

  private static byte[] _BuildGrayToCode() {
    var result = new byte[256];
    Array.Fill(result, byte.MaxValue);
    for (var code = 0; code < 64; ++code)
      result[_ToGray((byte)code)] = (byte)code;
    return result;
  }
}
