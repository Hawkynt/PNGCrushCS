using System;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Avi;

/// <summary>AVIPALCHANGE records carried before a KMVC packet, in file order.</summary>
internal static class AviPaletteChanges {
  private static readonly CodecTag _Kmvc = CodecTag.FromCharacters("KMVC");

  internal static bool AppliesTo(MediaStreamInfo stream) =>
    stream.Kind == MediaStreamKind.Video && stream.Codec.EqualsIgnoringCase(_Kmvc);

  internal static int RecordLength(ReadOnlySpan<byte> data) {
    if (data.Length < 4)
      throw new InvalidDataException("Truncated AVI palette change header.");
    var count = data[1] == 0 ? 256 : data[1];
    var length = 4 + 4 * count;
    if (data[0] + count > 256 || data.Length < length)
      throw new InvalidDataException("Invalid AVI palette change entries.");
    return length;
  }

  internal static void Apply(ReadOnlySpan<byte> records, Span<byte> rgb) {
    while (!records.IsEmpty) {
      var length = RecordLength(records);
      var start = records[0];
      for (var i = 0; i < (length - 4) / 4; ++i)
        records.Slice(4 + i * 4, 3).CopyTo(rgb.Slice((start + i) * 3, 3));
      records = records[length..];
    }
  }
}
