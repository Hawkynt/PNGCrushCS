using System;
using System.Buffers.Binary;
using System.IO;

namespace FileFormat.Codecs.Lerc;

/// <summary>
/// The byte run-length code LERC2 stores its validity bit mask with.
/// </summary>
/// <remarks>
/// Converted from Esri's LERC library (Lerc2.cpp, BitStuffer2.cpp, Huffman.cpp, BitMask.cpp, RLE.cpp),
/// Apache License 2.0. The stream is a sequence of little-endian 16-bit counts: a positive count is
/// followed by that many literal bytes, a negative one by a single byte repeated that often, and
/// -32768 ends the stream.
/// </remarks>
internal static class Lerc2Rle {
  /// <summary>The count that terminates the stream.</summary>
  private const short EndOfStream = -32768;

  /// <summary>Runs shorter than this stay in literal mode, where they cost nothing extra.</summary>
  private const int MinNumEven = 5;

  /// <summary>Longest run one count can describe.</summary>
  private const int MaxRun = 32767;

  /// <summary>
  /// Expands a run-length stream over <paramref name="destination"/>. Bytes the stream does not reach
  /// keep their previous content, which is how a band reuses the mask of the band before it.
  /// </summary>
  /// <param name="source">The stream; it may extend past its end marker.</param>
  /// <param name="destination">The bit mask bytes to fill.</param>
  public static void Decompress(ReadOnlySpan<byte> source, Span<byte> destination) {
    if (source.Length < 2)
      throw _Truncated();

    var remaining = source.Length - 2;
    var pos = 0;
    var index = 0;
    var count = BinaryPrimitives.ReadInt16LittleEndian(source);
    pos += 2;

    while (count != EndOfStream) {
      var runLength = count <= 0 ? -count : count;
      var stored = count <= 0 ? 1 : runLength;
      if (remaining < stored + 2 || index + runLength > destination.Length)
        throw new InvalidDataException("Invalid LERC2 mask run-length data.");

      if (count > 0) {
        source.Slice(pos, runLength).CopyTo(destination[index..]);
        pos += runLength;
      } else
        destination.Slice(index, runLength).Fill(source[pos++]);

      index += runLength;
      remaining -= stored + 2;
      count = BinaryPrimitives.ReadInt16LittleEndian(source[pos..]);
      pos += 2;
    }
  }

  /// <summary>Run-length encodes <paramref name="source"/> exactly as the reference encoder does.</summary>
  /// <param name="source">The bytes to encode; must not be empty.</param>
  /// <returns>The encoded stream including its end marker.</returns>
  public static byte[] Compress(ReadOnlySpan<byte> source) {
    if (source.IsEmpty)
      throw new ArgumentException("Nothing to encode.", nameof(source));

    // A literal run costs two bytes per 32767 and a repeat run never grows, so this always fits.
    var output = new byte[source.Length + 2 * (source.Length / MaxRun + 2) + 4];
    var countPos = 0;
    var dst = 2;
    var oddCount = 0;
    var evenCount = 0;
    var odd = true;

    void WriteCount(int count) {
      BinaryPrimitives.WriteInt16LittleEndian(output.AsSpan(countPos), (short)count);
      countPos = dst;
      dst += 2;
    }

    var i = 0;
    for (; i < source.Length - 1; ++i) {
      if (source[i] != source[i + 1]) {
        output[dst++] = source[i];
        if (odd)
          ++oddCount;
        else {
          ++evenCount;
          WriteCount(-evenCount);
          odd = true;
          oddCount = 0;
          evenCount = 0;
        }
      } else if (!odd)
        ++evenCount;
      else {
        // Switch to a repeat run only when enough equal bytes follow to pay for the count.
        var foundEnough = false;
        if (i + MinNumEven < source.Length) {
          var k = 1;
          while (k < MinNumEven && source[i + k] == source[i])
            ++k;

          foundEnough = k >= MinNumEven;
        }

        if (!foundEnough) {
          output[dst++] = source[i];
          ++oddCount;
        } else {
          if (oddCount > 0)
            WriteCount(oddCount);

          odd = false;
          oddCount = 0;
          evenCount = 1;
        }
      }

      if (oddCount == MaxRun) {
        WriteCount(oddCount);
        oddCount = 0;
      }

      if (evenCount == MaxRun) {
        output[dst++] = source[i];
        WriteCount(-evenCount);
        evenCount = 0;
      }
    }

    output[dst++] = source[i];
    if (odd)
      WriteCount(oddCount + 1);
    else
      WriteCount(-(evenCount + 1));

    WriteCount(EndOfStream);
    return output.AsSpan(0, dst - 2).ToArray();
  }

  private static InvalidDataException _Truncated() => new("Truncated LERC2 mask run-length data.");
}
