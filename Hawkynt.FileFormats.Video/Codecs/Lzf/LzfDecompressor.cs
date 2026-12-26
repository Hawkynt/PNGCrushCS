using System;
using System.IO;

namespace FileFormat.Codecs.Lzf;

/// <summary>
/// Marc Lehmann's LZF, decompression only: a literal run of up to 32 bytes, or a back-reference of 3 to
/// 264 bytes up to 8 KiB back.
/// </summary>
/// <remarks>
/// The control byte's top three bits are the reference length less two — seven meaning a further length
/// byte follows — and its low five bits the high part of the distance less one; a top of zero is instead
/// a literal run of the low five bits plus one. Converted from FFmpeg's <c>libavcodec/lzf.c</c>,
/// LGPL-2.1-or-later (the definition it follows is liblzf's <c>lzf_d.c</c>, BSD-2-Clause); see
/// <c>THIRD-PARTY-NOTICE.FFmpeg.txt</c>. FFmpeg's loop is kept as it is, including its two quirks: it
/// stops once two or fewer input bytes remain, and the reference that crosses the requested size is
/// still copied whole, so the output can run up to 263 bytes past it.
/// </remarks>
internal static class LzfDecompressor {

  /// <summary>The most a single reference writes: a length of 7 + 2 plus a whole extension byte.</summary>
  internal const int MaximumOvershoot = 264;

  /// <summary>Decompresses until <paramref name="needed"/> bytes are produced or the input runs out.</summary>
  /// <param name="source">The compressed bytes.</param>
  /// <param name="needed">How many bytes the caller wants.</param>
  /// <param name="consumed">How many input bytes were read.</param>
  /// <returns>The bytes produced: possibly fewer than asked for, possibly slightly more.</returns>
  /// <exception cref="InvalidDataException">A literal run is cut short or a reference points before the start.</exception>
  internal static byte[] Decompress(ReadOnlySpan<byte> source, int needed, out int consumed) {
    ArgumentOutOfRangeException.ThrowIfNegative(needed);
    // The output grows with what the input actually produces, never with what a header claims.
    var output = new byte[Math.Min(needed, Math.Max(256, source.Length * 4)) + MaximumOvershoot];
    var length = 0;
    var at = 0;

    while (source.Length - at > 2 && length < needed) {
      int control = source[at++];
      if (control < 32) {
        var run = control + 1;
        if (source.Length - at < run)
          throw new InvalidDataException("LZF literal run is cut short.");
        _Ensure(ref output, length + run);
        source.Slice(at, run).CopyTo(output.AsSpan(length));
        at += run;
        length += run;
        continue;
      }

      var count = 2 + (control >> 5);
      var distance = ((control & 0x1F) << 8) + 1;
      if (count == 9)
        count += at < source.Length ? source[at++] : 0;
      distance += at < source.Length ? source[at++] : 0;
      if (distance > length)
        throw new InvalidDataException($"LZF reference reaches {distance} bytes back with only {length} written.");
      _Ensure(ref output, length + count);
      for (var i = 0; i < count; ++i, ++length)
        output[length] = output[length - distance];
    }

    consumed = at;
    Array.Resize(ref output, length);
    return output;
  }

  private static void _Ensure(ref byte[] buffer, int size) {
    if (size > buffer.Length)
      Array.Resize(ref buffer, Math.Max(size, buffer.Length * 2));
  }
}
