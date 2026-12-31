using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;

namespace FileFormat.Codecs.Jpeg2000;

/// <summary>The codestreams of one coded picture, and the JP2 header it brings itself.</summary>
/// <param name="Header">The body of the sample's own <c>jp2h</c> box, or null.</param>
/// <param name="Codestreams">One codestream, or the two fields of a field-coded picture in stored order.</param>
/// <remarks>
/// Three wrappings are in use: a bare codestream (AVI), contiguous codestream boxes (ISO/IEC 15444-3) and a
/// whole JP2 file (what FFmpeg's encoder puts into a sample).
/// </remarks>
internal readonly record struct Jpeg2000Sample(byte[]? Header, IReadOnlyList<ReadOnlyMemory<byte>> Codestreams) {

  internal static Jpeg2000Sample Parse(ReadOnlyMemory<byte> data) {
    if (_IsCodestream(data.Span))
      return new(null, [data]);

    byte[]? header = null;
    var codestreams = new List<ReadOnlyMemory<byte>>();
    for (var rest = data; !rest.IsEmpty;) {
      var span = rest.Span;
      if (span.Length < 8)
        throw new InvalidDataException("A JPEG 2000 sample ends inside a box header.");

      ulong length = BinaryPrimitives.ReadUInt32BigEndian(span);
      var start = 8;
      if (length == 1 && span.Length >= 16) {
        length = BinaryPrimitives.ReadUInt64BigEndian(span[8..]);
        start = 16;
      } else if (length == 0)
        length = (ulong)span.Length;

      if (length < (ulong)start || length > (ulong)span.Length)
        throw new InvalidDataException("A JPEG 2000 sample is neither a codestream nor a run of whole boxes.");

      var body = rest[start..(int)length];
      if (span.Slice(4, 4).SequenceEqual("jp2h"u8))
        header ??= body.ToArray();
      else if (span.Slice(4, 4).SequenceEqual("jp2c"u8)) {
        if (!_IsCodestream(body.Span))
          throw new InvalidDataException("A JPEG 2000 codestream box does not hold a codestream.");
        codestreams.Add(body);
      }

      rest = rest[(int)length..];
    }

    return codestreams.Count switch {
      0 => throw new InvalidDataException("A JPEG 2000 sample holds no codestream."),
      > 2 => throw new NotSupportedException($"A JPEG 2000 sample holds {codestreams.Count} codestreams; a picture has one, or two when it is field-coded."),
      _ => new(header, codestreams),
    };
  }

  private static bool _IsCodestream(ReadOnlySpan<byte> data) => data.StartsWith((ReadOnlySpan<byte>)[0xFF, 0x4F, 0xFF, 0x51]);
}
