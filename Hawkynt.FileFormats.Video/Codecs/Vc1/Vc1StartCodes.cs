using System;
using System.Buffers.Binary;

namespace FileFormat.Codecs.Vc1;

/// <summary>
/// The start-code framing of Advanced profile byte streams (SMPTE 421M Annex E): locating the
/// <c>00 00 01 xx</c> markers that begin each bitstream data unit, and removing the emulation prevention
/// bytes inside a unit.
/// </summary>
/// <remarks>
/// Converted from FFmpeg's <c>find_next_marker</c>, <c>avpriv_find_start_code</c> and <c>vc1_unescape_buffer</c>
/// (LGPL-2.1-or-later), whose exact behaviour at the unit edges this keeps: a marker is any start code whose
/// suffix byte is 0x00-0xFF following <c>00 00 01</c>, and <c>03</c> is removed only when it follows two zero bytes,
/// is not the last byte, and is followed by a byte below four.
/// </remarks>
internal static class Vc1StartCodes {

  /// <summary>Whether a 32-bit value is a VC-1 marker (<c>0x000001xx</c>).</summary>
  internal static bool IsMarker(uint value) => (value & ~0xFFu) == 0x100;

  /// <summary>The 32-bit big-endian value at <paramref name="offset"/>, or all ones (no marker) when fewer than four bytes are left.</summary>
  internal static uint ReadMarker(ReadOnlySpan<byte> data, int offset)
    => offset >= 0 && data.Length - offset >= 4 ? BinaryPrimitives.ReadUInt32BigEndian(data[offset..]) : 0xFFFFFFFFu;

  /// <summary>The offset of the next marker at or after <paramref name="from"/>, or the data length when there is none.</summary>
  internal static int FindNextMarker(ReadOnlySpan<byte> data, int from) {
    var end = data.Length;
    if (end - from < 4)
      return end;

    var state = 0xFFFFFFFFu;
    var p = from;
    for (var i = 0; i < 3; ++i) {
      var temp = state << 8;
      state = temp + data[p++];
      if (temp == 0x100 || p == end)
        return IsMarker(state) ? p - 4 : end;
    }

    while (p < end) {
      if (data[p - 1] > 1)
        p += 3;
      else if (data[p - 2] != 0)
        p += 2;
      else if ((data[p - 3] | (data[p - 1] - 1)) != 0)
        ++p;
      else {
        ++p;
        break;
      }
    }

    p = Math.Min(p, end) - 4;
    state = ReadMarker(data, p);
    return IsMarker(state) ? p : end;
  }

  /// <summary>Copies a unit's payload with its emulation prevention bytes removed.</summary>
  internal static byte[] Unescape(ReadOnlySpan<byte> source) {
    var result = new byte[source.Length];
    var size = source.Length;
    if (size < 4) {
      source.CopyTo(result);
      return result;
    }

    var written = 0;
    for (var i = 0; i < size; ++i) {
      if (source[i] == 3 && i >= 2 && source[i - 1] == 0 && source[i - 2] == 0 && i < size - 1 && source[i + 1] < 4) {
        result[written++] = source[i + 1];
        ++i;
      } else
        result[written++] = source[i];
    }
    return result.AsSpan(0, written).ToArray();
  }
}
