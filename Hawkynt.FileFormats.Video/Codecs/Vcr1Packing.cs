using System;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>Shared VCR1 frame geometry and bounded packet sizes.</summary>
internal static class Vcr1Packing {

  internal static (int Pixels, int PacketSize) Geometry(MediaStreamInfo stream) {
    var (width, height) = (stream.Width, stream.Height);
    if (width <= 0 || height <= 0 || width % 8 != 0 || height % 4 != 0)
      throw new NotSupportedException($"VCR1 requires a positive width divisible by 8 and height divisible by 4; received {width}x{height}.");

    var pixels = (long)width * height;
    if (pixels > int.MaxValue || pixels + pixels / 8 > Array.MaxLength)
      throw new NotSupportedException($"VCR1 picture {width}x{height} exceeds the managed frame size limit.");

    var packetSize = 32L + height + pixels * 5 / 8;
    if (packetSize > Array.MaxLength)
      throw new NotSupportedException($"VCR1 packet for {width}x{height} exceeds the managed packet size limit.");

    return ((int)pixels, (int)packetSize);
  }
}
