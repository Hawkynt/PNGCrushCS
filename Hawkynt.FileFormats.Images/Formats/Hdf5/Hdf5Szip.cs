using System;
using System.IO;

namespace FileFormat.Hdf5;

/// <summary>Reads chunks packed with Szip, the adaptive entropy coding of CCSDS 121.0-B by Robert Rice.</summary>
/// <remarks>Converted from <c>decode.c</c> and <c>sz_compat.c</c> of libaec (BSD-2-Clause).</remarks>
internal static class Hdf5Szip {

  private const uint _HIGH_BYTE_FIRST = 16;
  private const uint _PREDICTED = 32;

  /// <summary>Pairs of small numbers coded as one, by their sum.</summary>
  private const int _MOST_SECOND_EXTENSION = 90;

  /// <param name="data">Four bytes with the size, then the bits.</param>
  /// <param name="parameters">The options, how many pixels a block and how many bits a pixel has, and how many pixels a line.</param>
  /// <param name="size">How many bytes there may be at most.</param>
  public static byte[] Decode(byte[] data, uint[] parameters, int size) {
    if (parameters is not [var options, var stated, var bits, var line, ..])
      throw new InvalidDataException("The HDF5 Szip filter lacks its parameters.");
    if (stated is 0 or > 256 || (stated & 1) != 0 || bits is 0 or > 32 and not 64 || line is 0 or > 4096)
      throw new InvalidDataException($"An HDF5 chunk is packed with Szip in blocks of {stated} pixels, with {bits} bits each and {line} a line.");

    var cursor = new Hdf5Cursor(data);
    var length = cursor.Int();
    if (length > size)
      throw new InvalidDataException($"A chunk packed with Szip has {length} bytes instead of {size}.");

    // Wide pixels are packed as four or eight planes of bytes.
    var planes = bits is 32 or 64 ? (int)bits / 8 : 1;
    var depth = planes > 1 ? 8 : (int)bits;
    var sizeOfSample = depth > 16 ? 4 : depth > 8 ? 2 : 1;
    var block = (int)stated;
    var blocks = ((int)line + block - 1) / block;
    var count = (int)length / sizeOfSample;
    var lines = (count + (int)line - 1) / (int)line;
    var bitsLeft = new Hdf5BitReader(data.AsSpan(cursor.Position));
    var samples = new uint[blocks * block];
    var result = new byte[length];
    for (int row = 0, done = 0; row < lines; ++row) {
      // Lines are filled up to whole blocks.
      _ReadLine(ref bitsLeft, samples, block, blocks, depth, (options & _PREDICTED) != 0);
      for (var i = 0; i < line && done < count; ++i, ++done) {
        var at = done * sizeOfSample;
        for (var b = 0; b < sizeOfSample; ++b)
          result[at + b] = (byte)(samples[i] >> 8 * ((options & _HIGH_BYTE_FIRST) != 0 ? sizeOfSample - 1 - b : b));
      }
    }

    if (planes == 1)
      return result;

    var together = new byte[length];
    var pixels = (int)length / planes;
    for (var plane = 0; plane < planes; ++plane)
      for (var i = 0; i < pixels; ++i)
        together[i * planes + plane] = result[plane * pixels + i];

    return together;
  }

  private static void _ReadLine(ref Hdf5BitReader bits, uint[] samples, int block, int blocks, int depth, bool isPredicted) {
    var sizeOfId = depth > 16 ? 5 : depth > 8 ? 4 : 3;
    var uncoded = (1 << sizeOfId) - 1;
    for (var b = 0; b < blocks;) {
      var at = b * block;
      var end = at + block;
      var hasReference = isPredicted && b == 0;
      var id = (int)bits.Read(sizeOfId);
      if (id == uncoded) {
        for (; at < end; ++at)
          samples[at] = bits.Read(depth);

        ++b;
        continue;
      }

      var isPaired = id == 0 && bits.Read(1) != 0;
      if (hasReference)
        samples[at++] = bits.Read(depth);

      if (id > 0) {
        var low = id - 1;
        for (var i = at; i < end; ++i)
          samples[i] = (uint)bits.CountZeros() << low;
        for (var i = at; low > 0 && i < end; ++i)
          samples[i] += bits.Read(low);
      } else if (isPaired) {
        while (at < end) {
          var pair = bits.CountZeros();
          if (pair > _MOST_SECOND_EXTENSION)
            throw new InvalidDataException("A chunk packed with Szip has a pair that does not exist.");

          // Pairs are numbered by their sum, and among those of one sum by the second.
          var sum = 0;
          for (; pair > sum; ++sum)
            pair -= sum + 1;
          if ((at & 1) == 0)
            samples[at++] = (uint)(sum - pair);

          samples[at++] = (uint)pair;
        }
      } else {
        const int restOfSegment = 5;
        var zeros = bits.CountZeros() + 1;
        zeros = zeros == restOfSegment ? Math.Min(blocks - b, 64 - b % 64) : zeros > restOfSegment ? zeros - 1 : zeros;
        if (zeros > blocks - b)
          throw new InvalidDataException("A chunk packed with Szip has more empty blocks than there is room for.");

        samples.AsSpan(at, (b + zeros) * block - at).Clear();
        b += zeros;
        continue;
      }

      ++b;
    }

    if (isPredicted)
      _AddUp(samples, depth);
  }

  /// <summary>Turns distances from the sample before, folded into numbers without a sign, back into samples.</summary>
  private static void _AddUp(uint[] samples, int depth) {
    var most = (uint)((1UL << depth) - 1);
    var value = samples[0];
    for (var i = 1; i < samples.Length; ++i) {
      var distance = samples[i];
      var isUpper = value > most / 2;
      var room = isUpper ? most - value : value;
      if ((distance >> 1) + (distance & 1) <= room)
        value = (distance & 1) == 0 ? value + (distance >> 1) : value - (distance >> 1) - 1;
      else
        value = isUpper ? most - distance : distance;

      samples[i] = value;
    }
  }
}
