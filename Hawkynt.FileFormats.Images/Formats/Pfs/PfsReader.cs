using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace FileFormat.Pfs;

/// <summary>Reads pfs streams (pfstools' Portable Floatmap Stream) from bytes, streams, or file paths.</summary>
public static class PfsReader {

  /// <summary>The largest width or height, channel count and tag count the specification allows.</summary>
  internal const int MaxSize = 65535, MaxChannels = 1024, MaxTags = 1024;

  /// <summary>The longest tag line, <c>name=value</c>, and the longest channel name.</summary>
  internal const int MaxTagLength = 1023, MaxChannelName = 32;

  public static PfsFile FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    if (!file.Exists)
      throw new FileNotFoundException("PFS file not found.", file.FullName);

    return FromBytes(File.ReadAllBytes(file.FullName));
  }

  public static PfsFile FromStream(Stream stream) {
    ArgumentNullException.ThrowIfNull(stream);
    return FromBytes(StreamBytes.ReadAll(stream));
  }

  public static PfsFile FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return FromSpan(data);
  }

  /// <summary>Reads every frame of the stream, which ends where the data does.</summary>
  /// <remarks>
  /// Layout from the pfs format specification 1.6 (Mantiuk, Krawczyk), checked against the reading
  /// code of pfstools' own library: <c>PFS1</c>, then <c>width height</c>, the channel count, the
  /// frame tags as a count and that many <c>name=value</c> lines, each channel's name and tags, the
  /// literal <c>ENDH</c> with no line end after it, and the channels' samples one whole plane after
  /// another as little-endian 32-bit floats. Lines end in a single line feed. Every count and size is
  /// checked against what is left of the data before anything is allocated.
  /// </remarks>
  public static PfsFile FromSpan(ReadOnlySpan<byte> data) {
    if (data.Length < 5 || !data.StartsWith("PFS1\n"u8))
      throw new InvalidDataException("A pfs stream starts with PFS1 and a line feed.");

    var frames = new List<PfsFrame>();
    var at = 0;
    while (at < data.Length) {
      frames.Add(_ReadFrame(data, ref at));
      // pfstools stops at the end of the data; anything else after a frame has to be another frame.
    }

    return new() { Frames = frames };
  }

  private static PfsFrame _ReadFrame(ReadOnlySpan<byte> data, ref int at) {
    if (!data[at..].StartsWith("PFS1\n"u8))
      throw new InvalidDataException($"A pfs frame at {at} does not start with PFS1.");

    at += 5;
    var size = _Line(data, ref at, 32).Split(' ', StringSplitOptions.RemoveEmptyEntries);
    if (size.Length != 2 || !int.TryParse(size[0], out var width) || !int.TryParse(size[1], out var height)
        || width is < 1 or > MaxSize || height is < 1 or > MaxSize)
      throw new InvalidDataException("A pfs frame states no width and height of 1 to 65535.");

    var channelCount = _Count(data, ref at, MaxChannels, "channel");
    var frameTags = _Tags(data, ref at);
    var names = new string[channelCount];
    var channelTags = new IReadOnlyList<KeyValuePair<string, string>>[channelCount];
    for (var c = 0; c < channelCount; ++c) {
      names[c] = _Line(data, ref at, MaxChannelName);
      if (names[c].Length == 0)
        throw new InvalidDataException("A pfs channel has an empty name.");
      channelTags[c] = _Tags(data, ref at);
    }

    if (!data[at..].StartsWith("ENDH"u8))
      throw new InvalidDataException("A pfs header does not end in ENDH.");

    at += 4;
    var plane = (long)width * height;
    var needed = plane * 4 * channelCount;
    if (needed > data.Length - at)
      throw new InvalidDataException($"A {width} x {height} pfs frame of {channelCount} channels needs {needed} bytes; {data.Length - at} are left.");

    var channels = new PfsChannel[channelCount];
    for (var c = 0; c < channelCount; ++c) {
      var samples = new float[plane];
      for (var i = 0; i < samples.Length; ++i, at += 4)
        samples[i] = BinaryPrimitives.ReadSingleLittleEndian(data[at..]);
      channels[c] = new(names[c], channelTags[c], samples);
    }

    return new(width, height, frameTags, channels);
  }

  private static int _Count(ReadOnlySpan<byte> data, ref int at, int limit, string what) {
    var text = _Line(data, ref at, 16).Trim();
    if (!int.TryParse(text, out var count) || count < 0 || count > limit)
      throw new InvalidDataException($"A pfs {what} count of '{text}' is not one of 0 to {limit}.");

    return count;
  }

  private static List<KeyValuePair<string, string>> _Tags(ReadOnlySpan<byte> data, ref int at) {
    var count = _Count(data, ref at, MaxTags, "tag");
    var tags = new List<KeyValuePair<string, string>>(count);
    for (var i = 0; i < count; ++i) {
      var line = _Line(data, ref at, MaxTagLength);
      var equals = line.IndexOf('=');
      if (equals < 0)
        throw new InvalidDataException($"A pfs tag '{line}' has no '='.");

      // Spaces either side of '=' belong to the name and the value; the specification says so.
      tags.Add(new(line[..equals], line[(equals + 1)..]));
    }

    return tags;
  }

  /// <summary>Reads one header line up to its line feed.</summary>
  private static string _Line(ReadOnlySpan<byte> data, ref int at, int maxLength) {
    var rest = data[at..];
    var end = rest[..Math.Min(rest.Length, maxLength + 1)].IndexOf((byte)'\n');
    if (end < 0)
      throw new InvalidDataException($"A pfs header line at {at} is missing its line feed or longer than {maxLength} characters.");

    var text = Encoding.ASCII.GetString(rest[..end]);
    at += end + 1;
    return text;
  }
}
