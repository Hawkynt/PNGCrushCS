using System;
using System.IO;

namespace FileFormat.AmiraMesh;

/// <summary>The <c>HxByteRLE</c> section codec: per-byte run-length encoding.</summary>
/// <remarks>
/// A control byte with the high bit set is followed by <c>control &amp; 0x7F</c> literal bytes; any
/// other control byte is followed by one byte that is repeated <c>control</c> times. The decoder is
/// converted from ahds (<c>data_stream.py</c>, <c>byterle_decoder</c>, Apache-2.0); see
/// THIRD-PARTY-NOTICE.AmiraMesh.txt.
/// </remarks>
public static class AmiraMeshByteRle {

  /// <summary>The most bytes one control byte can describe.</summary>
  private const int _MAX_RUN = 0x7F;

  /// <summary>The largest output a compressed section of <paramref name="compressedLength"/> bytes can produce.</summary>
  /// <remarks>Every two input bytes yield at most <c>0x7F</c> output bytes, which bounds a declared size before anything is allocated.</remarks>
  public static long MaxDecodedLength(long compressedLength) => (compressedLength + 1) / 2 * _MAX_RUN;

  /// <summary>Decodes exactly <paramref name="output"/>.Length bytes; refuses a stream that runs short or overruns.</summary>
  public static void Decode(ReadOnlySpan<byte> source, Span<byte> output) {
    var i = 0;
    var j = 0;
    while (j < output.Length) {
      if (i >= source.Length)
        throw new InvalidDataException($"HxByteRLE section ends after {j} of {output.Length} bytes.");

      var control = source[i++];
      var count = control & _MAX_RUN;
      if (j + count > output.Length)
        throw new InvalidDataException("HxByteRLE run overruns the declared lattice size.");

      if ((control & 0x80) != 0) {
        if (i + count > source.Length)
          throw new InvalidDataException("HxByteRLE literal run is truncated.");

        source.Slice(i, count).CopyTo(output[j..]);
        i += count;
      } else {
        if (i >= source.Length)
          throw new InvalidDataException("HxByteRLE repeat run is truncated.");

        output.Slice(j, count).Fill(source[i++]);
      }

      j += count;
    }
  }

  /// <summary>Encodes <paramref name="source"/>: runs of three or more equal bytes repeat, everything else goes literal, and the last code is a repeat.</summary>
  public static byte[] Encode(ReadOnlySpan<byte> source) {
    using var output = new MemoryStream(source.Length / 2 + 16);
    var i = 0;
    while (i < source.Length) {
      var run = _RunLength(source, i);
      if (run >= 3) {
        output.WriteByte((byte)run);
        output.WriteByte(source[i]);
        i += run;
        continue;
      }

      var start = i;
      while (i < source.Length && i - start < _MAX_RUN && _RunLength(source, i) < 3)
        ++i;

      // The stream always ends on a repeat code: Bio-Formats finds the next slice by stepping past
      // the last code it read, which is only right when that code is two bytes long.
      var end = i == source.Length ? i - 1 : i;
      if (end > start) {
        output.WriteByte((byte)(0x80 | (end - start)));
        output.Write(source[start..end]);
      }

      if (end < i) {
        output.WriteByte(1);
        output.WriteByte(source[end]);
      }
    }

    return output.ToArray();
  }

  private static int _RunLength(ReadOnlySpan<byte> source, int start) {
    var value = source[start];
    var end = start + 1;
    while (end < source.Length && end - start < _MAX_RUN && source[end] == value)
      ++end;

    return end - start;
  }
}
