using System;
using System.Buffers.Binary;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Codecs.Rl2;

/// <summary>What every picture of one RL2 stream starts from: the drawing offset, the palette and, if there is one, the background.</summary>
/// <remarks>Converted from FFmpeg's <c>libavcodec/rl2.c</c> (Sascha Sommer, 2008, LGPL-2.1-or-later).</remarks>
internal sealed class Rl2Canvas(int start, byte[] palette, byte[]? background) {

  public const int Width = 320;
  public const int Height = 200;
  public const int Pixels = Width * Height;
  public const int PaletteBytes = 768;

  /// <summary>The bytes before the background: drawing offset, colour count and palette.</summary>
  public const int FixedBytes = 2 + 4 + PaletteBytes;

  /// <summary>The index every painted pixel carries over a background, and the bit that marks a run in the code.</summary>
  public const byte HighHalf = 0x80;

  public int Start => start;
  public byte[] Palette => palette;
  public byte[]? Background => background;

  public static Rl2Canvas Parse(ReadOnlySpan<byte> configuration) {
    if (configuration.Length < FixedBytes)
      throw new InvalidDataException($"An RL2 stream carries {configuration.Length} bytes of configuration, short of the {FixedBytes} its palette needs.");

    var start = BinaryPrimitives.ReadUInt16LittleEndian(configuration);
    if (start >= Pixels)
      throw new InvalidDataException($"RL2 states the drawing offset {start}, outside its {Width}x{Height} picture.");

    var palette = configuration.Slice(6, PaletteBytes).ToArray();
    var coded = configuration[FixedBytes..];
    return new(start, palette, coded.IsEmpty ? null : new Rl2Canvas(0, palette, null).Decode(coded));
  }

  /// <summary>Draws one picture: a byte below 0x80 is a pixel, any other a run whose length follows; the length zero ends the picture.</summary>
  public byte[] Decode(ReadOnlySpan<byte> data) {
    var output = background is null ? new byte[Pixels] : background.AsSpan().ToArray();
    var high = background is null ? (byte)0 : HighHalf;
    var at = 0;
    for (var position = start; position < Pixels;) {
      if (at >= data.Length)
        throw new InvalidDataException("An RL2 picture ends before it is complete.");

      var value = data[at++];
      var length = 1;
      if (value >= HighHalf) {
        if (at >= data.Length)
          throw new InvalidDataException("An RL2 run ends before its length.");

        length = data[at++];
        if (length == 0)
          break;

        value &= 0x7F;
      }

      // Films of the game run past the last pixel; the rest of such a run is dropped.
      length = Math.Min(length, Pixels - position);
      if (value != 0 || background is null)
        output.AsSpan(position, length).Fill((byte)(value | high));

      position += length;
    }

    return output;
  }

  public static void Validate(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    if (stream.Kind != MediaStreamKind.Video || stream.Width != Width || stream.Height != Height)
      throw new NotSupportedException($"RL2 pictures are always {Width}x{Height}, not {stream.Width}x{stream.Height}.");
  }
}
