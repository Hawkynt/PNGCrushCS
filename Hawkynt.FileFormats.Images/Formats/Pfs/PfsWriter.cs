using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using System.Text;

namespace FileFormat.Pfs;

/// <summary>Writes pfs streams the way pfstools' library does.</summary>
public static class PfsWriter {

  /// <summary>Writes every frame, one straight after another.</summary>
  /// <remarks>
  /// pfstools keeps a frame's channels in a map ordered by name and writes them in that order, so
  /// <c>X</c>, <c>Y</c>, <c>Z</c> come out in that order whatever order they were made in. This
  /// writes them the same way, which makes a frame written here the same bytes pfstools would write.
  /// Channel names longer than 30 characters are refused: the specification allows 32, but pfstools
  /// reads a name into a 32-byte buffer that the line feed shares, and could not read one back.
  /// </remarks>
  public static byte[] ToBytes(PfsFile file) {
    if (file.Frames is not { Count: > 0 })
      throw new ArgumentException("A pfs stream needs at least one frame.", nameof(file));

    using var stream = new MemoryStream();
    foreach (var frame in file.Frames)
      _Write(stream, frame);

    return stream.ToArray();
  }

  private static void _Write(MemoryStream stream, PfsFrame frame) {
    if (frame.Width is < 1 or > PfsReader.MaxSize || frame.Height is < 1 or > PfsReader.MaxSize)
      throw new ArgumentException($"A pfs frame is 1 to 65535 pixels each way, not {frame.Width} x {frame.Height}.");
    if (frame.Channels.Count > PfsReader.MaxChannels || frame.Tags.Count > PfsReader.MaxTags)
      throw new ArgumentException("A pfs frame holds at most 1024 channels and 1024 tags.");

    var header = new StringBuilder();
    header.Append("PFS1\n").Append(frame.Width).Append(' ').Append(frame.Height).Append('\n');
    header.Append(frame.Channels.Count).Append('\n');
    _AppendTags(header, frame.Tags);

    var ordered = frame.Channels.OrderBy(c => c.Name, StringComparer.Ordinal).ToArray();
    var plane = frame.Width * frame.Height;
    foreach (var channel in ordered) {
      if (channel.Name.Length is < 1 or > 30 || channel.Name.Contains('\n') || channel.Name.Any(ch => ch > 127))
        throw new ArgumentException($"The pfs channel name '{channel.Name}' is not 1 to 30 ASCII characters on one line.");
      if (channel.Data.Length != plane)
        throw new ArgumentException($"The pfs channel '{channel.Name}' holds {channel.Data.Length} samples where {plane} are needed.");

      header.Append(channel.Name).Append('\n');
      _AppendTags(header, channel.Tags);
    }

    header.Append("ENDH");
    stream.Write(Encoding.ASCII.GetBytes(header.ToString()));

    Span<byte> sample = stackalloc byte[4];
    foreach (var channel in ordered)
      foreach (var value in channel.Data) {
        BinaryPrimitives.WriteSingleLittleEndian(sample, value);
        stream.Write(sample);
      }
  }

  private static void _AppendTags(StringBuilder header, System.Collections.Generic.IReadOnlyList<System.Collections.Generic.KeyValuePair<string, string>> tags) {
    header.Append(tags.Count).Append('\n');
    foreach (var (name, value) in tags) {
      if (name.Length == 0 || name.Contains('=') || name.Contains(':') || (name + value).Contains('\n')
          || name.Length + 1 + value.Length > PfsReader.MaxTagLength || (name + value).Any(ch => ch > 127))
        throw new ArgumentException($"The pfs tag '{name}={value}' is not a single ASCII line of at most 1023 characters with a name free of '=' and ':'.");

      header.Append(name).Append('=').Append(value).Append('\n');
    }
  }
}
