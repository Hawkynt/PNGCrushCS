using System;
using System.Buffers.Binary;
using System.Text;

namespace FileFormat.Codecs;

/// <summary>
/// The plain QuickTime visual sample description an encoder hands the QuickTime writer when its codec
/// needs no extension atoms: size, tag, the 78-byte visual body and nothing else.
/// </summary>
/// <remarks>
/// Layout per Apple's QuickTime File Format, "Video Sample Description": six reserved bytes, data
/// reference index 1, version and vendor zero, temporal and spatial quality zero, width and height,
/// 72 dpi both ways, data size zero, one frame a sample, a Pascal-string compressor name of up to 31
/// characters, the depth, and colour table id -1 (none).
/// </remarks>
internal static class QuickTimeSampleEntry {

  private const int _BODY = 78;

  /// <summary>Builds the sample description of a <paramref name="width"/> by <paramref name="height"/> stream.</summary>
  /// <param name="tag">The four-character codec tag.</param>
  /// <param name="width">The picture width; at most 65535.</param>
  /// <param name="height">The picture height; at most 65535.</param>
  /// <param name="depth">24 for colour, 32 for colour with alpha.</param>
  /// <param name="name">The compressor name; cut to 31 bytes of ASCII.</param>
  internal static byte[] Visual(string tag, int width, int height, int depth, string name) {
    ArgumentNullException.ThrowIfNull(tag);
    ArgumentNullException.ThrowIfNull(name);
    if (tag.Length != 4)
      throw new ArgumentException("A QuickTime codec tag has four characters.", nameof(tag));

    var entry = new byte[8 + _BODY];
    var span = entry.AsSpan();
    BinaryPrimitives.WriteInt32BigEndian(span, entry.Length);
    Encoding.ASCII.GetBytes(tag, span[4..8]);
    var body = span[8..];
    BinaryPrimitives.WriteUInt16BigEndian(body[6..], 1);
    BinaryPrimitives.WriteUInt16BigEndian(body[24..], checked((ushort)width));
    BinaryPrimitives.WriteUInt16BigEndian(body[26..], checked((ushort)height));
    BinaryPrimitives.WriteUInt32BigEndian(body[28..], 0x00480000);
    BinaryPrimitives.WriteUInt32BigEndian(body[32..], 0x00480000);
    BinaryPrimitives.WriteUInt16BigEndian(body[40..], 1);
    var text = Encoding.ASCII.GetBytes(name.Length > 31 ? name[..31] : name);
    body[42] = (byte)text.Length;
    text.CopyTo(body[43..]);
    BinaryPrimitives.WriteUInt16BigEndian(body[74..], checked((ushort)depth));
    BinaryPrimitives.WriteUInt16BigEndian(body[76..], 0xFFFF);
    return entry;
  }
}
