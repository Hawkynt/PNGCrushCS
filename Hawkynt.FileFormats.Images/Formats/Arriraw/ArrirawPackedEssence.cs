using System;
using System.Buffers.Binary;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Codecs.Arriraw;

/// <summary>Packs and unpacks ARRIRAW approximately-logarithmic photosite codes without colour processing.</summary>
/// <remarks>
/// SMPTE RDD 54:2022 section 6.2.1 defines three packing modes. Ordinary 12-bit packing (also
/// RDD 30:2014 section 6.2) exchanges adjacent samples; reverse 12-bit and 13-bit packing do not.
/// The bytes of each 32-bit word are little-endian, but the samples traverse those words from the
/// most significant bit. The returned mosaic contains stored codes, not linear light.
/// </remarks>
internal static class ArrirawPackedEssence {
  internal static RawImage Decode(ReadOnlySpan<byte> data, int width, int height, int precision, bool swapPairs, RawCfaPattern phase = RawCfaPattern.Grbg) {
    if (precision is not (12 or 13) || (precision == 13 && swapPairs))
      throw new NotSupportedException($"ARRIRAW does not define packed {precision}-bit samples with adjacent swap={swapPairs}.");

    var cfa = new RawCfaInfo(phase, precision);
    var samples = (long)width * height;
    if (width <= 0 || height <= 0 || samples > Array.MaxLength / 2)
      throw new InvalidDataException($"ARRIRAW cannot hold a {width}x{height} sensor mosaic.");

    var bits = samples * precision;
    if ((bits & 31) != 0)
      throw new InvalidDataException("ARRIRAW packed essence must contain a complete number of 32-bit words.");
    if (data.Length != bits / 8)
      throw new InvalidDataException($"ARRIRAW packed essence needs {bits / 8} bytes; received {data.Length}.");

    var output = new byte[(int)samples * 2];
    var mask = (1UL << precision) - 1;
    var reservoir = 0UL;
    var available = 0;
    var offset = 0;
    for (var i = 0; i < (int)samples; ++i) {
      if (available < precision) {
        reservoir = (reservoir << 32) | BinaryPrimitives.ReadUInt32LittleEndian(data[offset..]);
        offset += 4;
        available += 32;
      }

      available -= precision;
      var sample = (ushort)((reservoir >> available) & mask);
      var destination = swapPairs ? i ^ 1 : i;
      BinaryPrimitives.WriteUInt16LittleEndian(output.AsSpan(destination * 2), sample);
    }

    return new() {
      Width = width,
      Height = height,
      Format = PixelFormat.Cfa16,
      CfaInfo = cfa,
      PixelData = output,
    };
  }

  internal static byte[] Encode(RawImage frame, int precision, bool swapPairs, RawCfaPattern phase) {
    ArgumentNullException.ThrowIfNull(frame);
    if (precision is not (12 or 13) || (precision == 13 && swapPairs))
      throw new NotSupportedException($"ARRIRAW does not define packed {precision}-bit samples with adjacent swap={swapPairs}.");

    var cfa = new RawCfaInfo(phase, precision);
    if (frame.Format != PixelFormat.Cfa16 || frame.CfaInfo != cfa)
      throw new InvalidDataException("ARRIRAW requires a CFA16 mosaic with the requested phase and sample precision.");

    var samples = (long)frame.Width * frame.Height;
    if (frame.Width <= 0 || frame.Height <= 0 || samples > Array.MaxLength / 2 || frame.PixelData.Length != samples * 2)
      throw new InvalidDataException("ARRIRAW requires a complete sensor mosaic of valid dimensions.");

    var bits = samples * precision;
    if ((bits & 31) != 0)
      throw new InvalidDataException("ARRIRAW packed essence must contain a complete number of 32-bit words.");

    var output = new byte[(int)(bits / 8)];
    var maximum = (1 << precision) - 1;
    var reservoir = 0UL;
    var available = 0;
    var offset = 0;
    for (var i = 0; i < (int)samples; ++i) {
      var source = swapPairs ? i ^ 1 : i;
      var sample = BinaryPrimitives.ReadUInt16LittleEndian(frame.PixelData.AsSpan(source * 2));
      if (sample > maximum)
        throw new InvalidDataException($"ARRIRAW sample {source} exceeds {precision}-bit precision.");

      reservoir = (reservoir << precision) | sample;
      available += precision;
      if (available < 32)
        continue;

      available -= 32;
      BinaryPrimitives.WriteUInt32LittleEndian(output.AsSpan(offset), (uint)(reservoir >> available));
      offset += 4;
    }

    return output;
  }
}
