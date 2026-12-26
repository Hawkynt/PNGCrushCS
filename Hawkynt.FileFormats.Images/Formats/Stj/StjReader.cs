using System;
using System.Buffers.Binary;
using System.IO;
using FileFormat.Jpeg;

namespace FileFormat.Stj;

/// <summary>Reads STJ stereoscopic images.</summary>
public static class StjReader {

  /// <summary>The APP5 payload that marks an STJ: <c>3Dpic</c> and a terminating zero.</summary>
  internal static ReadOnlySpan<byte> Marker => "3Dpic\0"u8;

  public static StjFile FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    if (!file.Exists)
      throw new FileNotFoundException("STJ file not found.", file.FullName);

    return FromSpan(File.ReadAllBytes(file.FullName));
  }

  public static StjFile FromStream(Stream stream) => FromSpan(StreamBytes.ReadAll(stream));

  public static StjFile FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return FromSpan(data);
  }

  public static StjFile FromSpan(ReadOnlySpan<byte> data) {
    if (!HasMarker(data))
      throw new InvalidDataException("Not an STJ image: a JPEG with an APP5 '3Dpic' segment before the frame header is required.");
    if (FrameSize(data) is not { } size)
      throw new InvalidDataException("STJ image has no JPEG frame header.");

    // Decoding once refuses a damaged JPEG here rather than when a page is asked for.
    JpegReader.FromSpan(data);
    return new() { Jpeg = data.ToArray(), Width = size.Width, Height = size.Height };
  }

  /// <summary>Walks the JPEG's segments up to the first frame or scan header, looking for APP5 <c>3Dpic</c>.</summary>
  internal static bool HasMarker(ReadOnlySpan<byte> data) {
    if (data.Length < 4 || data[0] != 0xFF || data[1] != 0xD8)
      return false;

    var position = 2;
    while (position + 4 <= data.Length && data[position] == 0xFF) {
      var marker = data[position + 1];
      if (marker == 0xFF) {
        ++position;
        continue;
      }

      if (marker is 0xDA or (>= 0xC0 and <= 0xCF and not 0xC4 and not 0xC8 and not 0xCC))
        return false;

      var length = BinaryPrimitives.ReadUInt16BigEndian(data[(position + 2)..]);
      if (length < 2)
        return false;

      if (marker == 0xE5 && length - 2 >= Marker.Length && position + 4 + Marker.Length <= data.Length
          && data.Slice(position + 4, Marker.Length).SequenceEqual(Marker))
        return true;

      position += 2 + length;
    }

    return false;
  }

  /// <summary>The frame header's width and height, or null when the header holds none.</summary>
  internal static (int Width, int Height)? FrameSize(ReadOnlySpan<byte> data) {
    var position = 2;
    while (position + 9 <= data.Length && data[position] == 0xFF) {
      var marker = data[position + 1];
      if (marker == 0xFF) {
        ++position;
        continue;
      }

      if (marker == 0xDA)
        return null;

      var length = BinaryPrimitives.ReadUInt16BigEndian(data[(position + 2)..]);
      if (marker is >= 0xC0 and <= 0xCF and not 0xC4 and not 0xC8 and not 0xCC) {
        var height = BinaryPrimitives.ReadUInt16BigEndian(data[(position + 5)..]);
        var width = BinaryPrimitives.ReadUInt16BigEndian(data[(position + 7)..]);
        return width > 0 && height > 0 ? (width, height) : null;
      }

      if (length < 2)
        return null;
      position += 2 + length;
    }

    return null;
  }
}
