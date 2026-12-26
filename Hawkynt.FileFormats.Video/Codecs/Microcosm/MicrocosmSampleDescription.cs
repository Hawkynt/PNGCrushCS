using System;
using System.Buffers.Binary;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>
/// The QuickTime sample description a Microcosm encoder hands its container: the visual sample entry
/// with the codec's 16-byte <c>Mczm</c> extension atom, laid out as in the public sample.
/// </summary>
/// <remarks>
/// The 86-byte entry carries version 1, revision 1, vendor <c>Thry</c>, spatial quality 0x400, the
/// compressor name <c>Microcosm</c> and the depth of the source pixel format; the extension atom holds
/// version 0x00010001 and the source pixel format code; four zero bytes end the list of extensions.
/// The decoder needs none of it to decode a frame.
/// </remarks>
internal static class MicrocosmSampleDescription {

  internal static readonly CodecTag Tag = CodecTag.FromCharacters("Mczm");

  private const int _VISUAL_ENTRY_SIZE = 86;
  private const int _EXTENSION_SIZE = 16;
  private const int _TERMINATOR_SIZE = 4;
  private const uint _EXTENSION_VERSION = 0x00010001;

  /// <summary>
  /// The source pixel format code and sample-entry depth of a coded layout: depth codes 0x20 (ARGB) and
  /// 0x18 (RGB), and the OSTypes <c>b64a</c> and <c>b48r</c> for sixteen-bit RGBA and RGB.
  /// </summary>
  internal static (uint Format, int Depth) SourceFormat(int channels, int bits) => (channels, bits) switch {
    (4, 8) => (0x20, 32),
    (3, 8) => (0x18, 24),
    (4, 16) => (0x62363461, 64), // 'b64a'
    (3, 16) => (0x62343872, 48), // 'b48r'
    (1, 8) => (0x28, 40),
    (1, 16) => (0x62313667, 40), // 'b16g'; QuickTime has no grey depth beyond 8 bits, so the 8-bit grey depth is stated
    _ => throw new NotSupportedException($"No Microcosm source format codes {channels} channel(s) of {bits} bits here."),
  };

  /// <summary>
  /// Reads the layout a request names when it is itself a Microcosm sample description with the codec's extension
  /// atom (as when re-encoding a Microcosm stream). Returns false for anything else.
  /// </summary>
  internal static bool TryReadSourceFormat(MediaStreamInfo stream, out (int Channels, int Bits) layout) {
    layout = default;
    if (!stream.Codec.Equals(Tag))
      return false;
    var data = stream.CodecPrivateData.Span;
    if (data.Length < _VISUAL_ENTRY_SIZE + _EXTENSION_SIZE)
      return false;
    var extension = data[_VISUAL_ENTRY_SIZE..];
    if (BinaryPrimitives.ReadUInt32BigEndian(extension) != _EXTENSION_SIZE || !extension.Slice(4, 4).SequenceEqual("Mczm"u8))
      return false;
    layout = BinaryPrimitives.ReadUInt32BigEndian(extension[12..]) switch {
      0x20 or 0x41424752 or 0x42475241 or 0x52474241 => (4, 8), // 32-bit ARGB, 'ABGR', 'BGRA', 'RGBA'
      0x18 or 0x32344247 => (3, 8), // 24-bit RGB, '24BG'
      0x28 => (1, 8),
      0x62363461 => (4, 16),
      0x62343872 => (3, 16),
      0x62313667 => (1, 16),
      _ => default,
    };
    return layout != default;
  }

  public static MediaStreamInfo Describe(MediaStreamInfo requested, int channels, int bits) {
    var (format, depth) = SourceFormat(channels, bits);
    var entry = new byte[_VISUAL_ENTRY_SIZE + _EXTENSION_SIZE + _TERMINATOR_SIZE];
    BinaryPrimitives.WriteUInt32BigEndian(entry, (uint)entry.Length);
    "Mczm"u8.CopyTo(entry.AsSpan(4));
    BinaryPrimitives.WriteUInt16BigEndian(entry.AsSpan(14), 1); // data reference index
    BinaryPrimitives.WriteUInt16BigEndian(entry.AsSpan(16), 1); // version
    BinaryPrimitives.WriteUInt16BigEndian(entry.AsSpan(18), 1); // revision
    "Thry"u8.CopyTo(entry.AsSpan(20)); // vendor
    BinaryPrimitives.WriteUInt32BigEndian(entry.AsSpan(28), 0x400); // spatial quality
    BinaryPrimitives.WriteUInt16BigEndian(entry.AsSpan(32), (ushort)requested.Width);
    BinaryPrimitives.WriteUInt16BigEndian(entry.AsSpan(34), (ushort)requested.Height);
    BinaryPrimitives.WriteUInt32BigEndian(entry.AsSpan(36), 0x00480000); // 72 dpi
    BinaryPrimitives.WriteUInt32BigEndian(entry.AsSpan(40), 0x00480000);
    BinaryPrimitives.WriteUInt16BigEndian(entry.AsSpan(48), 1); // frame count
    ReadOnlySpan<byte> name = "Microcosm"u8;
    entry[50] = (byte)name.Length;
    name.CopyTo(entry.AsSpan(51));
    BinaryPrimitives.WriteUInt16BigEndian(entry.AsSpan(82), (ushort)depth);
    BinaryPrimitives.WriteUInt16BigEndian(entry.AsSpan(84), 0xFFFF); // no colour table

    var extension = entry.AsSpan(_VISUAL_ENTRY_SIZE);
    BinaryPrimitives.WriteUInt32BigEndian(extension, _EXTENSION_SIZE);
    "Mczm"u8.CopyTo(extension[4..]);
    BinaryPrimitives.WriteUInt32BigEndian(extension[8..], _EXTENSION_VERSION);
    BinaryPrimitives.WriteUInt32BigEndian(extension[12..], format);

    return new() {
      Index = requested.Index,
      Kind = MediaStreamKind.Video,
      Codec = Tag,
      Handler = Tag,
      TimeBase = requested.TimeBase,
      FrameRate = requested.FrameRate,
      DeclaredFrameCount = requested.DeclaredFrameCount,
      Width = requested.Width,
      Height = requested.Height,
      BitsPerPixel = depth,
      CodecPrivateData = entry,
      Language = requested.Language,
      Name = requested.Name,
    };
  }
}
