using System;
using System.IO;
using FileFormat.JpegXs;

namespace FileFormat.Codecs.JpegXs;

/// <summary>The codestreams a packet holds: one for a whole picture, or one for each of its two fields.</summary>
internal static class JpegXsPicture {

  internal readonly record struct Codestream(ReadOnlyMemory<byte> Data, JpegXsCodestreamInfo Info);

  /// <summary>Whether data starts like a codestream.</summary>
  internal static bool Starts(ReadOnlySpan<byte> data) => data is [0xFF, 0x10, 0xFF, 0x50, ..];

  /// <summary>Whether a codestream says that it refers to the picture before it.</summary>
  internal static bool IsTemporal(ReadOnlySpan<byte> data) => Starts(data) && data.Length > 7 && data[4] == 0 && data[5] > 3 && (data[7] & 0x40) != 0;

  /// <summary>Cuts a packet into its codestreams by the lengths they state, for their end marker may occur inside them.</summary>
  /// <exception cref="InvalidDataException">The packet holds something else, or fields that do not go together.</exception>
  internal static Codestream[] Split(ReadOnlyMemory<byte> packet) {
    var first = _Next(packet);
    var rest = packet[first.Data.Length..];
    if (rest.Span.IndexOfAnyExcept((byte)0) < 0)
      return [first];

    var second = _Next(rest);
    if (rest.Span[second.Data.Length..].IndexOfAnyExcept((byte)0) >= 0)
      throw new InvalidDataException("A JPEG XS packet holds more than the two fields of a picture.");
    if ((first.Info.Width, first.Info.Height) != (second.Info.Width, second.Info.Height) || !first.Info.Components.AsSpan().SequenceEqual(second.Info.Components))
      throw new InvalidDataException(
        $"The two fields of a JPEG XS picture differ in their layout: {first.Info.Width}x{first.Info.Height} and {second.Info.Width}x{second.Info.Height}.");
    if (first.Info.IsTemporal || second.Info.IsTemporal)
      throw new NotSupportedException("JPEG XS fields with temporal coding (TDC profiles) are not supported: no description of what a field refers to was found.");
    return [first, second];
  }

  private static Codestream _Next(ReadOnlyMemory<byte> data) {
    var info = JpegXsCodestreamInfo.Read(data.Span);
    return new(data[..info.Length], info);
  }
}
