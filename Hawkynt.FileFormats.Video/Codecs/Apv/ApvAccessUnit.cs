using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;

namespace FileFormat.Codecs.Apv;

/// <summary>One primitive bitstream unit of an access unit, RFC 9924, 5.3.2 and 5.3.3.</summary>
/// <param name="Type"><c>pbu_type</c>, Table 3.</param>
/// <param name="GroupId"><c>group_id</c>, which ties frames to the metadata describing them.</param>
/// <param name="Offset">Where the PBU's payload — the bytes after its four-byte header — starts in the access unit.</param>
/// <param name="Length">The payload's length.</param>
internal readonly record struct ApvPbu(int Type, int GroupId, int Offset, int Length) {

  internal const int PRIMARY_FRAME = 1;
  internal const int NON_PRIMARY_FRAME = 2;
  internal const int PREVIEW_FRAME = 25;
  internal const int DEPTH_FRAME = 26;
  internal const int ALPHA_FRAME = 27;
  internal const int ACCESS_UNIT_INFORMATION = 65;
  internal const int METADATA = 66;
  internal const int FILLER = 67;

  /// <summary>Whether the PBU carries <c>frame()</c>: types 1, 2 and 25 to 27.</summary>
  internal bool IsFrame => this.Type is PRIMARY_FRAME or NON_PRIMARY_FRAME or (>= PREVIEW_FRAME and <= ALPHA_FRAME);
}

/// <summary>
/// Splits an access unit, RFC 9924, 5.3.1, into its primitive bitstream units.
/// </summary>
/// <remarks>
/// An access unit as a packet carries it: the four bytes <c>aPv1</c> and then <c>pbu_size</c>-prefixed
/// PBUs to its end. The four-byte <c>au_size</c> of the raw bitstream format (Annex A) and of an MP4
/// sample is the container's framing and is removed by the container before a packet gets here.
/// <para/>
/// A PBU whose <c>reserved_zero_8bits</c> is set is left out: 5.3.3 requires a decoder to ignore it,
/// because it belongs to a later version of the format.
/// </remarks>
internal static class ApvAccessUnit {

  /// <summary><c>aPv1</c>.</summary>
  internal const uint SIGNATURE = 0x61507631;

  internal static List<ApvPbu> Split(ReadOnlySpan<byte> accessUnit) {
    if (accessUnit.Length < 4 || BinaryPrimitives.ReadUInt32BigEndian(accessUnit) != SIGNATURE)
      throw new InvalidDataException("An APV access unit does not begin with the signature 'aPv1', RFC 9924, 5.3.1.");

    var units = new List<ApvPbu>();
    var at = 4;
    while (at < accessUnit.Length) {
      if (accessUnit.Length - at < 8)
        throw new InvalidDataException($"An APV access unit ends {accessUnit.Length - at} bytes into a PBU's size and header.");

      var size = BinaryPrimitives.ReadUInt32BigEndian(accessUnit[at..]);
      at += 4;
      if (size == uint.MaxValue)
        throw new NotSupportedException("An APV PBU states pbu_size 0xFFFFFFFF, which RFC 9924, 5.3.1 reserves.");

      if (size < 4 || size > (uint)(accessUnit.Length - at))
        throw new InvalidDataException($"An APV PBU states pbu_size {size} with {accessUnit.Length - at} bytes of the access unit left.");

      var type = accessUnit[at];
      var group = BinaryPrimitives.ReadUInt16BigEndian(accessUnit[(at + 1)..]);
      var reserved = accessUnit[at + 3];
      if (reserved == 0)
        units.Add(new(type, group, at + 4, (int)size - 4));

      at += (int)size;
    }

    return units;
  }
}
